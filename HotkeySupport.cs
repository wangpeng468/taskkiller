using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace XTaskKiller
{
    public sealed class AppConfig
    {
        public const int CurrentLayoutVersion = 4;

        public uint Modifiers { get; set; }
        public Keys Key { get; set; }
        public bool TopMost { get; set; }
        public bool KillTree { get; set; }
        public bool DarkTheme { get; set; }
        public bool MiddleClickCloseTaskbarFolder { get; set; }
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        public int? WindowWidth { get; set; }
        public int? WindowHeight { get; set; }
        public bool Maximized { get; set; }
        public int LayoutVersion { get; set; }

        public AppConfig()
        {
            Modifiers = HotkeyHelper.MOD_CONTROL | HotkeyHelper.MOD_ALT;
            Key = Keys.K;
            TopMost = true;
            KillTree = false;
            DarkTheme = false;
            MiddleClickCloseTaskbarFolder = true;
            LayoutVersion = CurrentLayoutVersion;
        }
    }

    public static class HotkeyHelper
    {
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        public const uint MOD_WIN = 0x0008;
        public const uint MOD_NOREPEAT = 0x4000;

        public static bool IsModifierKey(Keys key)
        {
            return key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey
                || key == Keys.ShiftKey || key == Keys.LShiftKey || key == Keys.RShiftKey
                || key == Keys.Menu || key == Keys.LMenu || key == Keys.RMenu
                || key == Keys.LWin || key == Keys.RWin;
        }

        public static bool IsFunctionKey(Keys key)
        {
            return key >= Keys.F1 && key <= Keys.F24;
        }

        public static uint ModifiersFromKeyData(Keys modifiers)
        {
            uint result = 0;
            if ((modifiers & Keys.Control) == Keys.Control) result |= MOD_CONTROL;
            if ((modifiers & Keys.Alt) == Keys.Alt) result |= MOD_ALT;
            if ((modifiers & Keys.Shift) == Keys.Shift) result |= MOD_SHIFT;
            return result;
        }

        public static string Format(uint modifiers, Keys key)
        {
            List<string> parts = new List<string>();
            if ((modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((modifiers & MOD_ALT) != 0) parts.Add("Alt");
            if ((modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
            if ((modifiers & MOD_WIN) != 0) parts.Add("Win");
            if (key != Keys.None) parts.Add(key.ToString());
            return string.Join(" + ", parts.ToArray());
        }

        public static bool TryParse(string text, out uint modifiers, out Keys key)
        {
            modifiers = 0;
            key = Keys.None;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string[] tokens = text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in tokens)
            {
                string t = raw.Trim();
                if (string.Equals(t, "Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t, "Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_CONTROL;
                }
                else if (string.Equals(t, "Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_ALT;
                }
                else if (string.Equals(t, "Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_SHIFT;
                }
                else if (string.Equals(t, "Win", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= MOD_WIN;
                }
                else
                {
                    Keys parsed;
                    if (!Enum.TryParse(t, true, out parsed) || parsed == Keys.None || IsModifierKey(parsed))
                    {
                        return false;
                    }
                    key = parsed;
                }
            }

            if (key == Keys.None) return false;
            return modifiers != 0 || IsFunctionKey(key);
        }

        private static bool ParseBool(string v, bool fallback)
        {
            if (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (v == "0" || string.Equals(v, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int? ParseNullableInt(string v)
        {
            int val;
            return int.TryParse(v, out val) ? (int?)val : null;
        }

        public static AppConfig LoadOrCreateConfig(string path)
        {
            AppConfig cfg = new AppConfig();
            if (string.IsNullOrEmpty(path)) return cfg;

            if (!File.Exists(path))
            {
                SaveConfig(path, cfg);
                return cfg;
            }

            try
            {
                int loadedLayoutVersion = 1;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = line.Substring(0, idx).Trim();
                    string v = line.Substring(idx + 1).Trim();

                    if (string.Equals(k, "hotkey", StringComparison.OrdinalIgnoreCase))
                    {
                        uint mod;
                        Keys key;
                        if (TryParse(v, out mod, out key))
                        {
                            cfg.Modifiers = mod;
                            cfg.Key = key;
                        }
                    }
                    else if (string.Equals(k, "topmost", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.TopMost = ParseBool(v, cfg.TopMost);
                    }
                    else if (string.Equals(k, "kill_tree", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.KillTree = ParseBool(v, cfg.KillTree);
                    }
                    else if (string.Equals(k, "taskbar_mid_close", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.MiddleClickCloseTaskbarFolder = ParseBool(v, cfg.MiddleClickCloseTaskbarFolder);
                    }
                    else if (string.Equals(k, "theme", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(v, "dark", StringComparison.OrdinalIgnoreCase)) cfg.DarkTheme = true;
                        else if (string.Equals(v, "light", StringComparison.OrdinalIgnoreCase)) cfg.DarkTheme = false;
                    }
                    else if (string.Equals(k, "window_x", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.WindowX = ParseNullableInt(v);
                    }
                    else if (string.Equals(k, "window_y", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.WindowY = ParseNullableInt(v);
                    }
                    else if (string.Equals(k, "window_w", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.WindowWidth = ParseNullableInt(v);
                    }
                    else if (string.Equals(k, "window_h", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.WindowHeight = ParseNullableInt(v);
                    }
                    else if (string.Equals(k, "maximized", StringComparison.OrdinalIgnoreCase))
                    {
                        cfg.Maximized = ParseBool(v, cfg.Maximized);
                    }
                    else if (string.Equals(k, "layout_version", StringComparison.OrdinalIgnoreCase))
                    {
                        int lv;
                        if (int.TryParse(v, out lv)) loadedLayoutVersion = lv;
                    }
                }

                // Reset stale oversized window dimensions from older layouts while preserving user settings & position.
                if (loadedLayoutVersion < AppConfig.CurrentLayoutVersion)
                {
                    cfg.WindowWidth = null;
                    cfg.WindowHeight = null;
                    cfg.Maximized = false;
                }
                cfg.LayoutVersion = AppConfig.CurrentLayoutVersion;
            }
            catch
            {
                // Keep defaults when config file cannot be read.
            }

            return cfg;
        }

        public static void SaveConfig(string path, AppConfig cfg)
        {
            if (string.IsNullOrEmpty(path) || cfg == null) return;
            try
            {
                List<string> lines = new List<string>
                {
                    "layout_version=" + AppConfig.CurrentLayoutVersion,
                    "theme=" + (cfg.DarkTheme ? "dark" : "light"),
                    "hotkey=" + Format(cfg.Modifiers, cfg.Key),
                    "topmost=" + (cfg.TopMost ? "1" : "0"),
                    "kill_tree=" + (cfg.KillTree ? "1" : "0"),
                    "taskbar_mid_close=" + (cfg.MiddleClickCloseTaskbarFolder ? "1" : "0"),
                    "maximized=" + (cfg.Maximized ? "1" : "0")
                };
                if (cfg.WindowX.HasValue && cfg.WindowY.HasValue)
                {
                    lines.Add("window_x=" + cfg.WindowX.Value);
                    lines.Add("window_y=" + cfg.WindowY.Value);
                }
                if (cfg.WindowWidth.HasValue && cfg.WindowHeight.HasValue)
                {
                    lines.Add("window_w=" + cfg.WindowWidth.Value);
                    lines.Add("window_h=" + cfg.WindowHeight.Value);
                }
                File.WriteAllLines(path, lines.ToArray(), Encoding.UTF8);
            }
            catch
            {
                // Non-fatal if directory is read-only.
            }
        }

        public static bool IsRectVisibleOnAnyScreen(Rectangle rect)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return false;
            foreach (Screen screen in Screen.AllScreens)
            {
                Rectangle inter = Rectangle.Intersect(screen.WorkingArea, rect);
                if (inter.Width >= 60 && inter.Height >= 40)
                {
                    return true;
                }
            }
            return false;
        }
    }

    internal sealed class GlobalMouseHook : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;

        private readonly NativeMethods.LowLevelMouseProc _proc;
        private readonly Action _onLeftClick;
        private readonly Action _onRightClick;
        private IntPtr _hookHandle = IntPtr.Zero;
        private bool _swallowNextLeftUp;
        private bool _swallowNextRightUp;

        public bool IsInstalled { get { return _hookHandle != IntPtr.Zero; } }

        public GlobalMouseHook(Action onLeftClick, Action onRightClick)
        {
            _onLeftClick = onLeftClick;
            _onRightClick = onRightClick;
            _proc = HookCallback;
        }

        public bool Install()
        {
            if (_hookHandle != IntPtr.Zero) return true;
            _swallowNextLeftUp = false;
            _swallowNextRightUp = false;

            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = curModule != null ? NativeMethods.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                _hookHandle = NativeMethods.SetWindowsHookEx(WH_MOUSE_LL, _proc, hMod, 0);
            }
            return _hookHandle != IntPtr.Zero;
        }

        public void Uninstall()
        {
            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
            _swallowNextLeftUp = false;
            _swallowNextRightUp = false;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN)
                {
                    _swallowNextLeftUp = true;
                    if (_onLeftClick != null) _onLeftClick();
                    return (IntPtr)1;
                }
                if (msg == WM_LBUTTONUP && _swallowNextLeftUp)
                {
                    _swallowNextLeftUp = false;
                    return (IntPtr)1;
                }
                if (msg == WM_RBUTTONDOWN)
                {
                    _swallowNextRightUp = true;
                    if (_onRightClick != null) _onRightClick();
                    return (IntPtr)1;
                }
                if (msg == WM_RBUTTONUP && _swallowNextRightUp)
                {
                    _swallowNextRightUp = false;
                    return (IntPtr)1;
                }
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            Uninstall();
        }
    }
}
