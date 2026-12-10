using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("TaskKiller")]
[assembly: AssemblyDescription("轻量级 Windows 桌面进程定位与清理工具")]
[assembly: AssemblyProduct("TaskKiller")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("V1.1")]

namespace XTaskKiller
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            TrayCommand trayCommand;
            if (args.Length > 0 && TrayHandoff.TryParse(args[0], out trayCommand))
            {
                try
                {
                    using (var handoff = new TrayHandoff())
                    {
                        return RunMainForm(trayCommand, handoff);
                    }
                }
                catch (IOException)
                {
                    return 1;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return 1;
                }
            }

            if (args.Length > 0 && string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                return RunSelfTest();
            }
            if (args.Length > 0 && string.Equals(args[0], "--probe-taskbar", StringComparison.OrdinalIgnoreCase))
            {
                ProcessInspector.EnableDpiAwareness();
                return RunTaskbarProbe();
            }
            if (args.Length > 0 && string.Equals(args[0], "--test-parent", StringComparison.OrdinalIgnoreCase))
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                using (Process grandchild = Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--test-child",
                    UseShellExecute = false
                }))
                {
                    Thread.Sleep(15000);
                    try { if (grandchild != null && !grandchild.HasExited) grandchild.Kill(); } catch { }
                }
                return 0;
            }
            if (args.Length > 0 && string.Equals(args[0], "--test-child", StringComparison.OrdinalIgnoreCase))
            {
                Thread.Sleep(15000);
                return 0;
            }

            return RunMainForm(TrayCommand.Show, null);
        }

        private static int RunMainForm(TrayCommand command, TrayHandoff handoff)
        {
            ProcessInspector.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm(handoff == null))
            {
                if (handoff != null)
                {
                    TraySession session = handoff.ReceiveSession();
                    if (session == null) return 1;
                    handoff.Dispose();
                    form.ResumeFromTray(session, command);
                }

                if (command == TrayCommand.Menu)
                {
                    using (var context = new ApplicationContext())
                    {
                        form.FormClosed += delegate { context.ExitThread(); };
                        Application.Run(context);
                    }
                }
                else
                {
                    Application.Run(form);
                }
            }
            return 0;
        }

        private static int RunTaskbarProbe()
        {
            List<FolderWindowEntry> folders = TaskbarMiddleClickCloser.EnumerateOpenFolderWindows();
            Console.WriteLine("OpenFolders=" + folders.Count);
            foreach (FolderWindowEntry f in folders)
            {
                Console.WriteLine(string.Format("  Folder HWND=0x{0:X} Title='{1}'", f.Hwnd.ToInt64(), f.Title));
            }
            List<IntPtr> taskbars = TaskbarMiddleClickCloser.EnumerateTaskbarTopWindows();
            Console.WriteLine("Taskbars=" + taskbars.Count);
            foreach (IntPtr tb in taskbars)
            {
                var expandedFolders = new List<TaskbarMiddleClickCloser.ExpandedFolderButton>();
                List<KeyValuePair<string, System.Drawing.Rectangle>> btns = TaskbarMiddleClickCloser.CollectButtonsFromTaskbar(tb, expandedFolders);
                Console.WriteLine(string.Format("  Taskbar HWND=0x{0:X} Buttons={1}", tb.ToInt64(), btns.Count));
                foreach (KeyValuePair<string, System.Drawing.Rectangle> b in btns)
                {
                    if (expandedFolders.Exists(button => button.Name == b.Key
                        && button.Rect.Contains(b.Value.Left + b.Value.Width / 2, b.Value.Top + b.Value.Height / 2)))
                    {
                        Console.WriteLine(string.Format("    Btn '{0}' @ {1} => INDIVIDUAL EXPLORER BUTTON", b.Key, b.Value));
                        continue;
                    }
                    FolderMatchResult m = TaskbarFolderMatcher.EvaluateFolderButton(b.Key, folders);
                    string state = m.MatchedFolder != null
                        ? ("MATCH -> 0x" + m.MatchedFolder.Hwnd.ToInt64().ToString("X"))
                        : (string.IsNullOrEmpty(m.SkipReason) ? "IGNORE" : ("SKIP: " + m.SkipReason));
                    Console.WriteLine(string.Format("    Btn '{0}' @ {1} => {2}", b.Key, b.Value, state));
                }
            }
            return 0;
        }

        private static int RunSelfTest()
        {
            // 1. Verify current process path and running directory lookup.
            uint selfPid = (uint)Process.GetCurrentProcess().Id;
            string err;
            string selfPath = ProcessInspector.QueryProcessPath(selfPid, out err);
            if (string.IsNullOrEmpty(selfPath) || !File.Exists(selfPath))
            {
                Console.Error.WriteLine("FAIL: QueryProcessPath failed for self PID: " + err);
                return 1;
            }
            if (!string.Equals(Path.GetDirectoryName(selfPath), AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("FAIL: Directory mismatch: " + selfPath);
                return 1;
            }

            // 2. Verify snapshot listing and fuzzy search / exact-priority ranking.
            List<ProcessEntry> entries = ProcessInspector.ListRunningProcesses();
            if (entries.Count == 0 || !entries.Exists(delegate(ProcessEntry e) { return e.ProcessId == selfPid; }))
            {
                Console.Error.WriteLine("FAIL: ListRunningProcesses did not include self process.");
                return 1;
            }
            List<ProcessGroupSummary> fuzzy = ProcessInspector.FilterProcessGroups(new List<ProcessEntry>
            {
                new ProcessEntry { ProcessId = 10, ProcessName = "chromedriver.exe" },
                new ProcessEntry { ProcessId = 11, ProcessName = "chrome.exe" },
                new ProcessEntry { ProcessId = 12, ProcessName = "chrome.exe" },
                new ProcessEntry { ProcessId = 13, ProcessName = "my_chrome_helper.exe" }
            }, "chrome");
            if (fuzzy.Count != 3 || !string.Equals(fuzzy[0].ProcessName, "chrome.exe", StringComparison.OrdinalIgnoreCase) || fuzzy[0].Count != 2)
            {
                Console.Error.WriteLine("FAIL: Fuzzy search ranking/grouping mismatch.");
                return 1;
            }

            // 3. Verify window inspection and single-process termination.
            ProcessStartInfo notepadPsi = new ProcessStartInfo
            {
                FileName = "notepad.exe",
                WindowStyle = ProcessWindowStyle.Minimized
            };
            using (Process child = Process.Start(notepadPsi))
            {
                child.WaitForInputIdle(3000);
                IntPtr hwnd = child.MainWindowHandle;
                if (hwnd != IntPtr.Zero)
                {
                    TargetWindowInfo info = ProcessInspector.InspectWindow(hwnd);
                    if (info == null || info.ProcessId != (uint)child.Id || string.IsNullOrEmpty(info.RunningDirectory))
                    {
                        Console.Error.WriteLine("FAIL: InspectWindow returned invalid info.");
                        ProcessInspector.KillProcess((uint)child.Id, false);
                        return 1;
                    }
                }
                ProcessInspector.KillProcess((uint)child.Id, false);
                if (!child.WaitForExit(3000))
                {
                    Console.Error.WriteLine("FAIL: Child process did not exit after KillProcess.");
                    return 1;
                }
            }

            // 4. Verify child-only termination (KillChildProcesses kills grandchild while parent stays alive)
            //    and confirm fuzzy name never triggers KillProcessesByExactName.
            int fuzzyMatchCount;
            int fuzzyKilled = ProcessInspector.KillProcessesByExactName("taskkill", false, out fuzzyMatchCount, out err);
            if (fuzzyMatchCount != 0 || fuzzyKilled != 0)
            {
                Console.Error.WriteLine("FAIL: Fuzzy/partial name must not match KillProcessesByExactName.");
                return 1;
            }

            ProcessStartInfo parentPsi = new ProcessStartInfo
            {
                FileName = selfPath,
                Arguments = "--test-parent",
                UseShellExecute = false
            };
            using (Process parentProc = Process.Start(parentPsi))
            {
                uint parentPid = (uint)parentProc.Id;
                List<uint> descendants = new List<uint>();
                for (int i = 0; i < 30; i++)
                {
                    descendants = ProcessInspector.GetDescendantPids(parentPid);
                    if (descendants.Count > 0) break;
                    Thread.Sleep(100);
                }
                if (descendants.Count == 0)
                {
                    Console.Error.WriteLine("FAIL: Expected grandchild process not found. parentExited=" + parentProc.HasExited + ", parentPid=" + parentPid);
                    try { ProcessInspector.KillProcess(parentPid, true); } catch { }
                    return 1;
                }

                // Verify recursive ancestry chain lookup from grandchild -> parent -> self.
                uint grandchildPid = descendants[0];
                ProcessAncestryResult ancestry = ProcessInspector.InspectProcessAncestry(grandchildPid);
                if (ancestry.Target == null || ancestry.Target.ProcessId != grandchildPid
                    || ancestry.DirectLauncher == null || ancestry.DirectLauncher.ProcessId != parentPid
                    || ancestry.Chain.Count < 3
                    || !ancestry.Chain.Exists(delegate(ProcessChainNode n) { return n.ProcessId == selfPid; }))
                {
                    Console.Error.WriteLine("FAIL: Multi-level InspectProcessAncestry failed to trace parent and root.");
                    try { ProcessInspector.KillProcess(parentPid, true); } catch { }
                    return 1;
                }

                int foundCount;
                int killedChildren = ProcessInspector.KillChildProcesses(parentPid, out foundCount, out err);
                if (killedChildren != 1 || foundCount != 1)
                {
                    Console.Error.WriteLine("FAIL: KillChildProcesses expected 1 killed, got " + killedChildren + " (" + err + ")");
                    try { ProcessInspector.KillProcess(parentPid, true); } catch { }
                    return 1;
                }

                if (parentProc.HasExited)
                {
                    Console.Error.WriteLine("FAIL: Parent process should remain alive after KillChildProcesses.");
                    return 1;
                }
                if (ProcessInspector.GetDescendantPids(parentPid).Count != 0)
                {
                    Console.Error.WriteLine("FAIL: Descendant processes still remain after KillChildProcesses.");
                    try { ProcessInspector.KillProcess(parentPid, true); } catch { }
                    return 1;
                }

                ProcessInspector.KillProcess(parentPid, false);
                if (!parentProc.WaitForExit(3000))
                {
                    Console.Error.WriteLine("FAIL: Test parent process did not exit.");
                    return 1;
                }
            }

            // 5. Verify hotkey parsing/formatting and config persistence roundtrip.
            uint parsedMod;
            Keys parsedKey;
            if (!HotkeyHelper.TryParse("Ctrl + Shift + F9", out parsedMod, out parsedKey)
                || parsedMod != (HotkeyHelper.MOD_CONTROL | HotkeyHelper.MOD_SHIFT)
                || parsedKey != Keys.F9
                || HotkeyHelper.Format(parsedMod, parsedKey) != "Ctrl + Shift + F9")
            {
                Console.Error.WriteLine("FAIL: HotkeyHelper TryParse/Format mismatch.");
                return 1;
            }

            string tmpCfg = Path.Combine(Path.GetTempPath(), "taskkiller_test_" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                AppConfig created = HotkeyHelper.LoadOrCreateConfig(tmpCfg);
                if (!File.Exists(tmpCfg) || created.Key != Keys.K || !created.TopMost || created.KillTree || created.DarkTheme)
                {
                    Console.Error.WriteLine("FAIL: Auto-create default config mismatch (expected light theme by default).");
                    return 1;
                }

                AppConfig saved = new AppConfig
                {
                    Modifiers = parsedMod,
                    Key = parsedKey,
                    TopMost = false,
                    KillTree = true,
                    DarkTheme = true,
                    MiddleClickCloseTaskbarFolder = false,
                    WindowX = 120,
                    WindowY = 80,
                    WindowWidth = 640,
                    WindowHeight = 420,
                    Maximized = true
                };
                HotkeyHelper.SaveConfig(tmpCfg, saved);
                AppConfig loaded = HotkeyHelper.LoadOrCreateConfig(tmpCfg);
                if (loaded.Modifiers != parsedMod || loaded.Key != parsedKey || loaded.TopMost
                    || !loaded.KillTree || !loaded.DarkTheme || loaded.MiddleClickCloseTaskbarFolder || !loaded.Maximized
                    || loaded.WindowX != 120 || loaded.WindowY != 80
                    || loaded.WindowWidth != 640 || loaded.WindowHeight != 420)
                {
                    Console.Error.WriteLine("FAIL: Config roundtrip mismatch.");
                    return 1;
                }

                // Verify legacy config without current layout_version resets dimensions while keeping settings & theme.
                File.WriteAllLines(tmpCfg, new string[]
                {
                    "layout_version=2",
                    "theme=dark",
                    "hotkey=Ctrl + Shift + F9",
                    "topmost=0",
                    "kill_tree=1",
                    "window_x=200",
                    "window_y=150",
                    "window_w=900",
                    "window_h=900"
                });
                AppConfig migrated = HotkeyHelper.LoadOrCreateConfig(tmpCfg);
                if (migrated.Key != Keys.F9 || migrated.TopMost || !migrated.KillTree || !migrated.DarkTheme
                    || migrated.WindowX != 200 || migrated.WindowY != 150
                    || migrated.WindowWidth.HasValue || migrated.WindowHeight.HasValue)
                {
                    Console.Error.WriteLine("FAIL: Legacy config layout migration mismatch.");
                    return 1;
                }

                if (HotkeyHelper.IsRectVisibleOnAnyScreen(new System.Drawing.Rectangle(-99999, -99999, 500, 300)))
                {
                    Console.Error.WriteLine("FAIL: Off-screen bounds should be rejected.");
                    return 1;
                }
            }
            finally
            {
                try { if (File.Exists(tmpCfg)) File.Delete(tmpCfg); } catch { }
            }

            // 6. Verify TaskbarFolderMatcher Option-C rules (match single ungrouped folder, path-leaf match, reject merged/generic/other apps).
            List<FolderWindowEntry> folders = new List<FolderWindowEntry>
            {
                new FolderWindowEntry { Hwnd = new IntPtr(101), Title = "D:\\Workspaces\\x_taskkiller\u200E" },
                new FolderWindowEntry { Hwnd = new IntPtr(102), Title = "下载 - 文件资源管理器" },
                new FolderWindowEntry { Hwnd = new IntPtr(103), Title = "文件资源管理器" }
            };
            FolderWindowEntry m1 = TaskbarFolderMatcher.MatchSingleFolderButton("x_taskkiller - 文件资源管理器", folders);
            FolderWindowEntry m2 = TaskbarFolderMatcher.MatchSingleFolderButton("下载 - 1 个运行窗口", folders);
            FolderWindowEntry m3 = TaskbarFolderMatcher.MatchSingleFolderButton("文件资源管理器", folders);
            FolderMatchResult mergedRes = TaskbarFolderMatcher.EvaluateFolderButton("文件资源管理器 - 2 个运行窗口", folders);
            FolderWindowEntry otherApp = TaskbarFolderMatcher.MatchSingleFolderButton("Google Chrome", folders);
            if (m1 == null || m1.Hwnd != new IntPtr(101)
                || m2 == null || m2.Hwnd != new IntPtr(102)
                || m3 == null || m3.Hwnd != new IntPtr(103)
                || mergedRes.MatchedFolder != null || string.IsNullOrEmpty(mergedRes.SkipReason)
                || otherApp != null)
            {
                Console.Error.WriteLine("FAIL: TaskbarFolderMatcher Option-C rules mismatch.");
                return 1;
            }
            // When single named folder is open and Win10 button says generic "文件资源管理器 - 1 个运行窗口", it must match that 1 folder.
            List<FolderWindowEntry> singleNamed = new List<FolderWindowEntry>
            {
                new FolderWindowEntry { Hwnd = new IntPtr(201), Title = "本地磁盘 (D:)" }
            };
            FolderWindowEntry singleGenericMatch = TaskbarFolderMatcher.MatchSingleFolderButton("文件资源管理器 - 1 个运行窗口", singleNamed);
            if (singleGenericMatch == null || singleGenericMatch.Hwnd != new IntPtr(201))
            {
                Console.Error.WriteLine("FAIL: Single open folder should match generic single-window explorer button.");
                return 1;
            }

            // When two Quick-Access ("文件资源管理器") windows are open simultaneously, generic button must NOT match.
            folders.Add(new FolderWindowEntry { Hwnd = new IntPtr(104), Title = "文件资源管理器" });
            FolderMatchResult dupRes = TaskbarFolderMatcher.EvaluateFolderButton("文件资源管理器", folders);
            if (dupRes.MatchedFolder != null || string.IsNullOrEmpty(dupRes.SkipReason))
            {
                Console.Error.WriteLine("FAIL: Ambiguous generic explorer windows should not be closed.");
                return 1;
            }

            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            using (var reader = new BinaryReader(stream))
            {
                var session = new TraySession
                {
                    Search = "资源管理器", LockedName = "explorer", Pid = 42, ProcessCreated = 1234, Window = 123,
                    Status = "已选择", Tone = (int)StatusTone.Success, HotkeyModifiers = parsedMod,
                    HotkeyKey = (uint)parsedKey, HotkeyDisplay = HotkeyHelper.Format(parsedMod, parsedKey), MiddleClickClose = true
                };
                session.Write(writer);
                stream.Position = 0;
                TraySession restored = TraySession.Read(reader);
                if (restored.Search != session.Search || restored.LockedName != session.LockedName
                    || restored.Pid != session.Pid || restored.ProcessCreated != session.ProcessCreated
                    || restored.Window != session.Window || restored.Status != session.Status || restored.Tone != session.Tone
                    || restored.HotkeyModifiers != parsedMod || restored.HotkeyKey != (uint)parsedKey
                    || restored.HotkeyDisplay != session.HotkeyDisplay || restored.MiddleClickClose != session.MiddleClickClose)
                {
                    Console.Error.WriteLine("FAIL: Tray session handoff did not preserve process selection and shortcuts.");
                    return 1;
                }
            }

            Console.WriteLine("PASS: ProcessInspector, fuzzy ranking, child kill, ancestry, HotkeyHelper, taskbar folder match and tray session verified.");
            return 0;
        }
    }
}
