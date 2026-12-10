using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace XTaskKiller
{
    public sealed class TargetWindowInfo
    {
        public IntPtr Hwnd { get; set; }
        public string WindowTitle { get; set; }
        public string ClassName { get; set; }
        public uint ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string ExecutablePath { get; set; }
        public string RunningDirectory { get; set; }
        public string ErrorMessage { get; set; }
        internal NativeMethods.RECT Bounds { get; set; }
    }

    public sealed class ProcessEntry
    {
        public uint ProcessId { get; set; }
        public uint ParentProcessId { get; set; }
        public string ProcessName { get; set; }
    }

    public sealed class ProcessGroupSummary
    {
        public string ProcessName { get; set; }
        public int Count { get; set; }
        public List<uint> ProcessIds { get; set; }
    }

    public sealed class ProcessChainNode
    {
        public uint ProcessId { get; set; }
        public uint ParentProcessId { get; set; }
        public string ProcessName { get; set; }
        public string ExecutablePath { get; set; }
        public bool IsSystemHost { get; set; }
        public long CreationTimeUtc { get; set; }
    }

    public sealed class ProcessAncestryResult
    {
        public ProcessChainNode Target { get; set; }
        public ProcessChainNode MainProcess { get; set; }
        public ProcessChainNode DirectLauncher { get; set; }
        public List<ProcessChainNode> Chain { get; set; }
    }

    internal static class NativeMethods
    {
        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll")]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        public const uint GA_ROOT = 2;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_TERMINATE = 0x0001;
        public const uint SYNCHRONIZE = 0x00100000;
        public const uint TH32CS_SNAPPROCESS = 0x00000002;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetProcessTimes(
            IntPtr hProcess,
            out long lpCreationTime,
            out long lpExitTime,
            out long lpKernelTime,
            out long lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref POINT pptDst,
            ref SIZE psize,
            IntPtr hdcSrc,
            ref POINT pptSrc,
            int crKey,
            ref BLENDFUNCTION pblend,
            uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool DeleteObject(IntPtr hObject);
    }

    public static class ProcessInspector
    {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;

        private static readonly HashSet<string> SystemLauncherHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System",
            "Registry",
            "Idle",
            "smss.exe",
            "csrss.exe",
            "wininit.exe",
            "services.exe",
            "lsass.exe",
            "winlogon.exe",
            "userinit.exe",
            "svchost.exe",
            "explorer.exe",
            "sihost.exe",
            "taskhostw.exe",
            "RuntimeBroker.exe",
            "dllhost.exe",
            "conhost.exe",
            "ApplicationFrameHost.exe",
            "WmiPrvSE.exe"
        };

        public static void ApplyTitleBarTheme(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int useDark = dark ? 1 : 0;
                if (NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                {
                    NativeMethods.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
            }
            catch { }
        }

        public static void ApplyScrollBarTheme(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                NativeMethods.SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch { }
        }

        public static void EnableDpiAwareness()
        {
            try
            {
                if (NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) == IntPtr.Zero)
                {
                    NativeMethods.SetProcessDPIAware();
                }
            }
            catch
            {
                try { NativeMethods.SetProcessDPIAware(); } catch { }
            }
        }

        public static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static Point GetSystemTrayCenter(Point fallback)
        {
            try
            {
                IntPtr shellTray = NativeMethods.FindWindow("Shell_TrayWnd", null);
                if (shellTray != IntPtr.Zero)
                {
                    IntPtr notifyWnd = NativeMethods.FindWindowEx(shellTray, IntPtr.Zero, "TrayNotifyWnd", null);
                    NativeMethods.RECT rect;
                    if (notifyWnd != IntPtr.Zero && NativeMethods.GetWindowRect(notifyWnd, out rect) && rect.Width > 0 && rect.Height > 0)
                    {
                        return new Point(rect.Left + Math.Min(36, rect.Width / 3), rect.Top + rect.Height / 2);
                    }
                    if (NativeMethods.GetWindowRect(shellTray, out rect) && rect.Width > 0 && rect.Height > 0)
                    {
                        return new Point(rect.Right - 48, rect.Top + rect.Height / 2);
                    }
                }
            }
            catch { }
            return fallback;
        }

        public static TargetWindowInfo InspectAtCursor(uint selfPid, out IntPtr hitSelfRoot)
        {
            hitSelfRoot = IntPtr.Zero;
            NativeMethods.POINT pt;
            if (!NativeMethods.GetCursorPos(out pt)) return null;

            IntPtr rawHwnd = NativeMethods.WindowFromPoint(pt);
            if (rawHwnd == IntPtr.Zero) return null;

            IntPtr rootHwnd = NativeMethods.GetAncestor(rawHwnd, NativeMethods.GA_ROOT);
            IntPtr targetHwnd = rootHwnd != IntPtr.Zero ? rootHwnd : rawHwnd;

            uint pid;
            NativeMethods.GetWindowThreadProcessId(targetHwnd, out pid);
            if (pid == 0) return null;
            if (pid == selfPid)
            {
                hitSelfRoot = targetHwnd;
                return null;
            }

            return InspectWindow(targetHwnd);
        }

        public static TargetWindowInfo InspectAtCursor(uint selfPid)
        {
            IntPtr unused;
            return InspectAtCursor(selfPid, out unused);
        }

        public static TargetWindowInfo InspectWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return null;

            uint pid;
            NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0) return null;

            StringBuilder titleBuf = new StringBuilder(512);
            NativeMethods.GetWindowText(hwnd, titleBuf, titleBuf.Capacity);

            StringBuilder classBuf = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, classBuf, classBuf.Capacity);

            NativeMethods.RECT rect;
            if (NativeMethods.DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(NativeMethods.RECT))) != 0)
            {
                NativeMethods.GetWindowRect(hwnd, out rect);
            }

            return BuildTargetInfo(pid, hwnd, titleBuf.ToString(), classBuf.ToString(), rect);
        }

        public static TargetWindowInfo InspectProcessById(uint pid)
        {
            if (pid == 0) return null;

            IntPtr hwnd = IntPtr.Zero;
            string title = string.Empty;
            string className = string.Empty;
            NativeMethods.RECT rect = new NativeMethods.RECT();

            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    hwnd = p.MainWindowHandle;
                }
            }
            catch { }

            if (hwnd != IntPtr.Zero)
            {
                StringBuilder titleBuf = new StringBuilder(512);
                NativeMethods.GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
                title = titleBuf.ToString();

                StringBuilder classBuf = new StringBuilder(256);
                NativeMethods.GetClassName(hwnd, classBuf, classBuf.Capacity);
                className = classBuf.ToString();
            }

            return BuildTargetInfo(pid, hwnd, title, className, rect);
        }

        private static TargetWindowInfo BuildTargetInfo(uint pid, IntPtr hwnd, string title, string className, NativeMethods.RECT rect)
        {
            string exeError;
            string exePath = QueryProcessPath(pid, out exeError);
            string procName = string.Empty;
            string runDir = string.Empty;

            if (!string.IsNullOrEmpty(exePath))
            {
                procName = Path.GetFileName(exePath);
                runDir = Path.GetDirectoryName(exePath);
            }
            else
            {
                try
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        procName = p.ProcessName + ".exe";
                    }
                }
                catch { }
            }

            return new TargetWindowInfo
            {
                Hwnd = hwnd,
                WindowTitle = title,
                ClassName = className,
                ProcessId = pid,
                ProcessName = procName,
                ExecutablePath = exePath,
                RunningDirectory = runDir,
                ErrorMessage = exeError,
                Bounds = rect
            };
        }

        public static List<ProcessEntry> ListRunningProcesses()
        {
            List<ProcessEntry> result = new List<ProcessEntry>();
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snapshot == NativeMethods.INVALID_HANDLE_VALUE || snapshot == IntPtr.Zero)
            {
                return result;
            }

            try
            {
                NativeMethods.PROCESSENTRY32 entry = new NativeMethods.PROCESSENTRY32();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(NativeMethods.PROCESSENTRY32));
                if (NativeMethods.Process32First(snapshot, ref entry))
                {
                    do
                    {
                        if (entry.th32ProcessID != 0 && !string.IsNullOrEmpty(entry.szExeFile))
                        {
                            result.Add(new ProcessEntry
                            {
                                ProcessId = entry.th32ProcessID,
                                ParentProcessId = entry.th32ParentProcessID,
                                ProcessName = entry.szExeFile
                            });
                        }
                    }
                    while (NativeMethods.Process32Next(snapshot, ref entry));
                }
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }

            return result;
        }

        public static List<ProcessGroupSummary> FilterProcessGroups(IEnumerable<ProcessEntry> processes, string query)
        {
            string q = query == null ? string.Empty : query.Trim();
            Dictionary<string, ProcessGroupSummary> groups = new Dictionary<string, ProcessGroupSummary>(StringComparer.OrdinalIgnoreCase);

            foreach (ProcessEntry p in processes)
            {
                if (string.IsNullOrEmpty(p.ProcessName)) continue;
                if (!string.IsNullOrEmpty(q) && p.ProcessName.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                ProcessGroupSummary summary;
                if (!groups.TryGetValue(p.ProcessName, out summary))
                {
                    summary = new ProcessGroupSummary
                    {
                        ProcessName = p.ProcessName,
                        ProcessIds = new List<uint>()
                    };
                    groups[p.ProcessName] = summary;
                }
                summary.ProcessIds.Add(p.ProcessId);
                summary.Count = summary.ProcessIds.Count;
            }

            List<ProcessGroupSummary> list = new List<ProcessGroupSummary>(groups.Values);
            list.Sort(delegate(ProcessGroupSummary a, ProcessGroupSummary b)
            {
                if (!string.IsNullOrEmpty(q))
                {
                    bool aExact = string.Equals(a.ProcessName, q, StringComparison.OrdinalIgnoreCase);
                    bool bExact = string.Equals(b.ProcessName, q, StringComparison.OrdinalIgnoreCase);
                    if (aExact != bExact) return aExact ? -1 : 1;

                    bool aStarts = a.ProcessName.StartsWith(q, StringComparison.OrdinalIgnoreCase);
                    bool bStarts = b.ProcessName.StartsWith(q, StringComparison.OrdinalIgnoreCase);
                    if (aStarts != bStarts) return aStarts ? -1 : 1;
                }
                return string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        public static List<uint> GetDescendantPids(uint rootPid)
        {
            List<uint> descendants = new List<uint>();
            if (rootPid == 0) return descendants;

            List<ProcessEntry> all = ListRunningProcesses();
            Dictionary<uint, List<uint>> childrenMap = new Dictionary<uint, List<uint>>();
            foreach (ProcessEntry p in all)
            {
                if (p.ParentProcessId == 0 || p.ProcessId == p.ParentProcessId) continue;
                List<uint> list;
                if (!childrenMap.TryGetValue(p.ParentProcessId, out list))
                {
                    list = new List<uint>();
                    childrenMap[p.ParentProcessId] = list;
                }
                list.Add(p.ProcessId);
            }

            HashSet<uint> visited = new HashSet<uint> { rootPid };
            Queue<uint> queue = new Queue<uint>();
            queue.Enqueue(rootPid);

            while (queue.Count > 0)
            {
                uint cur = queue.Dequeue();
                List<uint> children;
                if (!childrenMap.TryGetValue(cur, out children)) continue;
                foreach (uint childPid in children)
                {
                    if (visited.Add(childPid))
                    {
                        descendants.Add(childPid);
                        queue.Enqueue(childPid);
                    }
                }
            }

            return descendants;
        }

        internal static long QueryProcessCreationTime(uint pid)
        {
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return 0;
            try
            {
                long creation, exit, kernel, user;
                if (NativeMethods.GetProcessTimes(hProc, out creation, out exit, out kernel, out user))
                {
                    return creation;
                }
                return 0;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        public static ProcessAncestryResult InspectProcessAncestry(uint pid)
        {
            ProcessAncestryResult result = new ProcessAncestryResult
            {
                Chain = new List<ProcessChainNode>()
            };
            if (pid == 0) return result;

            Dictionary<uint, ProcessEntry> byPid = new Dictionary<uint, ProcessEntry>();
            foreach (ProcessEntry p in ListRunningProcesses())
            {
                byPid[p.ProcessId] = p;
            }

            List<ProcessChainNode> bottomUp = new List<ProcessChainNode>();
            HashSet<uint> visited = new HashSet<uint>();
            uint curPid = pid;
            long childCreateTime = 0;

            for (int depth = 0; depth < 32 && curPid != 0; depth++)
            {
                if (!visited.Add(curPid)) break;

                ProcessEntry entry;
                if (!byPid.TryGetValue(curPid, out entry))
                {
                    break;
                }

                long createTime = QueryProcessCreationTime(curPid);
                // If parent started after child, the original parent has exited and its PID was reused.
                if (depth > 0 && childCreateTime > 0 && createTime > 0 && createTime > childCreateTime)
                {
                    break;
                }

                string unusedErr;
                string exePath = QueryProcessPath(curPid, out unusedErr);
                string procName = !string.IsNullOrEmpty(exePath) ? Path.GetFileName(exePath) : entry.ProcessName;

                ProcessChainNode node = new ProcessChainNode
                {
                    ProcessId = curPid,
                    ParentProcessId = entry.ParentProcessId,
                    ProcessName = procName,
                    ExecutablePath = exePath,
                    IsSystemHost = SystemLauncherHosts.Contains(procName),
                    CreationTimeUtc = createTime
                };
                bottomUp.Add(node);

                childCreateTime = createTime;
                curPid = entry.ParentProcessId;
            }

            if (bottomUp.Count == 0) return result;

            // Reverse to root-most ancestor -> ... -> direct parent -> target process.
            bottomUp.Reverse();
            result.Chain = bottomUp;
            result.Target = bottomUp[bottomUp.Count - 1];
            if (bottomUp.Count >= 2)
            {
                result.DirectLauncher = bottomUp[bottomUp.Count - 2];
            }

            // Pick the highest non-system-host ancestor as the application main process.
            ProcessChainNode mainApp = null;
            foreach (ProcessChainNode node in bottomUp)
            {
                if (!node.IsSystemHost)
                {
                    mainApp = node;
                    break;
                }
            }
            result.MainProcess = mainApp ?? result.Target;
            return result;
        }

        public static string QueryProcessPath(uint pid, out string errorMessage)
        {
            errorMessage = string.Empty;
            // Use PROCESS_QUERY_LIMITED_INFORMATION like System Informer so non-elevated queries work for most processes.
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                errorMessage = err == 5
                    ? "权限不足（目标进程可能以管理员运行，请点击“以管理员重启”）"
                    : "打开进程失败 (Win32 Error " + err + ")";
                return string.Empty;
            }

            try
            {
                StringBuilder pathBuf = new StringBuilder(1024);
                int size = pathBuf.Capacity;
                if (NativeMethods.QueryFullProcessImageName(hProc, 0, pathBuf, ref size))
                {
                    return pathBuf.ToString(0, size);
                }
                int err = Marshal.GetLastWin32Error();
                errorMessage = "读取进程路径失败 (Win32 Error " + err + ")";
                return string.Empty;
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        public static void KillProcess(uint pid, bool includeTree)
        {
            if (pid == 0) throw new ArgumentException("无效的进程 PID。");
            if (pid == (uint)Process.GetCurrentProcess().Id) throw new InvalidOperationException("不能结束当前工具自身进程。");

            if (includeTree)
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = "taskkill.exe",
                    Arguments = string.Format("/F /T /PID {0}", pid),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using (Process killer = Process.Start(psi))
                {
                    string stderr = killer.StandardError.ReadToEnd();
                    string stdout = killer.StandardOutput.ReadToEnd();
                    killer.WaitForExit(5000);
                    if (killer.ExitCode != 0)
                    {
                        string msg = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(msg) ? "taskkill 结束进程树失败。" : msg.Trim());
                    }
                }
                return;
            }

            bool hasSync = true;
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_TERMINATE | NativeMethods.SYNCHRONIZE, false, pid);
            if (hProc == IntPtr.Zero)
            {
                hasSync = false;
                hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_TERMINATE, false, pid);
            }
            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(err == 5
                    ? "拒绝访问：权限不足，请以管理员身份运行本工具后重试。"
                    : "无法打开目标进程 (Win32 Error " + err + ")。");
            }

            try
            {
                if (!NativeMethods.TerminateProcess(hProc, 1))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException("结束进程失败 (Win32 Error " + err + ")。");
                }
                if (hasSync)
                {
                    NativeMethods.WaitForSingleObject(hProc, 1500);
                }
            }
            finally
            {
                NativeMethods.CloseHandle(hProc);
            }
        }

        public static int KillPids(IEnumerable<uint> pids, bool includeTree, out string firstError)
        {
            firstError = string.Empty;
            int killed = 0;
            uint selfPid = (uint)Process.GetCurrentProcess().Id;

            foreach (uint pid in pids)
            {
                if (pid == 0 || pid == selfPid) continue;
                try
                {
                    KillProcess(pid, includeTree);
                    killed++;
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(firstError))
                    {
                        firstError = ex.Message;
                    }
                }
            }
            return killed;
        }

        public static int KillChildProcesses(uint parentPid, out int foundCount, out string firstError)
        {
            List<uint> descendants = GetDescendantPids(parentPid);
            // Reverse so deeper children are terminated before intermediate children.
            descendants.Reverse();
            foundCount = descendants.Count;
            return KillPids(descendants, false, out firstError);
        }

        public static int KillProcessesByExactName(string exactProcessName, bool includeTree, out int matchedCount, out string firstError)
        {
            firstError = string.Empty;
            if (string.IsNullOrWhiteSpace(exactProcessName))
            {
                matchedCount = 0;
                return 0;
            }

            uint selfPid = (uint)Process.GetCurrentProcess().Id;
            List<uint> targets = new List<uint>();
            foreach (ProcessEntry p in ListRunningProcesses())
            {
                if (p.ProcessId == selfPid) continue;
                if (string.Equals(p.ProcessName, exactProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    targets.Add(p.ProcessId);
                }
            }

            matchedCount = targets.Count;
            return KillPids(targets, includeTree, out firstError);
        }
    }
}
