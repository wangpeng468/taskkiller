using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Accessibility;

namespace XTaskKiller
{
    public sealed class FolderWindowEntry
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; }
    }

    public sealed class FolderMatchResult
    {
        public FolderWindowEntry MatchedFolder { get; set; }
        public string SkipReason { get; set; }
    }

    public static class TaskbarFolderMatcher
    {
        private static readonly Regex MultiWindowPattern = new Regex(
            @"(?:^|[\s\-–—])([2-9]|\d{2,})\s*(?:个运行窗口|running windows?)",
            RegexOptions.IgnoreCase);

        private static readonly Regex SingleWindowSuffixPattern = new Regex(
            @"\s*[-–—]\s*1\s*(?:个运行窗口|running window)\s*$",
            RegexOptions.IgnoreCase);

        private static readonly Regex ExplorerGroupSuffixPattern = new Regex(
            @"\s*[-–—]\s*(?<count>[2-9]|\d{2,})\s*(?:个运行窗口|running windows?)\s*$",
            RegexOptions.IgnoreCase);

        private static readonly string[] PrefixesToStrip = new string[]
        {
            "文件资源管理器 - ",
            "File Explorer - ",
            "文件资源管理器: ",
            "File Explorer: "
        };

        private static readonly string[] SuffixesToStrip = new string[]
        {
            " - 文件资源管理器",
            " - File Explorer",
            " - Windows 资源管理器",
            " - Windows Explorer"
        };

        private static readonly HashSet<string> GenericExplorerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "文件资源管理器",
            "快速访问",
            "File Explorer",
            "Quick access",
            "Windows 资源管理器",
            "Windows Explorer",
            "Explorer"
        };

        public static string StripInvisibleChars(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\u200E' || ch == '\u200F' || ch == '\uFEFF'
                    || (ch >= '\u202A' && ch <= '\u202E'))
                {
                    if (sb == null) sb = new StringBuilder(text.Length).Append(text, 0, i);
                }
                else if (sb != null)
                {
                    sb.Append(ch);
                }
            }
            return (sb == null ? text : sb.ToString()).Trim();
        }

        public static string NormalizeFolderLabel(string text)
        {
            string current = StripInvisibleChars(text);
            if (string.IsNullOrEmpty(current)) return string.Empty;

            bool changed;
            do
            {
                changed = false;
                string afterSingle = SingleWindowSuffixPattern.Replace(current, string.Empty).Trim();
                if (afterSingle.Length < current.Length)
                {
                    current = afterSingle;
                    changed = true;
                }
                foreach (string suffix in SuffixesToStrip)
                {
                    if (current.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        current = current.Substring(0, current.Length - suffix.Length).Trim();
                        changed = true;
                        break;
                    }
                }
                if (!changed)
                {
                    foreach (string prefix in PrefixesToStrip)
                    {
                        if (current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && current.Length > prefix.Length)
                        {
                            current = current.Substring(prefix.Length).Trim();
                            changed = true;
                            break;
                        }
                    }
                }
            }
            while (changed && current.Length > 0);
            return current;
        }

        private static string ExtractLeafNameIfPath(string label)
        {
            if (string.IsNullOrEmpty(label) || label.IndexOf('\\') < 0) return string.Empty;
            string trimmed = label.TrimEnd('\\');
            int idx = trimmed.LastIndexOf('\\');
            if (idx >= 0 && idx < trimmed.Length - 1)
            {
                return trimmed.Substring(idx + 1).Trim();
            }
            return string.Empty;
        }

        public static FolderWindowEntry MatchSingleFolderButton(string buttonName, IList<FolderWindowEntry> openFolders)
        {
            return EvaluateFolderButton(buttonName, openFolders).MatchedFolder;
        }

        public static FolderMatchResult EvaluateFolderButton(string buttonName, IList<FolderWindowEntry> openFolders)
        {
            FolderMatchResult res = new FolderMatchResult();
            string rawButton = StripInvisibleChars(buttonName);
            if (string.IsNullOrEmpty(rawButton) || openFolders == null || openFolders.Count == 0)
            {
                return res;
            }

            if (MultiWindowPattern.IsMatch(rawButton))
            {
                if (LooksLikeExplorerButton(rawButton))
                {
                    res.SkipReason = string.Format("按钮 [{0}] 为合并分组，按规则跳过", rawButton);
                }
                return res;
            }

            string cleanedButton = NormalizeFolderLabel(rawButton);
            if (string.IsNullOrEmpty(cleanedButton))
            {
                return res;
            }

            if (GenericExplorerNames.Contains(cleanedButton))
            {
                // If only 1 folder window is open in total (e.g. button says "文件资源管理器 - 1 个运行窗口"
                // while that single folder window is titled "本地磁盘 (D:)" or "文件资源管理器"), close it safely.
                if (openFolders.Count == 1)
                {
                    res.MatchedFolder = openFolders[0];
                    return res;
                }

                int genericMatchCount = 0;
                FolderWindowEntry genericMatch = null;
                foreach (FolderWindowEntry folder in openFolders)
                {
                    if (folder == null || folder.Hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(folder.Title)) continue;
                    string cleanTitle = NormalizeFolderLabel(folder.Title);
                    if (GenericExplorerNames.Contains(cleanTitle))
                    {
                        genericMatch = folder;
                        genericMatchCount++;
                    }
                }
                if (genericMatchCount == 1 && !SingleWindowSuffixPattern.IsMatch(rawButton))
                {
                    res.MatchedFolder = genericMatch;
                }
                else if (genericMatchCount > 1)
                {
                    res.SkipReason = string.Format("存在 {0} 个同名 [{1}] 窗口，按规则跳过", genericMatchCount, cleanedButton);
                }
                else if (openFolders.Count > 1)
                {
                    res.SkipReason = string.Format("按钮 [{0}] 为通用分组图标（当前打开 {1} 个文件夹），按规则跳过", cleanedButton, openFolders.Count);
                }
                return res;
            }

            string buttonLeaf = ExtractLeafNameIfPath(cleanedButton);
            int matchCount = 0;
            FolderWindowEntry matchedFolder = null;
            foreach (FolderWindowEntry folder in openFolders)
            {
                if (folder == null || folder.Hwnd == IntPtr.Zero || string.IsNullOrWhiteSpace(folder.Title)) continue;
                string cleanedTitle = NormalizeFolderLabel(folder.Title);
                string titleLeaf = ExtractLeafNameIfPath(cleanedTitle);

                bool isMatch = string.Equals(StripInvisibleChars(folder.Title), rawButton, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cleanedTitle, cleanedButton, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(titleLeaf) && string.Equals(titleLeaf, cleanedButton, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(buttonLeaf) && string.Equals(cleanedTitle, buttonLeaf, StringComparison.OrdinalIgnoreCase));

                if (isMatch)
                {
                    matchedFolder = folder;
                    matchCount++;
                }
            }

            if (matchCount == 1)
            {
                res.MatchedFolder = matchedFolder;
            }
            else if (matchCount > 1)
            {
                res.SkipReason = string.Format("存在 {0} 个同名文件夹 [{1}]，按规则跳过", matchCount, cleanedButton);
            }
            return res;
        }

        private static bool LooksLikeExplorerButton(string rawButton)
        {
            if (rawButton.IndexOf("文件资源管理器", StringComparison.OrdinalIgnoreCase) >= 0
                || rawButton.IndexOf("File Explorer", StringComparison.OrdinalIgnoreCase) >= 0
                || rawButton.IndexOf("快速访问", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        internal static Match MatchExplorerGroupSuffix(string name)
        {
            Match suffix = ExplorerGroupSuffixPattern.Match(name);
            return suffix.Success && GenericExplorerNames.Contains(name.Substring(0, suffix.Index))
                ? suffix
                : null;
        }
    }

    internal sealed class TaskbarMiddleClickCloser : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const uint WM_CLOSE = 0x0010;
        private const uint OBJID_CLIENT = 0xFFFFFFFC;
        private const int STATE_SYSTEM_PRESSED = 0x00000008;
        private const int STATE_SYSTEM_INVISIBLE = 0x00008000;
        private const int ROLE_SYSTEM_PUSHBUTTON = 43;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_OBJECT_HIDE = 0x8003;
        private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const int TreeScopeDescendants = 4;
        private const int UiaBoundingRectanglePropertyId = 30001;
        private const int UiaControlTypePropertyId = 30003;
        private const int UiaNamePropertyId = 30005;
        private static readonly int[] UiaButtonControlTypes = { 50000, 50007, 50011, 50031 };

        // Slots match UIAutomationClient.h. Only the methods used by the taskbar scanner are exposed.
        [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
        private class CUIAutomation { }

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            void _VtblGap1_3();
            IUIAutomationElement ElementFromHandle(IntPtr hwnd);
            void _VtblGap2_16();
            IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
            void _VtblGap3_5();
            IUIAutomationCondition CreateOrConditionFromArray(
                [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] IUIAutomationCondition[] conditions);
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            void _VtblGap1_3();
            IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
            void _VtblGap2_3();
            [return: MarshalAs(UnmanagedType.Struct)]
            object GetCurrentPropertyValue(int propertyId);
        }

        [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElementArray
        {
            int GetLength();
            IUIAutomationElement GetElement(int index);
        }

        [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationCondition { }

        private sealed class CachedButton
        {
            public Rectangle Rect;
            public IntPtr FolderHwnd;
            public string FolderTitle;
            public string SkipReason;
        }

        internal sealed class ExpandedFolderButton
        {
            public IntPtr TaskList;
            public int ChildId;
            public Rectangle Rect;
            public string Name;
        }

        private sealed class ExpandedFolderClick
        {
            public ExpandedFolderButton Button;
            public NativeMethods.POINT Point;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public NativeMethods.POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X;
            public int Y;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public MouseInput Mouse;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId,
            uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback,
            uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(
            IntPtr hwnd,
            uint dwId,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible ppvObject);

        [DllImport("oleacc.dll")]
        private static extern int AccessibleChildren(
            IAccessible paccContainer,
            int iChildStart,
            int cChildren,
            [Out] object[] rgvarChildren,
            out int pcObtained);

        private readonly NativeMethods.LowLevelMouseProc _hookProc;
        private readonly WinEventProc _windowChanged;
        private readonly AutoResetEvent _scanSignal = new AutoResetEvent(false);
        private readonly object _sync = new object();
        private readonly Action<string> _onFolderClosed;
        private readonly Action<string> _onFolderSkipped;
        private readonly Action _onScanIdle;

        private Thread _workerThread;
        private IntPtr _hookHandle = IntPtr.Zero;
        private IntPtr _visibilityEvents, _nameEvents;
        private volatile bool _enabled;
        private volatile bool _disposed;

        private List<Rectangle> _taskbarRects = new List<Rectangle>();
        private List<CachedButton> _cachedButtons = new List<CachedButton>();
        private List<ExpandedFolderButton> _expandedFolderButtons = new List<ExpandedFolderButton>();
        private ExpandedFolderClick _pendingExpandedFolderClick;
        private long _lastTaskbarRectRefreshTick;
        private long _lastSignalTick;
        private volatile bool _wasInsideTaskbar;
        private bool _swallowNextMiddleUp;
        private ExpandedFolderButton _expandedFolderButtonDown;

        public bool Enabled
        {
            get { return _enabled; }
            set
            {
                if (_disposed) return;
                _enabled = value;
                if (value)
                {
                    EnsureStarted();
                    _scanSignal.Set();
                }
                else
                {
                    StopHooks();
                    lock (_sync)
                    {
                        _cachedButtons.Clear();
                        _expandedFolderButtons.Clear();
                        _pendingExpandedFolderClick = null;
                    }
                }
            }
        }

        public TaskbarMiddleClickCloser(Action<string> onFolderClosed, Action<string> onFolderSkipped, Action onScanIdle = null)
        {
            _onFolderClosed = onFolderClosed;
            _onFolderSkipped = onFolderSkipped;
            _onScanIdle = onScanIdle;
            _hookProc = HookCallback;
            _windowChanged = OnWindowChanged;
        }

        private void EnsureStarted()
        {
            if (_workerThread == null)
            {
                _workerThread = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "TaskbarScanWorker"
                };
                _workerThread.SetApartmentState(ApartmentState.STA);
                _workerThread.Start();
            }

            if (_hookHandle == IntPtr.Zero)
            {
                using (Process curProcess = Process.GetCurrentProcess())
                using (ProcessModule curModule = curProcess.MainModule)
                {
                    IntPtr hMod = curModule != null ? NativeMethods.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                    _hookHandle = NativeMethods.SetWindowsHookEx(WH_MOUSE_LL, _hookProc, hMod, 0);
                }
            }
            if (_visibilityEvents == IntPtr.Zero)
                _visibilityEvents = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, IntPtr.Zero,
                    _windowChanged, 0, 0, WINEVENT_SKIPOWNPROCESS);
            if (_nameEvents == IntPtr.Zero)
                _nameEvents = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, IntPtr.Zero,
                    _windowChanged, 0, 0, WINEVENT_SKIPOWNPROCESS);
        }

        private void StopHooks()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
            if (_visibilityEvents != IntPtr.Zero)
            {
                UnhookWinEvent(_visibilityEvents);
                _visibilityEvents = IntPtr.Zero;
            }
            if (_nameEvents != IntPtr.Zero)
            {
                UnhookWinEvent(_nameEvents);
                _nameEvents = IntPtr.Zero;
            }
            _swallowNextMiddleUp = false;
            _wasInsideTaskbar = false;
            _expandedFolderButtonDown = null;
        }

        private void OnWindowChanged(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId,
            uint eventThread, uint eventTime)
        {
            if (!_enabled || hwnd == IntPtr.Zero || objectId != 0 || childId != 0
                || NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT) != hwnd) return;
            if (eventType == EVENT_OBJECT_NAMECHANGE && !IsFolderWindow(hwnd)) return;
            _scanSignal.Set();
        }

        private bool IsPointInsideAnyTaskbar(int x, int y)
        {
            long now = Environment.TickCount;
            List<Rectangle> rects;
            lock (_sync)
            {
                rects = _taskbarRects;
            }

            if (rects.Count == 0 || unchecked(now - _lastTaskbarRectRefreshTick) > 3000)
            {
                rects = RefreshTaskbarRects();
            }

            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Contains(x, y)) return true;
            }
            return false;
        }

        private List<Rectangle> RefreshTaskbarRects()
        {
            List<Rectangle> rects = new List<Rectangle>();
            foreach (IntPtr hwnd in EnumerateTaskbarTopWindows())
            {
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(hwnd, out r) && r.Width > 0 && r.Height > 0)
                {
                    rects.Add(new Rectangle(r.Left, r.Top, r.Width, r.Height));
                }
            }
            lock (_sync)
            {
                _taskbarRects = rects;
                _lastTaskbarRectRefreshTick = Environment.TickCount;
            }
            return rects;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _enabled)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_MOUSEMOVE)
                {
                    MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if (IsPointInsideAnyTaskbar(info.pt.X, info.pt.Y))
                    {
                        long now = Environment.TickCount;
                        if (!_wasInsideTaskbar || unchecked(now - _lastSignalTick) >= 180)
                        {
                            _wasInsideTaskbar = true;
                            _lastSignalTick = now;
                            _scanSignal.Set();
                        }
                    }
                    else
                    {
                        _wasInsideTaskbar = false;
                    }
                }
                else if (msg == WM_MBUTTONDOWN)
                {
                    MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if (IsPointInsideAnyTaskbar(info.pt.X, info.pt.Y))
                    {
                        CachedButton hit = null;
                        lock (_sync)
                        {
                            if (!IsTaskbarClickModified())
                            {
                                _expandedFolderButtonDown = _expandedFolderButtons.Find(
                                    button => button.Rect.Contains(info.pt.X, info.pt.Y));
                                if (_expandedFolderButtonDown != null
                                    && NativeMethods.WindowFromPoint(info.pt) != _expandedFolderButtonDown.TaskList)
                                {
                                    _expandedFolderButtonDown = null;
                                }
                            }
                            if (_expandedFolderButtonDown != null)
                            {
                                _swallowNextMiddleUp = true;
                                return (IntPtr)1;
                            }

                            for (int i = 0; i < _cachedButtons.Count; i++)
                            {
                                if (_cachedButtons[i].Rect.Contains(info.pt.X, info.pt.Y))
                                {
                                    hit = _cachedButtons[i];
                                    break;
                                }
                            }
                        }

                        if (hit != null && hit.FolderHwnd != IntPtr.Zero && IsWindow(hit.FolderHwnd))
                        {
                            _swallowNextMiddleUp = true;
                            PostMessage(hit.FolderHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                            lock (_sync) { _cachedButtons.Remove(hit); }
                            _scanSignal.Set();
                            if (_onFolderClosed != null) _onFolderClosed(hit.FolderTitle);
                            return (IntPtr)1;
                        }
                        if (hit != null && !string.IsNullOrEmpty(hit.SkipReason) && _onFolderSkipped != null)
                        {
                            _onFolderSkipped(hit.SkipReason);
                        }
                        _scanSignal.Set();
                    }
                }
                else if (msg == WM_MBUTTONUP && _swallowNextMiddleUp)
                {
                    _swallowNextMiddleUp = false;
                    ExpandedFolderButton button = _expandedFolderButtonDown;
                    _expandedFolderButtonDown = null;
                    if (button != null)
                    {
                        MSLLHOOKSTRUCT info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        if (button.Rect.Contains(info.pt.X, info.pt.Y))
                        {
                            lock (_sync)
                            {
                                _pendingExpandedFolderClick = new ExpandedFolderClick { Button = button, Point = info.pt };
                            }
                            _scanSignal.Set();
                        }
                    }
                    return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private void WorkerLoop()
        {
            bool scanned = false;
            while (!_disposed)
            {
                bool scanRequested = _scanSignal.WaitOne(scanned || _wasInsideTaskbar ? 1500 : Timeout.Infinite);
                if (_disposed) break;

                try
                {
                    if (!_enabled || (!scanRequested && !_wasInsideTaskbar))
                    {
                        if (scanned)
                        {
                            scanned = false;
                            if (_onScanIdle != null) _onScanIdle();
                        }
                        continue;
                    }

                    ExpandedFolderClick click;
                    lock (_sync)
                    {
                        click = _pendingExpandedFolderClick;
                        _pendingExpandedFolderClick = null;
                    }
                    if (click != null) CloseExpandedFolder(click);
                    ScanAllTaskbars();
                    scanned = true;
                }
                catch { }
            }
        }

        private void ScanAllTaskbars()
        {
            List<IntPtr> taskbars = EnumerateTaskbarTopWindows();
            List<Rectangle> rects = new List<Rectangle>();
            foreach (IntPtr tb in taskbars)
            {
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(tb, out r) && r.Width > 0 && r.Height > 0)
                {
                    rects.Add(new Rectangle(r.Left, r.Top, r.Width, r.Height));
                }
            }

            List<FolderWindowEntry> openFolders = EnumerateOpenFolderWindows();
            List<CachedButton> results = new List<CachedButton>();
            List<ExpandedFolderButton> expandedFolders = new List<ExpandedFolderButton>();

            if (openFolders.Count > 0)
            {
                foreach (IntPtr tb in taskbars)
                {
                    List<KeyValuePair<string, Rectangle>> buttons = CollectButtonsFromTaskbar(tb, expandedFolders);
                    foreach (KeyValuePair<string, Rectangle> btn in buttons)
                    {
                        FolderMatchResult match = TaskbarFolderMatcher.EvaluateFolderButton(btn.Key, openFolders);
                        if (match.MatchedFolder != null || !string.IsNullOrEmpty(match.SkipReason))
                        {
                            results.Add(new CachedButton
                            {
                                Rect = btn.Value,
                                FolderHwnd = match.MatchedFolder != null ? match.MatchedFolder.Hwnd : IntPtr.Zero,
                                FolderTitle = match.MatchedFolder != null ? match.MatchedFolder.Title : string.Empty,
                                SkipReason = match.SkipReason
                            });
                        }
                    }
                }
            }

            lock (_sync)
            {
                _taskbarRects = rects;
                _lastTaskbarRectRefreshTick = Environment.TickCount;
                _cachedButtons = results;
                _expandedFolderButtons = expandedFolders;
            }
        }

        internal static List<KeyValuePair<string, Rectangle>> CollectButtonsFromTaskbar(
            IntPtr taskbarHwnd, List<ExpandedFolderButton> expandedFolders = null)
        {
            List<KeyValuePair<string, Rectangle>> buttons = new List<KeyValuePair<string, Rectangle>>();
            if (taskbarHwnd == IntPtr.Zero) return buttons;

            // Win10 classic task list: Shell_TrayWnd -> ReBarWindow32 -> MSTaskSwWClass -> MSTaskListWClass
            IntPtr taskListHwnd = FindTaskListHandle(taskbarHwnd);

            // 1. Collect via official MSAA on MSTaskListWClass (Win10 fast & tooltip-proof).
            if (taskListHwnd != IntPtr.Zero)
            {
                CollectViaMsaaWindow(taskListHwnd, buttons, expandedFolders);
            }

            // 2. Always merge UI Automation buttons so Win10/Win11 controls missed by MSAA roles are also covered.
            List<KeyValuePair<string, Rectangle>> uiaButtons = new List<KeyValuePair<string, Rectangle>>();
            IntPtr rootTarget = taskListHwnd != IntPtr.Zero ? taskListHwnd : taskbarHwnd;
            CollectViaUiaWindow(rootTarget, uiaButtons);
            foreach (KeyValuePair<string, Rectangle> ub in uiaButtons)
            {
                bool exists = false;
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (buttons[i].Value == ub.Value && string.Equals(buttons[i].Key, ub.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists) buttons.Add(ub);
            }

            return buttons;
        }

        private static IntPtr FindTaskListHandle(IntPtr taskbarHwnd)
        {
            IntPtr rebar = NativeMethods.FindWindowEx(taskbarHwnd, IntPtr.Zero, "ReBarWindow32", null);
            if (rebar != IntPtr.Zero)
            {
                IntPtr taskSw = NativeMethods.FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null);
                if (taskSw != IntPtr.Zero)
                {
                    IntPtr list = NativeMethods.FindWindowEx(taskSw, IntPtr.Zero, "MSTaskListWClass", null);
                    if (list != IntPtr.Zero) return list;
                }
            }
            // Secondary taskbar on Win10 uses WorkerW -> MSTaskListWClass
            IntPtr worker = NativeMethods.FindWindowEx(taskbarHwnd, IntPtr.Zero, "WorkerW", null);
            if (worker != IntPtr.Zero)
            {
                IntPtr list = NativeMethods.FindWindowEx(worker, IntPtr.Zero, "MSTaskListWClass", null);
                if (list != IntPtr.Zero) return list;
            }
            return IntPtr.Zero;
        }

        private static IAccessible GetAccessibleClient(IntPtr hwnd)
        {
            Guid iid = typeof(IAccessible).GUID;
            IAccessible acc;
            return AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, ref iid, out acc) == 0 ? acc : null;
        }

        private static void CollectViaMsaaWindow(IntPtr hwnd, List<KeyValuePair<string, Rectangle>> output,
            List<ExpandedFolderButton> expandedFolders)
        {
            try
            {
                IAccessible acc = GetAccessibleClient(hwnd);
                if (acc == null) return;

                try
                {
                    CollectFromAccessibleContainer(acc, 0, output, hwnd, expandedFolders);
                }
                finally
                {
                    if (Marshal.IsComObject(acc)) Marshal.ReleaseComObject(acc);
                }
            }
            catch { }
        }

        private static void CollectFromAccessibleContainer(IAccessible acc, int depth,
            List<KeyValuePair<string, Rectangle>> output, IntPtr taskList = default(IntPtr),
            List<ExpandedFolderButton> expandedFolders = null)
        {
            if (acc == null || depth > 3) return;
            int childCount = acc.accChildCount;
            if (childCount <= 0 || childCount > 200) return;

            object[] children = new object[childCount];
            int obtained;
            if (AccessibleChildren(acc, 0, childCount, children, out obtained) != 0 || obtained <= 0)
            {
                return;
            }

            string groupSuffix = null;
            int remainingGroupItems = 0;
            List<ExpandedFolderButton> groupItems = null;
            for (int i = 0; i < obtained; i++)
            {
                object child = children[i];
                if (child == null) continue;

                IAccessible childAcc = child as IAccessible;
                try
                {
                    object roleObj = childAcc != null ? childAcc.get_accRole(0) : acc.get_accRole(child);
                    int role = roleObj is int ? (int)roleObj : 0;

                    bool isContainer = role == 22 || role == 16 || role == 33 || role == 10 || role == 20 || role == 9;
                    if (childAcc != null && isContainer)
                    {
                        // Recurse into ToolBar(22), Pane(16), List(33), Client(10), Grouping(20), Window(9)
                        CollectFromAccessibleContainer(childAcc, depth + 1, output);
                    }
                    else if (!isContainer)
                    {
                        // Accept all non-container taskbar item roles (PushButton=43, MenuItem=12, ListItem=34,
                        // ButtonDropDown=56, ButtonMenu=57, SplitButton=62, etc.)
                        string name = childAcc != null ? childAcc.get_accName(0) : acc.get_accName(child);
                        int x, y, w, h;
                        if (childAcc != null) childAcc.accLocation(out x, out y, out w, out h, 0);
                        else acc.accLocation(out x, out y, out w, out h, child);

                        bool hasButtonRect = !string.IsNullOrWhiteSpace(name)
                            && w >= 16 && w <= 600 && h >= 16 && h <= 140;
                        Rectangle rect = new Rectangle(x, y, w, h);
                        if (hasButtonRect && output != null)
                        {
                            output.Add(new KeyValuePair<string, Rectangle>(name, rect));
                        }

                        if (expandedFolders == null) continue;
                        if (remainingGroupItems > 0 && role == ROLE_SYSTEM_PUSHBUTTON && child is int
                            && name != null && name.EndsWith(groupSuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            if (hasButtonRect)
                            {
                                groupItems.Add(new ExpandedFolderButton
                                {
                                    TaskList = taskList, ChildId = (int)child, Rect = rect, Name = name
                                });
                            }
                            if (--remainingGroupItems == 0) expandedFolders.AddRange(groupItems);
                        }
                        else
                        {
                            remainingGroupItems = 0;
                            // The classic task list exposes a hidden group header before its individual buttons.
                            if (role != ROLE_SYSTEM_PUSHBUTTON || !(child is int) || w != 0 || h != 0
                                || string.IsNullOrEmpty(name)) continue;
                            Match suffix = TaskbarFolderMatcher.MatchExplorerGroupSuffix(name);
                            if (suffix != null && HasAccessibleState(acc, child, STATE_SYSTEM_INVISIBLE)
                                && int.TryParse(suffix.Groups["count"].Value, out remainingGroupItems))
                            {
                                groupSuffix = suffix.Value;
                                groupItems = new List<ExpandedFolderButton>();
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (childAcc != null && Marshal.IsComObject(childAcc))
                    {
                        Marshal.ReleaseComObject(childAcc);
                    }
                }
            }
        }

        private static bool HasAccessibleState(IAccessible acc, object child, int flag)
        {
            object state = acc.get_accState(child);
            return state is int && ((int)state & flag) != 0;
        }

        private static bool IsTaskbarClickModified()
        {
            const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_SHIFT = 0x10;
            const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
            return GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0 || GetAsyncKeyState(VK_SHIFT) < 0
                || GetAsyncKeyState(VK_CONTROL) < 0 || GetAsyncKeyState(VK_MENU) < 0
                || GetAsyncKeyState(VK_LWIN) < 0 || GetAsyncKeyState(VK_RWIN) < 0;
        }

        private void CloseExpandedFolder(ExpandedFolderClick click)
        {
            ExpandedFolderButton button = click.Button;
            if (NativeMethods.WindowFromPoint(click.Point) != button.TaskList) return;

            IAccessible acc = GetAccessibleClient(button.TaskList);
            if (acc == null) return;
            try
            {
                List<ExpandedFolderButton> liveButtons = new List<ExpandedFolderButton>();
                CollectFromAccessibleContainer(acc, 0, null, button.TaskList, liveButtons);
                if (!liveButtons.Exists(live => live.ChildId == button.ChildId && live.Name == button.Name
                    && live.Rect.Contains(click.Point.X, click.Point.Y))) return;
                if (!Equals(acc.accHitTest(click.Point.X, click.Point.Y), button.ChildId) || !_enabled) return;

                IntPtr foreground = GetForegroundWindow();
                bool alreadyActive = HasAccessibleState(acc, button.ChildId, STATE_SYSTEM_PRESSED);
                if (!alreadyActive)
                {
                    NativeMethods.POINT cursor;
                    if (!NativeMethods.GetCursorPos(out cursor) || !button.Rect.Contains(cursor.X, cursor.Y)
                        || NativeMethods.WindowFromPoint(cursor) != button.TaskList
                        || !Equals(acc.accHitTest(cursor.X, cursor.Y), button.ChildId)
                        || IsTaskbarClickModified() || !_enabled) return;

                    // The taskbar needs real input to activate a background Explorer window.
                    Input[] inputs =
                    {
                        new Input { Mouse = new MouseInput { Flags = MOUSEEVENTF_LEFTDOWN } },
                        new Input { Mouse = new MouseInput { Flags = MOUSEEVENTF_LEFTUP } }
                    };
                    if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input))) != inputs.Length) return;
                }

                for (int i = 0; i < 12 && _enabled; i++)
                {
                    IntPtr current = GetForegroundWindow();
                    if ((alreadyActive ? current == foreground : current != foreground)
                        && HasAccessibleState(acc, button.ChildId, STATE_SYSTEM_PRESSED))
                    {
                        FolderWindowEntry folder = EnumerateOpenFolderWindows().Find(entry => entry.Hwnd == current);
                        if (folder != null && Equals(acc.accHitTest(click.Point.X, click.Point.Y), button.ChildId)
                            && string.Equals(acc.get_accName(button.ChildId), button.Name, StringComparison.Ordinal)
                            && HasAccessibleState(acc, button.ChildId, STATE_SYSTEM_PRESSED)
                            && GetForegroundWindow() == current && _enabled
                            && PostMessage(current, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                        {
                            if (_onFolderClosed != null) _onFolderClosed(folder.Title);
                        }
                        return;
                    }
                    Thread.Sleep(15);
                }
            }
            finally
            {
                if (Marshal.IsComObject(acc)) Marshal.ReleaseComObject(acc);
            }
        }

        private static void CollectViaUiaWindow(IntPtr hwnd, List<KeyValuePair<string, Rectangle>> output)
        {
            IUIAutomation automation = null;
            IUIAutomationElement root = null;
            IUIAutomationElementArray items = null;
            IUIAutomationCondition condition = null;
            var controlConditions = new IUIAutomationCondition[UiaButtonControlTypes.Length];
            try
            {
                automation = (IUIAutomation)new CUIAutomation();
                root = automation.ElementFromHandle(hwnd);
                if (root == null) return;

                for (int i = 0; i < controlConditions.Length; i++)
                {
                    controlConditions[i] = automation.CreatePropertyCondition(UiaControlTypePropertyId, UiaButtonControlTypes[i]);
                }
                condition = automation.CreateOrConditionFromArray(controlConditions);
                items = root.FindAll(TreeScopeDescendants, condition);
                int count = items.GetLength();
                for (int i = 0; i < count; i++)
                {
                    IUIAutomationElement item = null;
                    try
                    {
                        item = items.GetElement(i);
                        string name = item.GetCurrentPropertyValue(UiaNamePropertyId) as string;
                        double[] rect = item.GetCurrentPropertyValue(UiaBoundingRectanglePropertyId) as double[];
                        if (!string.IsNullOrWhiteSpace(name) && rect != null && rect.Length == 4
                            && rect[2] >= 16 && rect[2] <= 600 && rect[3] >= 16 && rect[3] <= 140)
                        {
                            Rectangle bounds = new Rectangle((int)Math.Floor(rect[0]), (int)Math.Floor(rect[1]),
                                (int)Math.Ceiling(rect[2]), (int)Math.Ceiling(rect[3]));
                            output.Add(new KeyValuePair<string, Rectangle>(name, bounds));
                        }
                    }
                    catch { }
                    finally
                    {
                        if (item != null) Marshal.ReleaseComObject(item);
                    }
                }
            }
            catch { }
            finally
            {
                if (items != null) Marshal.ReleaseComObject(items);
                if (condition != null) Marshal.ReleaseComObject(condition);
                foreach (IUIAutomationCondition controlCondition in controlConditions)
                {
                    if (controlCondition != null) Marshal.ReleaseComObject(controlCondition);
                }
                if (root != null) Marshal.ReleaseComObject(root);
                if (automation != null) Marshal.ReleaseComObject(automation);
            }
        }

        public static List<IntPtr> EnumerateTaskbarTopWindows()
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                StringBuilder cls = new StringBuilder(64);
                NativeMethods.GetClassName(hWnd, cls, cls.Capacity);
                string name = cls.ToString();
                if (string.Equals(name, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(hWnd);
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public static List<FolderWindowEntry> EnumerateOpenFolderWindows()
        {
            List<FolderWindowEntry> folders = new List<FolderWindowEntry>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd) || !IsFolderWindow(hWnd)) return true;

                StringBuilder title = new StringBuilder(512);
                NativeMethods.GetWindowText(hWnd, title, title.Capacity);
                string text = title.ToString().Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    folders.Add(new FolderWindowEntry { Hwnd = hWnd, Title = text });
                }
                return true;
            }, IntPtr.Zero);
            return folders;
        }

        private static bool IsFolderWindow(IntPtr hwnd)
        {
            StringBuilder cls = new StringBuilder(64);
            NativeMethods.GetClassName(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            return string.Equals(className, "CabinetWClass", StringComparison.OrdinalIgnoreCase)
                || string.Equals(className, "ExploreWClass", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _enabled = false;
            StopHooks();
            _scanSignal.Set();
            if (_workerThread != null && _workerThread.IsAlive)
            {
                _workerThread.Join(300);
            }
            _scanSignal.Dispose();
        }
    }
}
