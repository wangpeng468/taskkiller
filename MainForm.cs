using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace XTaskKiller
{
    internal sealed class SuggestItem
    {
        public ProcessGroupSummary Summary { get; set; }
        public override string ToString()
        {
            return string.Format("{0} ({1})", Summary.ProcessName, Summary.Count);
        }
    }

    internal sealed class InstanceItem
    {
        public uint Pid { get; set; }
        public string Display { get; set; }
        public override string ToString() { return Display; }
    }

    internal enum StatusTone
    {
        Secondary,
        Accent,
        Success,
        Warn,
        Error
    }

    internal enum AnimKind
    {
        None,
        CollapseToTray
    }

    public sealed class MainForm : Form
    {
        private const int HOTKEY_ID = TrayHandoff.HotkeyId;
        private const int WM_HOTKEY = 0x0312;

        private readonly uint _selfPid = (uint)Process.GetCurrentProcess().Id;
        private readonly string _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "taskkiller.ini");
        private readonly AppConfig _config;

        private readonly HighlightOverlayForm _overlay = new HighlightOverlayForm();
        private readonly GlobalMouseHook _mouseHook;
        private readonly TaskbarMiddleClickCloser _taskbarCloser;
        private readonly Timer _hoverTimer = new Timer();
        private readonly Timer _animTimer = new Timer();

        private readonly NotifyIcon _trayIcon = new NotifyIcon();
        private readonly ContextMenuStrip _trayMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem _trayShowItem = new ToolStripMenuItem("显示主窗口");
        private readonly ToolStripMenuItem _trayPickItem = new ToolStripMenuItem("悬浮拾取窗口");
        private readonly ToolStripMenuItem _trayTopMostItem = new ToolStripMenuItem("窗口置顶");
        private readonly ToolStripMenuItem _trayMidCloseItem = new ToolStripMenuItem("任务栏中键关单开文件夹");
        private readonly ToolStripMenuItem _trayThemeItem = new ToolStripMenuItem("切换皮肤");
        private readonly ToolStripMenuItem _trayExitItem = new ToolStripMenuItem("退出 TaskKiller");

        private readonly List<Label> _cardLabels = new List<Label>();
        private readonly List<InputFramePanel> _inputFrames = new List<InputFramePanel>();

        private readonly RoundedCardPanel _headerCard = new RoundedCardPanel();
        private readonly CrosshairBox _crosshair = new CrosshairBox();
        private readonly Label _guideLabel = new Label();
        private readonly Label _statusLabel = new Label();
        private readonly ModernButton _elevateButton = new ModernButton();
        private readonly BadgeLabel _adminBadge = new BadgeLabel();

        private readonly Panel _compactPanel = new Panel();
        private readonly Label _compactStatusLabel = new Label();
        private readonly Label _compactWindowLabel = new Label();
        private readonly Label _compactProcessLabel = new Label();

        private readonly Panel _bodyPanel = new Panel();
        private readonly RoundedCardPanel _searchCard = new RoundedCardPanel();
        private readonly InputFramePanel _hotkeyFrame = new InputFramePanel();
        private readonly TextBox _hotkeyBox = new TextBox();
        private readonly Label _hotkeyHint = new Label();
        private readonly ThemeSwitchButton _themeButton = new ThemeSwitchButton();
        private readonly ModernToggleSwitch _topMostSwitch = new ModernToggleSwitch();

        private readonly InputFramePanel _searchFrame = new InputFramePanel();
        private readonly TextBox _searchBox = new TextBox();
        private readonly ClearIconButton _clearSearchButton = new ClearIconButton();
        private readonly ModernButton _refreshButton = new ModernButton();
        private readonly BadgeLabel _lockBadge = new BadgeLabel();
        private readonly RoundedCardPanel _suggestFrame = new RoundedCardPanel();
        private readonly ListBox _suggestList = new ListBox();
        private readonly DarkDropdown _instanceCombo = new DarkDropdown();

        private readonly RoundedCardPanel _infoCard = new RoundedCardPanel();
        private readonly TextBox _windowBox = new TextBox();
        private readonly TextBox _processBox = new TextBox();
        private readonly TextBox _mainProcBox = new TextBox();
        private readonly ModernButton _inspectMainButton = new ModernButton();
        private readonly ModernButton _chainButton = new ModernButton();
        private readonly ContextMenuStrip _chainMenu = new ContextMenuStrip();
        private readonly ToolTip _infoToolTip = new ToolTip();
        private readonly TextBox _dirBox = new TextBox();
        private readonly TextBox _exeBox = new TextBox();

        private readonly ModernCheckBox _killTreeCheck = new ModernCheckBox();
        private readonly ModernCheckBox _midCloseFolderCheck = new ModernCheckBox();
        private readonly ModernButton _openDirButton = new ModernButton();
        private readonly ModernButton _copyDirButton = new ModernButton();
        private readonly ModernButton _killButton = new ModernButton();
        private readonly ModernButton _killChildrenButton = new ModernButton();
        private readonly ModernButton _killAllMatchedButton = new ModernButton();

        private List<ProcessEntry> _processSnapshot = new List<ProcessEntry>();
        private string _lockedProcessName;
        private TargetWindowInfo _currentTarget;
        private ProcessAncestryResult _currentAncestry;
        private TargetWindowInfo _hoverCandidate;
        private IntPtr _lastPreviewHwnd = IntPtr.Zero;
        private StatusTone _statusTone = StatusTone.Secondary;
        private bool _isHoverPicking;
        private bool _isRecordingHotkey;
        private bool _suppressSearchTextEvent;
        private bool _suppressInstanceChangeEvent;
        private bool _uiReady;

        private bool _isCompactMode;
        private Size _normalMinimumSize;
        private Size _normalMaximumSize;
        private Rectangle _preCompactBounds;
        private bool _preCompactTopMost;

        private AnimKind _animKind = AnimKind.None;
        private readonly Stopwatch _animStopwatch = new Stopwatch();
        private const double CollapseAnimDurationMs = 175.0;
        private Rectangle _animStartBounds;
        private Rectangle _animEndBounds;
        private TrayZoomGhostForm _animGhost;
        private bool _allowExit;
        private bool _ownsTrayRuntime;
        private bool _preparingTray;

        public MainForm() : this(true) { }

        internal MainForm(bool ownsTrayRuntime)
        {
            _ownsTrayRuntime = ownsTrayRuntime;
            _config = HotkeyHelper.LoadOrCreateConfig(_configPath);
            Theme.IsDark = _config.DarkTheme;

            _mouseHook = new GlobalMouseHook(OnHoverHookLeftClick, OnHoverHookRightClick);
            _taskbarCloser = new TaskbarMiddleClickCloser(OnTaskbarFolderClosed, OnTaskbarFolderSkipped, TrimTrayWorkingSet);
            _hoverTimer.Interval = 35;
            _hoverTimer.Tick += OnHoverTimerTick;
            _animTimer.Interval = 10;
            _animTimer.Tick += OnAnimTimerTick;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "TaskKiller V1.1";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(540, 539);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            TopMost = _config.TopMost;

            try
            {
                Icon embeddedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embeddedIcon != null) Icon = embeddedIcon;
            }
            catch { }

            BuildLayout();
            ResumeLayout(false);
            PerformLayout();

            _normalMinimumSize = Size;
            _normalMaximumSize = new Size(1600, Size.Height);
            MinimumSize = _normalMinimumSize;
            MaximumSize = _normalMaximumSize;

            RestoreWindowPlacement();
            InitializeTrayIcon();
            ApplyTheme();
            RefreshProcessSnapshot();
            UpdateSuggestList(string.Empty);
            UpdateLockIndicator();
            UpdateActionButtons();
        }

        private void RestoreWindowPlacement()
        {
            if (_config.WindowWidth.HasValue)
            {
                int w = Math.Max(MinimumSize.Width, Math.Min(MaximumSize.Width, _config.WindowWidth.Value));
                int h = _normalMinimumSize.Height;

                if (_config.WindowX.HasValue && _config.WindowY.HasValue)
                {
                    Rectangle candidate = new Rectangle(_config.WindowX.Value, _config.WindowY.Value, w, h);
                    if (HotkeyHelper.IsRectVisibleOnAnyScreen(candidate))
                    {
                        StartPosition = FormStartPosition.Manual;
                        Bounds = candidate;
                    }
                    else
                    {
                        Size = new Size(w, h);
                    }
                }
                else
                {
                    Size = new Size(w, h);
                }
            }
            else if (_config.WindowX.HasValue && _config.WindowY.HasValue)
            {
                Rectangle candidate = new Rectangle(_config.WindowX.Value, _config.WindowY.Value, Width, Height);
                if (HotkeyHelper.IsRectVisibleOnAnyScreen(candidate))
                {
                    StartPosition = FormStartPosition.Manual;
                    Location = new Point(_config.WindowX.Value, _config.WindowY.Value);
                }
            }
        }

        private void BuildLayout()
        {
            // 1. Header Card
            _headerCard.Location = new Point(12, 10);
            _headerCard.Size = new Size(516, 64);
            _headerCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_headerCard);

            _crosshair.Location = new Point(10, 9);
            _crosshair.MouseDown += OnCrosshairMouseDown;
            _crosshair.MouseMove += OnCrosshairMouseMove;
            _crosshair.MouseUp += OnCrosshairMouseUp;
            _crosshair.MouseCaptureChanged += OnCrosshairCaptureChanged;
            _headerCard.Controls.Add(_crosshair);

            _guideLabel.Text = "拖动准星 · 快捷键悬浮拾取 · 下方模糊搜索锁定";
            _guideLabel.Location = new Point(66, 11);
            _guideLabel.Size = new Size(330, 20);
            _guideLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _guideLabel.Font = new Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            _headerCard.Controls.Add(_guideLabel);

            bool isAdmin = ProcessInspector.IsAdministrator();
            _statusLabel.Location = new Point(66, 35);
            _statusLabel.Size = new Size(330, 19);
            _statusLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _statusLabel.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            _statusLabel.AutoEllipsis = true;
            _headerCard.Controls.Add(_statusLabel);
            SetStatus(
                isAdmin ? "已获管理员权限，可定位与结束高权限进程" : "普通用户权限，如需管理高权限窗口可点击提权",
                isAdmin ? StatusTone.Success : StatusTone.Secondary);

            if (!isAdmin)
            {
                _elevateButton.Text = "以管理员重启";
                _elevateButton.Location = new Point(402, 18);
                _elevateButton.Size = new Size(102, 28);
                _elevateButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                _elevateButton.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
                _elevateButton.Variant = ButtonVariant.Accent;
                _elevateButton.Click += OnElevateClick;
                _headerCard.Controls.Add(_elevateButton);
            }
            else
            {
                _adminBadge.Location = new Point(414, 20);
                _adminBadge.Size = new Size(90, 24);
                _adminBadge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                _adminBadge.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
                _headerCard.Controls.Add(_adminBadge);
            }

            // Compact preview panel inside header card
            _compactPanel.Location = new Point(66, 6);
            _compactPanel.Size = new Size(338, 52);
            _compactPanel.Visible = false;

            _compactStatusLabel.Location = new Point(0, 0);
            _compactStatusLabel.Size = new Size(338, 17);
            _compactStatusLabel.Font = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Bold);
            _compactPanel.Controls.Add(_compactStatusLabel);

            _compactWindowLabel.Location = new Point(0, 17);
            _compactWindowLabel.Size = new Size(338, 17);
            _compactWindowLabel.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            _compactWindowLabel.AutoEllipsis = true;
            _compactPanel.Controls.Add(_compactWindowLabel);

            _compactProcessLabel.Location = new Point(0, 35);
            _compactProcessLabel.Size = new Size(338, 17);
            _compactProcessLabel.Font = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Regular);
            _compactProcessLabel.AutoEllipsis = true;
            _compactPanel.Controls.Add(_compactProcessLabel);

            _headerCard.Controls.Add(_compactPanel);

            // 2. Body Panel
            _bodyPanel.Location = new Point(0, 74);
            _bodyPanel.Size = new Size(540, 465);
            _bodyPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(_bodyPanel);

            // 2A. Search & Hotkey Card (4-row search result list)
            _searchCard.Location = new Point(12, 8);
            _searchCard.Size = new Size(516, 212);
            _searchCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _bodyPanel.Controls.Add(_searchCard);

            AddCardLabel(_searchCard, "拾取热键", 12, 14);
            _hotkeyBox.ReadOnly = true;
            _hotkeyBox.Text = HotkeyHelper.Format(_config.Modifiers, _config.Key);
            _hotkeyBox.ShortcutsEnabled = false;
            _hotkeyBox.Font = new Font("Consolas", 9.5F, FontStyle.Bold);
            _hotkeyBox.Enter += OnHotkeyBoxEnter;
            _hotkeyBox.Leave += OnHotkeyBoxLeave;
            _hotkeyBox.KeyDown += OnHotkeyBoxKeyDown;
            _hotkeyFrame.Location = new Point(80, 10);
            _hotkeyFrame.Size = new Size(148, 26);
            _hotkeyFrame.AttachInput(_hotkeyBox);
            _inputFrames.Add(_hotkeyFrame);
            _searchCard.Controls.Add(_hotkeyFrame);

            _hotkeyHint.Text = "点击修改";
            _hotkeyHint.Location = new Point(234, 15);
            _hotkeyHint.Size = new Size(64, 18);
            _hotkeyHint.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular);
            _searchCard.Controls.Add(_hotkeyHint);

            _themeButton.Location = new Point(312, 11);
            _themeButton.Size = new Size(84, 24);
            _themeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _themeButton.Font = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Bold);
            _themeButton.Click += OnThemeToggleClick;
            _searchCard.Controls.Add(_themeButton);

            _topMostSwitch.Text = "窗口置顶";
            _topMostSwitch.Location = new Point(406, 11);
            _topMostSwitch.Size = new Size(98, 24);
            _topMostSwitch.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _topMostSwitch.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold);
            _topMostSwitch.Checked = _config.TopMost;
            _topMostSwitch.CheckedChanged += OnTopMostChanged;
            _searchCard.Controls.Add(_topMostSwitch);

            AddCardLabel(_searchCard, "进程搜索", 12, 47);
            _searchBox.Enter += OnSearchBoxEnter;
            _searchBox.TextChanged += OnSearchBoxTextChanged;
            _searchBox.PreviewKeyDown += OnSearchBoxPreviewKeyDown;
            _searchBox.KeyDown += OnSearchBoxKeyDown;
            _clearSearchButton.Click += OnClearSearchClick;
            _searchFrame.Location = new Point(80, 43);
            _searchFrame.Size = new Size(198, 26);
            _searchFrame.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _searchFrame.AttachInput(_searchBox);
            _searchFrame.AttachRightButton(_clearSearchButton);
            _inputFrames.Add(_searchFrame);
            _searchCard.Controls.Add(_searchFrame);

            _refreshButton.Text = "刷新";
            _refreshButton.Location = new Point(284, 43);
            _refreshButton.Size = new Size(52, 26);
            _refreshButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _refreshButton.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            _refreshButton.Variant = ButtonVariant.Secondary;
            _refreshButton.Click += OnRefreshClick;
            _searchCard.Controls.Add(_refreshButton);

            _lockBadge.Location = new Point(342, 43);
            _lockBadge.Size = new Size(162, 26);
            _lockBadge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _lockBadge.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
            _searchCard.Controls.Add(_lockBadge);

            // Fixed 4-row suggestion list (4 * 23 + 4 = 96px)
            _suggestFrame.Location = new Point(80, 75);
            _suggestFrame.Size = new Size(424, 96);
            _suggestFrame.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _suggestFrame.CornerRadius = 6;
            _suggestFrame.UseInputPalette = true;
            _suggestFrame.Padding = new Padding(2);
            _searchCard.Controls.Add(_suggestFrame);

            _suggestList.Dock = DockStyle.Fill;
            _suggestList.BorderStyle = BorderStyle.None;
            _suggestList.DrawMode = DrawMode.OwnerDrawFixed;
            _suggestList.ItemHeight = 23;
            _suggestList.IntegralHeight = false;
            _suggestList.DrawItem += OnSuggestListDrawItem;
            _suggestList.Click += OnSuggestListClick;
            _suggestList.KeyDown += OnSuggestListKeyDown;
            _suggestFrame.Controls.Add(_suggestList);

            AddCardLabel(_searchCard, "指定实例", 12, 181);
            _instanceCombo.Location = new Point(80, 177);
            _instanceCombo.Size = new Size(424, 26);
            _instanceCombo.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _instanceCombo.SelectedIndexChanged += OnInstanceComboChanged;
            _searchCard.Controls.Add(_instanceCombo);

            // 2B. Process Info Card
            _infoCard.Location = new Point(12, 228);
            _infoCard.Size = new Size(516, 157);
            _infoCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _bodyPanel.Controls.Add(_infoCard);

            AddInfoRow(_infoCard, "目标窗口", _windowBox, 10);
            AddInfoRow(_infoCard, "所属进程", _processBox, 39);

            AddCardLabel(_infoCard, "主进程链", 12, 72);
            _mainProcBox.ReadOnly = true;
            InputFramePanel mainProcFrame = new InputFramePanel
            {
                Location = new Point(80, 68),
                Size = new Size(254, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            mainProcFrame.AttachInput(_mainProcBox);
            _inputFrames.Add(mainProcFrame);
            _infoCard.Controls.Add(mainProcFrame);

            Font miniActionFont = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
            _inspectMainButton.Text = "查看主进程";
            _inspectMainButton.Location = new Point(340, 68);
            _inspectMainButton.Size = new Size(84, 24);
            _inspectMainButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _inspectMainButton.Font = miniActionFont;
            _inspectMainButton.Variant = ButtonVariant.Accent;
            _inspectMainButton.Click += OnInspectMainProcessClick;
            _infoCard.Controls.Add(_inspectMainButton);

            _chainButton.Text = "启动链 ▾";
            _chainButton.Location = new Point(428, 68);
            _chainButton.Size = new Size(76, 24);
            _chainButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _chainButton.Font = miniActionFont;
            _chainButton.Variant = ButtonVariant.Secondary;
            _chainButton.Click += OnChainButtonClick;
            _infoCard.Controls.Add(_chainButton);

            _chainMenu.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular);
            _chainMenu.Renderer = new TrayMenuRenderer();

            AddInfoRow(_infoCard, "运行目录", _dirBox, 97);
            AddInfoRow(_infoCard, "程序路径", _exeBox, 126);

            // 2C. Bottom Action Area
            _killTreeCheck.Text = "结束指定进程时同时结束进程树（含子进程）";
            _killTreeCheck.Location = new Point(14, 393);
            _killTreeCheck.Size = new Size(292, 24);
            _killTreeCheck.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _killTreeCheck.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            _killTreeCheck.Checked = _config.KillTree;
            _killTreeCheck.CheckedChanged += OnKillTreeChanged;
            _bodyPanel.Controls.Add(_killTreeCheck);

            _midCloseFolderCheck.Text = "任务栏中键关单开文件夹";
            _midCloseFolderCheck.Location = new Point(320, 393);
            _midCloseFolderCheck.Size = new Size(206, 24);
            _midCloseFolderCheck.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _midCloseFolderCheck.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            _midCloseFolderCheck.Checked = _config.MiddleClickCloseTaskbarFolder;
            _midCloseFolderCheck.CheckedChanged += OnMidCloseFolderChanged;
            _infoToolTip.SetToolTip(_midCloseFolderCheck, "开启后，在任务栏未合并的独立文件夹图标上按鼠标中键可直接关闭该文件夹（合并分组不生效）");
            _bodyPanel.Controls.Add(_midCloseFolderCheck);

            Font actionFont = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Bold);

            _openDirButton.Text = "打开目录";
            _openDirButton.Location = new Point(12, 425);
            _openDirButton.Size = new Size(78, 30);
            _openDirButton.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _openDirButton.Font = actionFont;
            _openDirButton.Variant = ButtonVariant.Secondary;
            _openDirButton.Click += OnOpenDirClick;
            _bodyPanel.Controls.Add(_openDirButton);

            _copyDirButton.Text = "复制目录";
            _copyDirButton.Location = new Point(96, 425);
            _copyDirButton.Size = new Size(78, 30);
            _copyDirButton.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _copyDirButton.Font = actionFont;
            _copyDirButton.Variant = ButtonVariant.Secondary;
            _copyDirButton.Click += OnCopyDirClick;
            _bodyPanel.Controls.Add(_copyDirButton);

            _killButton.Text = "结束指定进程";
            _killButton.Location = new Point(194, 425);
            _killButton.Size = new Size(106, 30);
            _killButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _killButton.Font = actionFont;
            _killButton.Variant = ButtonVariant.DangerRed;
            _killButton.Click += OnKillClick;
            _bodyPanel.Controls.Add(_killButton);

            _killChildrenButton.Text = "结束所有子进程";
            _killChildrenButton.Location = new Point(306, 425);
            _killChildrenButton.Size = new Size(114, 30);
            _killChildrenButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _killChildrenButton.Font = actionFont;
            _killChildrenButton.Variant = ButtonVariant.DangerOrange;
            _killChildrenButton.Click += OnKillChildrenClick;
            _bodyPanel.Controls.Add(_killChildrenButton);

            _killAllMatchedButton.Text = "结束全部同名";
            _killAllMatchedButton.Location = new Point(426, 425);
            _killAllMatchedButton.Size = new Size(102, 30);
            _killAllMatchedButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _killAllMatchedButton.Font = actionFont;
            _killAllMatchedButton.Variant = ButtonVariant.DangerCrimson;
            _killAllMatchedButton.Click += OnKillAllMatchedClick;
            _bodyPanel.Controls.Add(_killAllMatchedButton);
        }

        private void AddCardLabel(Control parent, string text, int x, int y)
        {
            Label lbl = new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(64, 18),
                Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular)
            };
            _cardLabels.Add(lbl);
            parent.Controls.Add(lbl);
        }

        private void AddInfoRow(Control parent, string labelText, TextBox box, int y)
        {
            AddCardLabel(parent, labelText, 12, y + 4);
            box.ReadOnly = true;
            InputFramePanel frame = new InputFramePanel
            {
                Location = new Point(80, y),
                Size = new Size(424, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            frame.AttachInput(box);
            _inputFrames.Add(frame);
            parent.Controls.Add(frame);
        }

        private void InitializeTrayIcon()
        {
            _trayShowItem.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            _trayShowItem.Click += delegate { ShowFromTray(); };

            _trayPickItem.Click += delegate
            {
                if (_isHoverPicking) StopHoverPick(cancelled: true);
                else StartHoverPick();
            };

            _trayTopMostItem.Click += delegate
            {
                _topMostSwitch.Checked = !_topMostSwitch.Checked;
            };

            _trayMidCloseItem.Click += delegate
            {
                _midCloseFolderCheck.Checked = !_midCloseFolderCheck.Checked;
            };

            _trayThemeItem.Click += OnThemeToggleClick;
            _trayExitItem.Click += delegate { ExitApplication(); };

            _trayMenu.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            _trayMenu.Renderer = new TrayMenuRenderer();
            _trayMenu.Closed += delegate { QueueTrayHandoff(); };
            _trayMenu.Items.AddRange(new ToolStripItem[]
            {
                _trayShowItem,
                _trayPickItem,
                new ToolStripSeparator(),
                _trayTopMostItem,
                _trayMidCloseItem,
                _trayThemeItem,
                new ToolStripSeparator(),
                _trayExitItem
            });

            _trayIcon.Icon = Icon ?? SystemIcons.Application;
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.MouseClick += OnTrayIconMouseClick;
            _trayIcon.Visible = _ownsTrayRuntime;
            SyncTrayState();
        }

        private void SyncTrayState()
        {
            string hk = HotkeyHelper.Format(_config.Modifiers, _config.Key);
            _trayPickItem.Text = string.Format("悬浮拾取窗口 ({0})", hk);
            _trayTopMostItem.Checked = _topMostSwitch.Checked;
            _trayMidCloseItem.Checked = _midCloseFolderCheck.Checked;
            _trayThemeItem.Text = Theme.IsDark ? "切换为极简白皮肤" : "切换为暗夜黑皮肤";

            string tip = string.Format("TaskKiller - 热键 {0}", hk);
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            _trayMenu.Invalidate(true);
        }

        private void OnTrayIconMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowFromTray();
            }
        }

        private void DisposeAnimGhost()
        {
            if (_animGhost != null)
            {
                if (!_animGhost.IsDisposed)
                {
                    _animGhost.Close();
                    _animGhost.Dispose();
                }
                _animGhost = null;
            }
        }

        private void CancelTrayAnimation()
        {
            if (_animKind == AnimKind.None) return;
            _animTimer.Stop();
            _animKind = AnimKind.None;
            DisposeAnimGhost();
            Opacity = 1.0;
        }

        private Bitmap CaptureWindowBitmap()
        {
            int w = Math.Max(1, Width);
            int h = Math.Max(1, Height);
            Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            Rectangle vs = SystemInformation.VirtualScreen;
            if (Visible && WindowState == FormWindowState.Normal && vs.Contains(Bounds))
            {
                try
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(Left, Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                    }
                    return bmp;
                }
                catch { }
            }

            DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
            return bmp;
        }

        private Rectangle GetTrayMiniRect(int w, int h)
        {
            Screen primary = Screen.PrimaryScreen;
            Rectangle bounds = primary.Bounds;
            Rectangle wa = primary.WorkingArea;
            Point fallback;
            if (wa.Bottom < bounds.Bottom)
            {
                fallback = new Point(bounds.Right - 64, wa.Bottom + (bounds.Bottom - wa.Bottom) / 2);
            }
            else if (wa.Top > bounds.Top)
            {
                fallback = new Point(bounds.Right - 64, bounds.Top + (wa.Top - bounds.Top) / 2);
            }
            else if (wa.Right < bounds.Right)
            {
                fallback = new Point(wa.Right + (bounds.Right - wa.Right) / 2, bounds.Bottom - 48);
            }
            else
            {
                fallback = new Point(wa.Right - 64, wa.Bottom - 16);
            }

            Point center = ProcessInspector.GetSystemTrayCenter(fallback);
            return new Rectangle(center.X - w / 2, center.Y - h / 2, w, h);
        }

        public void StartMinimizeToTrayAnimation()
        {
            if (_isCompactMode || _isHoverPicking) return;
            if (_animKind != AnimKind.None) CancelTrayAnimation();
            if (!Visible || WindowState == FormWindowState.Minimized) return;

            SaveCurrentConfig();
            _animStartBounds = Bounds;
            _animEndBounds = GetTrayMiniRect(24, 18);

            Bitmap snapshot = CaptureWindowBitmap();
            _animGhost = new TrayZoomGhostForm(snapshot, _animStartBounds, true);
            _animGhost.EnsureReady();
            _animGhost.RenderFrame(_animStartBounds, 255);
            _animGhost.Show();
            Hide();

            _animKind = AnimKind.CollapseToTray;
            _animStopwatch.Restart();
            _animTimer.Start();
        }

        public void ShowFromTray()
        {
            if (_animKind != AnimKind.None)
            {
                CancelTrayAnimation();
            }

            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Opacity = 1.0;
            if (!Visible)
            {
                Show();
            }
            Activate();
        }

        public void ExitApplication()
        {
            _allowExit = true;
            Close();
        }

        private void OnAnimTimerTick(object sender, EventArgs e)
        {
            if (_animKind != AnimKind.CollapseToTray || _animGhost == null)
            {
                _animTimer.Stop();
                return;
            }

            double t = Math.Min(1.0, _animStopwatch.Elapsed.TotalMilliseconds / CollapseAnimDurationMs);
            // SmoothStep S-curve for fluid acceleration and soft settle into the system tray.
            double ease = t * t * (3.0 - 2.0 * t);
            Rectangle curBounds = InterpolateRect(_animStartBounds, _animEndBounds, ease);
            byte alpha = (byte)Math.Max(10, (int)Math.Round(255.0 * (1.0 - 0.90 * ease)));
            _animGhost.RenderFrame(curBounds, alpha);

            if (t >= 1.0)
            {
                _animTimer.Stop();
                _animKind = AnimKind.None;
                DisposeAnimGhost();
                QueueTrayHandoff();
            }
        }

        private void SetTrayRuntime(bool ownsRuntime)
        {
            _ownsTrayRuntime = ownsRuntime;
            _trayIcon.Visible = ownsRuntime;
            _taskbarCloser.Enabled = ownsRuntime && _config.MiddleClickCloseTaskbarFolder;
            if (IsHandleCreated)
            {
                if (ownsRuntime) RegisterCurrentHotkey(showErrorInStatus: true);
                else NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID);
            }
        }

        private void QueueTrayHandoff()
        {
            if (!_uiReady || _allowExit || Visible || !IsHandleCreated || IsDisposed) return;
            BeginInvoke((MethodInvoker)delegate
            {
                if (Visible || _trayMenu.Visible || _allowExit || !_ownsTrayRuntime || _preparingTray || _animKind != AnimKind.None) return;
                _preparingTray = true;
                TrayHandoff.Prepare(successor =>
                {
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _preparingTray = false;
                            using (successor)
                            {
                                if (Visible || _trayMenu.Visible || _allowExit || _animKind != AnimKind.None) return;
                                if (successor != null && successor.TransferOwnership(CaptureTraySession(),
                                    () => SetTrayRuntime(false), () => SetTrayRuntime(true)))
                                {
                                    ExitApplication();
                                }
                                else
                                {
                                    TrimTrayWorkingSet();
                                }
                            }
                        });
                    }
                    catch (InvalidOperationException)
                    {
                        if (successor != null) successor.Dispose();
                    }
                });
            });
        }

        private TraySession CaptureTraySession()
        {
            var session = new TraySession
            {
                Search = _searchBox.Text,
                LockedName = _lockedProcessName ?? string.Empty,
                Status = _statusLabel.Text,
                Tone = (int)_statusTone,
                HotkeyModifiers = _config.Modifiers,
                HotkeyKey = (uint)_config.Key,
                HotkeyDisplay = HotkeyHelper.Format(_config.Modifiers, _config.Key),
                MiddleClickClose = _config.MiddleClickCloseTaskbarFolder
            };
            if (_currentTarget != null)
            {
                session.Pid = _currentTarget.ProcessId;
                session.Window = _currentTarget.Hwnd.ToInt64();
                session.ProcessCreated = _currentAncestry != null && _currentAncestry.Target != null
                    ? _currentAncestry.Target.CreationTimeUtc
                    : ProcessInspector.QueryProcessCreationTime(session.Pid);
            }
            return session;
        }

        internal void ResumeFromTray(TraySession session, TrayCommand command)
        {
            IntPtr hwnd = Handle;
            _suppressSearchTextEvent = true;
            _searchBox.Text = session.Search;
            _searchBox.SelectionStart = _searchBox.TextLength;
            _suppressSearchTextEvent = false;
            UpdateSuggestList(session.Search);
            SetStatus(session.Status, (StatusTone)session.Tone);

            if (session.Pid != 0)
            {
                bool restored = false;
                if (session.ProcessCreated != 0 && ProcessInspector.QueryProcessCreationTime(session.Pid) == session.ProcessCreated)
                {
                    TargetWindowInfo target = session.Window != 0
                        ? ProcessInspector.InspectWindow(new IntPtr(session.Window))
                        : null;
                    if (target == null || target.ProcessId != session.Pid)
                        target = ProcessInspector.InspectProcessById(session.Pid);
                    if (target != null && (string.IsNullOrEmpty(session.LockedName)
                        || string.Equals(target.ProcessName, session.LockedName, StringComparison.OrdinalIgnoreCase)))
                    {
                        ApplyTargetInfo(target, updateStatus: false, lockFromWindow: false);
                        if (!string.IsNullOrEmpty(session.LockedName))
                            LockProcessName(session.LockedName, session.Pid, syncSearchText: false, updateStatusOnFinish: false);
                        restored = _currentTarget != null && _currentTarget.ProcessId == session.Pid
                            && ProcessInspector.QueryProcessCreationTime(session.Pid) == session.ProcessCreated;
                    }
                }

                if (!restored)
                {
                    ClearLockedState();
                    SetStatus("原选中的进程已退出或无法核验，请重新选择", StatusTone.Warn);
                }
            }

            _uiReady = true;
            SetTrayRuntime(true);
            if (command == TrayCommand.Pick) BeginInvoke((MethodInvoker)StartHoverPick);
            else if (command == TrayCommand.Menu)
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    NativeMethods.SetForegroundWindow(hwnd);
                    _trayMenu.Show(Cursor.Position);
                    NativeMethods.SetForegroundWindow(_trayMenu.Handle);
                });
            }
        }

        private void TrimTrayWorkingSet()
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke((MethodInvoker)delegate
            {
                if (!Visible) NativeMethods.EmptyWorkingSet(NativeMethods.GetCurrentProcess());
            });
        }

        private static Rectangle InterpolateRect(Rectangle from, Rectangle to, double progress)
        {
            int x = from.X + (int)Math.Round((to.X - from.X) * progress);
            int y = from.Y + (int)Math.Round((to.Y - from.Y) * progress);
            int w = from.Width + (int)Math.Round((to.Width - from.Width) * progress);
            int h = from.Height + (int)Math.Round((to.Height - from.Height) * progress);
            return new Rectangle(x, y, w, h);
        }

        private void ApplyTheme()
        {
            BackColor = Theme.CanvasBg;
            ForeColor = Theme.TextPrimary;
            _bodyPanel.BackColor = Theme.CanvasBg;

            _headerCard.SyncBackColor();
            _searchCard.SyncBackColor();
            _infoCard.SyncBackColor();
            _suggestFrame.SyncBackColor();

            _guideLabel.BackColor = Theme.CardBg;
            _guideLabel.ForeColor = Theme.TextPrimary;
            _statusLabel.BackColor = Theme.CardBg;
            ApplyStatusToneColor();

            _hotkeyHint.BackColor = Theme.CardBg;
            _hotkeyHint.ForeColor = Theme.TextMuted;

            _compactPanel.BackColor = Theme.CardBg;
            _compactStatusLabel.BackColor = Theme.CardBg;
            _compactStatusLabel.ForeColor = Theme.AccentCyan;
            _compactWindowLabel.BackColor = Theme.CardBg;
            _compactWindowLabel.ForeColor = Theme.TextPrimary;
            _compactProcessLabel.BackColor = Theme.CardBg;
            _compactProcessLabel.ForeColor = Theme.TextSecondary;

            foreach (Label lbl in _cardLabels)
            {
                lbl.BackColor = Theme.CardBg;
                lbl.ForeColor = Theme.TextSecondary;
            }
            foreach (InputFramePanel frame in _inputFrames)
            {
                frame.SyncTheme();
            }

            _suggestList.BackColor = Theme.InputBg;
            _suggestList.ForeColor = Theme.TextPrimary;

            if (ProcessInspector.IsAdministrator())
            {
                _adminBadge.SetBadge("● 管理员", Theme.SuccessBg, Theme.SuccessGreen, Theme.SuccessBorder);
            }

            UpdateLockIndicator();

            if (IsHandleCreated)
            {
                ProcessInspector.ApplyTitleBarTheme(Handle, Theme.IsDark);
                if (_suggestList.IsHandleCreated)
                {
                    ProcessInspector.ApplyScrollBarTheme(_suggestList.Handle, Theme.IsDark);
                }
            }

            SyncTrayState();
            Invalidate(true);
            Update();
        }

        private void SetStatus(string text, StatusTone tone)
        {
            _statusLabel.Text = text;
            _statusTone = tone;
            ApplyStatusToneColor();
        }

        private void ApplyStatusToneColor()
        {
            switch (_statusTone)
            {
                case StatusTone.Accent: _statusLabel.ForeColor = Theme.AccentCyan; break;
                case StatusTone.Success: _statusLabel.ForeColor = Theme.SuccessGreen; break;
                case StatusTone.Warn: _statusLabel.ForeColor = Theme.WarnAmber; break;
                case StatusTone.Error: _statusLabel.ForeColor = Theme.ErrorText; break;
                default: _statusLabel.ForeColor = Theme.TextSecondary; break;
            }
        }

        private void OnThemeToggleClick(object sender, EventArgs e)
        {
            _config.DarkTheme = !_config.DarkTheme;
            Theme.IsDark = _config.DarkTheme;
            ApplyTheme();
            if (_uiReady) SaveCurrentConfig();
        }

        private void OnSuggestListDrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _suggestList.Items.Count) return;

            SuggestItem item = _suggestList.Items[e.Index] as SuggestItem;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = selected ? Theme.ListSelectedBg : Theme.InputBg;

            using (SolidBrush b = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(b, e.Bounds);
            }

            if (selected)
            {
                using (SolidBrush bar = new SolidBrush(Theme.AccentCyan))
                {
                    e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 2, 3, e.Bounds.Height - 4);
                }
            }

            string procName = item != null ? item.Summary.ProcessName : _suggestList.Items[e.Index].ToString();
            string countText = item != null ? string.Format("{0} 个实例", item.Summary.Count) : string.Empty;

            int countWidth = 76;
            Rectangle nameRect = new Rectangle(e.Bounds.X + 9, e.Bounds.Y, Math.Max(0, e.Bounds.Width - countWidth - 14), e.Bounds.Height);
            Rectangle countRect = new Rectangle(e.Bounds.Right - countWidth - 6, e.Bounds.Y, countWidth, e.Bounds.Height);

            TextRenderer.DrawText(
                e.Graphics,
                procName,
                e.Font,
                nameRect,
                selected ? Theme.TextPrimary : Theme.ListTextNormal,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            if (!string.IsNullOrEmpty(countText))
            {
                TextRenderer.DrawText(
                    e.Graphics,
                    countText,
                    e.Font,
                    countRect,
                    selected ? Theme.AccentCyan : Theme.TextMuted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }

        private void EnterCompactMode(string statusTip)
        {
            if (!_isCompactMode)
            {
                _preCompactBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                _preCompactTopMost = TopMost;
                _isCompactMode = true;

                if (WindowState != FormWindowState.Normal)
                {
                    WindowState = FormWindowState.Normal;
                }

                SuspendLayout();
                _bodyPanel.Visible = false;
                _guideLabel.Visible = false;
                _statusLabel.Visible = false;
                if (!ProcessInspector.IsAdministrator()) _elevateButton.Visible = false;
                else _adminBadge.Visible = false;
                _compactPanel.Visible = true;

                MinimumSize = Size.Empty;
                MaximumSize = Size.Empty;
                int compactClientW = _headerCard.Left * 2 + _compactPanel.Right + 10;
                int compactClientH = _headerCard.Bottom + _headerCard.Top;
                Size frameDelta = Size - ClientSize;
                Bounds = new Rectangle(
                    _preCompactBounds.X,
                    _preCompactBounds.Y,
                    compactClientW + frameDelta.Width,
                    compactClientH + frameDelta.Height);
                TopMost = true;
                ResumeLayout(true);
            }

            _compactStatusLabel.Text = statusTip;
            _compactWindowLabel.Text = "窗口：移动指针到目标窗口...";
            _compactProcessLabel.Text = "进程：-";
        }

        private void UpdateCompactPreview(TargetWindowInfo info)
        {
            if (!_isCompactMode || info == null) return;
            string title = string.IsNullOrWhiteSpace(info.WindowTitle) ? "(无标题)" : info.WindowTitle;
            _compactWindowLabel.Text = string.Format("窗口：{0} [{1}]", title, info.ClassName);

            string procLine = string.Format("进程：{0} (PID: {1})",
                string.IsNullOrEmpty(info.ProcessName) ? "未知进程" : info.ProcessName,
                info.ProcessId);
            ProcessAncestryResult ancestry = ProcessInspector.InspectProcessAncestry(info.ProcessId);
            if (ancestry.MainProcess != null && ancestry.MainProcess.ProcessId != info.ProcessId)
            {
                procLine += string.Format("  ← 主: {0}", ancestry.MainProcess.ProcessName);
            }
            _compactProcessLabel.Text = procLine;
        }

        private void ExitCompactMode()
        {
            if (!_isCompactMode) return;
            _isCompactMode = false;

            SuspendLayout();
            _compactPanel.Visible = false;
            _guideLabel.Visible = true;
            _statusLabel.Visible = true;
            if (!ProcessInspector.IsAdministrator()) _elevateButton.Visible = true;
            else _adminBadge.Visible = true;

            Bounds = _preCompactBounds;
            MinimumSize = _normalMinimumSize;
            MaximumSize = _normalMaximumSize;
            _bodyPanel.Visible = true;
            TopMost = _preCompactTopMost;
            ResumeLayout(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ProcessInspector.ApplyTitleBarTheme(Handle, Theme.IsDark);
            if (_suggestList.IsHandleCreated) ProcessInspector.ApplyScrollBarTheme(_suggestList.Handle, Theme.IsDark);
            if (_ownsTrayRuntime) RegisterCurrentHotkey(showErrorInStatus: true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (!_isRecordingHotkey)
                {
                    if (_isHoverPicking)
                    {
                        StopHoverPick(cancelled: true);
                    }
                    else
                    {
                        StartHoverPick();
                    }
                }
                return;
            }
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!_isRecordingHotkey && !_isCompactMode && keyData == (Keys.Alt | Keys.F4))
            {
                ExitApplication();
                return true;
            }
            if (!_isRecordingHotkey && !_isCompactMode && keyData == (Keys.Control | Keys.F))
            {
                FocusAndSelectSearchBox();
                return true;
            }
            if (!_isRecordingHotkey && keyData == Keys.Escape)
            {
                if (_isHoverPicking)
                {
                    StopHoverPick(cancelled: true);
                    return true;
                }
                if (_instanceCombo.IsPopupOpen)
                {
                    _instanceCombo.ClosePopup();
                    return true;
                }
                if (!_isCompactMode)
                {
                    StartMinimizeToTrayAnimation();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void FocusAndSelectSearchBox()
        {
            RefreshProcessSnapshot();
            if (string.IsNullOrEmpty(_lockedProcessName))
            {
                UpdateSuggestList(_searchBox.Text);
            }
            _searchBox.Focus();
            _searchBox.SelectAll();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (_isHoverPicking && e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                StopHoverPick(cancelled: true);
                return;
            }
            base.OnKeyDown(e);
        }

        private bool RegisterCurrentHotkey(bool showErrorInStatus)
        {
            if (!IsHandleCreated) return false;
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID);
            bool ok = NativeMethods.RegisterHotKey(
                Handle,
                HOTKEY_ID,
                _config.Modifiers | HotkeyHelper.MOD_NOREPEAT,
                (uint)_config.Key);

            if (!ok && showErrorInStatus)
            {
                SetStatus(string.Format("热键 [{0}] 已被占用，请更换", HotkeyHelper.Format(_config.Modifiers, _config.Key)), StatusTone.Error);
            }
            return ok;
        }

        private void RefreshProcessSnapshot()
        {
            List<ProcessEntry> all = ProcessInspector.ListRunningProcesses();
            _processSnapshot = new List<ProcessEntry>();
            foreach (ProcessEntry p in all)
            {
                if (p.ProcessId != _selfPid)
                {
                    _processSnapshot.Add(p);
                }
            }
        }

        private void UpdateSuggestList(string query)
        {
            List<ProcessGroupSummary> matches = ProcessInspector.FilterProcessGroups(_processSnapshot, query);
            _suggestList.BeginUpdate();
            _suggestList.Items.Clear();
            foreach (ProcessGroupSummary g in matches)
            {
                _suggestList.Items.Add(new SuggestItem { Summary = g });
            }
            if (_suggestList.Items.Count > 0)
            {
                _suggestList.SelectedIndex = 0;
            }
            _suggestList.EndUpdate();
        }

        private void OnSearchBoxEnter(object sender, EventArgs e)
        {
            RefreshProcessSnapshot();
            if (string.IsNullOrEmpty(_lockedProcessName))
            {
                UpdateSuggestList(_searchBox.Text);
            }
        }

        private void OnRefreshClick(object sender, EventArgs e)
        {
            RefreshProcessSnapshot();
            if (!string.IsNullOrEmpty(_lockedProcessName))
            {
                uint? keepPid = _currentTarget != null ? (uint?)_currentTarget.ProcessId : null;
                LockProcessName(_lockedProcessName, keepPid, syncSearchText: false, updateStatusOnFinish: true);
            }
            else
            {
                UpdateSuggestList(_searchBox.Text);
            }
        }

        private void OnClearSearchClick(object sender, EventArgs e)
        {
            RefreshProcessSnapshot();
            if (!string.IsNullOrEmpty(_searchBox.Text))
            {
                _searchBox.Clear();
            }
            else
            {
                if (!string.IsNullOrEmpty(_lockedProcessName)) ClearLockedState();
                UpdateSuggestList(string.Empty);
            }
            _searchBox.Focus();
        }

        private void OnSearchBoxTextChanged(object sender, EventArgs e)
        {
            if (_suppressSearchTextEvent) return;

            if (!string.IsNullOrEmpty(_lockedProcessName))
            {
                ClearLockedState();
            }

            UpdateSuggestList(_searchBox.Text);
        }

        private void OnSearchBoxPreviewKeyDown(object sender, PreviewKeyDownEventArgs e)
        {
            if (e.KeyCode == Keys.Tab && string.IsNullOrEmpty(_lockedProcessName) && _suggestList.SelectedItem != null)
            {
                e.IsInputKey = true;
            }
        }

        private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Down)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (_suggestList.Items.Count > 0 && _suggestList.SelectedIndex < _suggestList.Items.Count - 1)
                {
                    _suggestList.SelectedIndex++;
                }
                return;
            }
            if (e.KeyCode == Keys.Up)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (_suggestList.SelectedIndex > 0)
                {
                    _suggestList.SelectedIndex--;
                }
                return;
            }
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Tab)
            {
                SuggestItem item = _suggestList.SelectedItem as SuggestItem;
                if (item != null)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    LockProcessName(item.Summary.ProcessName, null, syncSearchText: true, updateStatusOnFinish: true);
                }
            }
        }

        private void OnSuggestListClick(object sender, EventArgs e)
        {
            SuggestItem item = _suggestList.SelectedItem as SuggestItem;
            if (item != null)
            {
                LockProcessName(item.Summary.ProcessName, null, syncSearchText: true, updateStatusOnFinish: true);
            }
        }

        private void OnSuggestListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                SuggestItem item = _suggestList.SelectedItem as SuggestItem;
                if (item != null)
                {
                    e.Handled = true;
                    LockProcessName(item.Summary.ProcessName, null, syncSearchText: true, updateStatusOnFinish: true);
                }
            }
        }

        private void ClearLockedState()
        {
            _lockedProcessName = null;
            _currentTarget = null;
            _currentAncestry = null;

            _suppressInstanceChangeEvent = true;
            _instanceCombo.ClearItems();
            _suppressInstanceChangeEvent = false;

            _windowBox.Text = string.Empty;
            _processBox.Text = string.Empty;
            _mainProcBox.Text = string.Empty;
            _infoToolTip.SetToolTip(_mainProcBox, string.Empty);
            _dirBox.Text = string.Empty;
            _exeBox.Text = string.Empty;

            UpdateLockIndicator();
            UpdateActionButtons();
        }

        private void LockProcessName(string exactProcessName, uint? preferredPid, bool syncSearchText, bool updateStatusOnFinish)
        {
            if (string.IsNullOrWhiteSpace(exactProcessName))
            {
                ClearLockedState();
                return;
            }

            RefreshProcessSnapshot();

            List<ProcessEntry> matchedEntries = new List<ProcessEntry>();
            foreach (ProcessEntry p in _processSnapshot)
            {
                if (string.Equals(p.ProcessName, exactProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedEntries.Add(p);
                }
            }

            if (syncSearchText)
            {
                _suppressSearchTextEvent = true;
                _searchBox.Text = exactProcessName;
                _searchBox.SelectionStart = exactProcessName.Length;
                _suppressSearchTextEvent = false;
            }

            UpdateSuggestList(_searchBox.Text);

            if (matchedEntries.Count == 0)
            {
                ClearLockedState();
                if (updateStatusOnFinish)
                {
                    SetStatus(string.Format("进程 [{0}] 当前已无运行实例", exactProcessName), StatusTone.Secondary);
                }
                return;
            }

            _lockedProcessName = exactProcessName;
            _suppressInstanceChangeEvent = true;
            List<object> comboItems = new List<object>();

            int selectIdx = -1;
            for (int i = 0; i < matchedEntries.Count; i++)
            {
                uint pid = matchedEntries[i].ProcessId;
                TargetWindowInfo quickInfo = ProcessInspector.InspectProcessById(pid);
                string titlePart = quickInfo != null && !string.IsNullOrWhiteSpace(quickInfo.WindowTitle)
                    ? quickInfo.WindowTitle
                    : (quickInfo != null && !string.IsNullOrEmpty(quickInfo.RunningDirectory) ? quickInfo.RunningDirectory : "无窗口");

                comboItems.Add(new InstanceItem
                {
                    Pid = pid,
                    Display = string.Format("PID: {0}  |  {1}", pid, titlePart)
                });

                if (preferredPid.HasValue && pid == preferredPid.Value)
                {
                    selectIdx = i;
                }
            }

            if (selectIdx < 0 && comboItems.Count > 0)
            {
                selectIdx = 0;
            }
            _instanceCombo.SetItems(comboItems, selectIdx);
            _suppressInstanceChangeEvent = false;

            if (selectIdx >= 0)
            {
                InstanceItem selected = _instanceCombo.SelectedItem as InstanceItem;
                if (selected != null && (!preferredPid.HasValue || selected.Pid != preferredPid.Value || _currentTarget == null || _currentTarget.ProcessId != selected.Pid))
                {
                    TargetWindowInfo info = ProcessInspector.InspectProcessById(selected.Pid);
                    if (info != null)
                    {
                        ApplyTargetInfo(info, updateStatus: updateStatusOnFinish, lockFromWindow: false);
                    }
                }
            }

            UpdateLockIndicator();
            UpdateActionButtons();
        }

        private void OnInstanceComboChanged(object sender, EventArgs e)
        {
            if (_suppressInstanceChangeEvent) return;
            InstanceItem item = _instanceCombo.SelectedItem as InstanceItem;
            if (item == null) return;

            TargetWindowInfo info = ProcessInspector.InspectProcessById(item.Pid);
            if (info != null)
            {
                ApplyTargetInfo(info, updateStatus: true, lockFromWindow: false);
            }
        }

        private void UpdateLockIndicator()
        {
            if (string.IsNullOrEmpty(_lockedProcessName) || _instanceCombo.Items.Count == 0)
            {
                _lockBadge.SetBadge("○ 未锁定进程名", Theme.WarnBg, Theme.WarnAmber, Theme.WarnBorder);
            }
            else
            {
                _lockBadge.SetBadge(
                    string.Format("● {0} ({1})", _lockedProcessName, _instanceCombo.Items.Count),
                    Theme.SuccessBg,
                    Theme.SuccessGreen,
                    Theme.SuccessBorder);
            }
        }

        private void StartHoverPick()
        {
            if (_animKind != AnimKind.None) CancelTrayAnimation();
            if (_crosshair.IsDragging && !_isHoverPicking)
            {
                FinishDragging();
            }

            NativeMethods.GetAsyncKeyState((int)Keys.Escape);

            if (!_mouseHook.Install())
            {
                SetStatus("无法安装全局鼠标监听，无法启动悬浮拾取", StatusTone.Error);
                return;
            }

            _isHoverPicking = true;
            _hoverCandidate = null;
            _lastPreviewHwnd = IntPtr.Zero;
            _crosshair.IsDragging = true;
            _crosshair.Invalidate();

            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            if (!Visible)
            {
                Opacity = 1.0;
                Show();
            }

            EnterCompactMode("悬浮拾取中：左键锁定目标，右键或 Esc 停止查找");
            _hoverTimer.Start();
            UpdateHoverPreview();
        }

        private void StopHoverPick(bool cancelled)
        {
            if (!_isHoverPicking) return;

            _isHoverPicking = false;
            _hoverTimer.Stop();
            _mouseHook.Uninstall();
            _overlay.Hide();
            _lastPreviewHwnd = IntPtr.Zero;
            _crosshair.IsDragging = false;
            _crosshair.Invalidate();

            TargetWindowInfo picked = _hoverCandidate;
            _hoverCandidate = null;
            ExitCompactMode();

            if (cancelled)
            {
                SetStatus("已停止窗口查找", StatusTone.Secondary);
            }
            else if (picked != null)
            {
                ApplyTargetInfo(picked, updateStatus: true, lockFromWindow: true);
            }
        }

        private void OnHoverTimerTick(object sender, EventArgs e)
        {
            if (!_isHoverPicking) return;

            if ((NativeMethods.GetAsyncKeyState((int)Keys.Escape) & 0x8001) != 0)
            {
                StopHoverPick(cancelled: true);
                return;
            }

            UpdateHoverPreview();
        }

        private void UpdateHoverPreview()
        {
            IntPtr hitSelfRoot;
            TargetWindowInfo info = ProcessInspector.InspectAtCursor(_selfPid, out hitSelfRoot);
            if (info == null)
            {
                if (hitSelfRoot != _overlay.Handle)
                {
                    _overlay.Hide();
                    _lastPreviewHwnd = IntPtr.Zero;
                }
                return;
            }

            if (info.Hwnd != _lastPreviewHwnd)
            {
                _lastPreviewHwnd = info.Hwnd;
                _hoverCandidate = info;
                _overlay.ShowBounds(info.Bounds);
                UpdateCompactPreview(info);
            }
        }

        private void OnHoverHookLeftClick()
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate
            {
                if (!_isHoverPicking) return;
                IntPtr hitSelfRoot;
                TargetWindowInfo info = ProcessInspector.InspectAtCursor(_selfPid, out hitSelfRoot);
                if (info != null)
                {
                    _hoverCandidate = info;
                }
                StopHoverPick(cancelled: _hoverCandidate == null);
            }));
        }

        private void OnHoverHookRightClick()
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate
            {
                StopHoverPick(cancelled: true);
            }));
        }

        private void OnHotkeyBoxEnter(object sender, EventArgs e)
        {
            if (_isHoverPicking) StopHoverPick(cancelled: true);
            _isRecordingHotkey = true;
            if (IsHandleCreated) NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID);
            _hotkeyBox.Text = "按下组合键 (Esc取消)";
            _hotkeyFrame.SetRecordingState(true);
        }

        private void OnHotkeyBoxLeave(object sender, EventArgs e)
        {
            if (!_isRecordingHotkey) return;
            _isRecordingHotkey = false;
            _hotkeyFrame.SetRecordingState(false);
            _hotkeyBox.Text = HotkeyHelper.Format(_config.Modifiers, _config.Key);
            RegisterCurrentHotkey(showErrorInStatus: true);
        }

        private void OnHotkeyBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (!_isRecordingHotkey) return;
            e.SuppressKeyPress = true;
            e.Handled = true;

            if (e.KeyCode == Keys.Escape)
            {
                _openDirButton.Focus();
                return;
            }

            uint mod = HotkeyHelper.ModifiersFromKeyData(e.Modifiers);
            if (HotkeyHelper.IsModifierKey(e.KeyCode))
            {
                string preview = HotkeyHelper.Format(mod, Keys.None);
                _hotkeyBox.Text = string.IsNullOrEmpty(preview) ? "按下组合键..." : preview + " + ...";
                return;
            }

            if (mod == 0 && !HotkeyHelper.IsFunctionKey(e.KeyCode))
            {
                SetStatus("热键需配合 Ctrl / Alt / Shift 组合，或使用 F1~F12", StatusTone.Error);
                return;
            }

            uint prevMod = _config.Modifiers;
            Keys prevKey = _config.Key;
            _config.Modifiers = mod;
            _config.Key = e.KeyCode;

            if (!RegisterCurrentHotkey(showErrorInStatus: false))
            {
                _config.Modifiers = prevMod;
                _config.Key = prevKey;
                SetStatus(string.Format("热键 [{0}] 已被占用，请换一个", HotkeyHelper.Format(mod, e.KeyCode)), StatusTone.Error);
                return;
            }

            _isRecordingHotkey = false;
            _hotkeyFrame.SetRecordingState(false);
            string formatted = HotkeyHelper.Format(_config.Modifiers, _config.Key);
            _hotkeyBox.Text = formatted;
            SaveCurrentConfig();
            SyncTrayState();

            SetStatus("已更新拾取热键：" + formatted, StatusTone.Success);
            ActiveControl = null;
        }

        private void OnTopMostChanged(object sender, EventArgs e)
        {
            if (_isCompactMode) return;
            TopMost = _topMostSwitch.Checked;
            _config.TopMost = _topMostSwitch.Checked;
            SyncTrayState();
            if (_uiReady) SaveCurrentConfig();
        }

        private void OnKillTreeChanged(object sender, EventArgs e)
        {
            _config.KillTree = _killTreeCheck.Checked;
            if (_uiReady) SaveCurrentConfig();
        }

        private void OnMidCloseFolderChanged(object sender, EventArgs e)
        {
            _config.MiddleClickCloseTaskbarFolder = _midCloseFolderCheck.Checked;
            _taskbarCloser.Enabled = _midCloseFolderCheck.Checked;
            SyncTrayState();
            if (_uiReady) SaveCurrentConfig();
        }

        private void OnTaskbarFolderClosed(string title)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus("已通过任务栏中键关闭文件夹：" + title, StatusTone.Success);
            }));
        }

        private void OnTaskbarFolderSkipped(string reason)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(delegate
            {
                SetStatus(reason, StatusTone.Warn);
            }));
        }

        private void SaveCurrentConfig()
        {
            if (_isCompactMode || _animKind != AnimKind.None) return;
            Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                _config.WindowX = bounds.X;
                _config.WindowY = bounds.Y;
                _config.WindowWidth = bounds.Width;
                _config.WindowHeight = bounds.Height;
            }
            _config.Maximized = false;
            _config.DarkTheme = Theme.IsDark;
            _config.TopMost = _topMostSwitch.Checked;
            _config.KillTree = _killTreeCheck.Checked;
            _config.MiddleClickCloseTaskbarFolder = _midCloseFolderCheck.Checked;
            HotkeyHelper.SaveConfig(_configPath, _config);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ProcessInspector.ApplyTitleBarTheme(Handle, Theme.IsDark);
            if (_suggestList.IsHandleCreated) ProcessInspector.ApplyScrollBarTheme(_suggestList.Handle, Theme.IsDark);
            if (!_uiReady && _ownsTrayRuntime) _taskbarCloser.Enabled = _config.MiddleClickCloseTaskbarFolder;
            _uiReady = true;
            SaveCurrentConfig();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_uiReady && _animKind == AnimKind.None && !_isCompactMode && WindowState == FormWindowState.Minimized)
            {
                SaveCurrentConfig();
                Hide();
                QueueTrayHandoff();
            }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (_uiReady && !_isCompactMode && _animKind == AnimKind.None) SaveCurrentConfig();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            bool altF4Exit = Visible && !_isCompactMode
                && (ModifierKeys & Keys.Alt) != 0
                && (NativeMethods.GetAsyncKeyState((int)Keys.F4) & 0x8000) != 0;

            if (!_allowExit && !altF4Exit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (_isHoverPicking) StopHoverPick(cancelled: true);
                else if (_isCompactMode) ExitCompactMode();
                StartMinimizeToTrayAnimation();
                return;
            }

            CancelTrayAnimation();
            if (_isHoverPicking) StopHoverPick(cancelled: true);
            else if (_isCompactMode) ExitCompactMode();
            if (_uiReady) SaveCurrentConfig();
            base.OnFormClosing(e);
        }

        private void OnCrosshairMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_isHoverPicking) StopHoverPick(cancelled: true);

            _hoverCandidate = null;
            _lastPreviewHwnd = IntPtr.Zero;
            EnterCompactMode("拖动准星中：移动至目标窗口松开即可锁定");
            _crosshair.IsDragging = true;
            _crosshair.Capture = true;
            Cursor.Current = Cursors.Cross;
            _crosshair.Invalidate();
        }

        private void OnCrosshairMouseMove(object sender, MouseEventArgs e)
        {
            if (!_crosshair.IsDragging || _isHoverPicking) return;
            Cursor.Current = Cursors.Cross;

            IntPtr hitSelfRoot;
            TargetWindowInfo info = ProcessInspector.InspectAtCursor(_selfPid, out hitSelfRoot);
            if (info == null)
            {
                if (hitSelfRoot != _overlay.Handle)
                {
                    _overlay.Hide();
                    _lastPreviewHwnd = IntPtr.Zero;
                }
                return;
            }

            if (info.Hwnd != _lastPreviewHwnd)
            {
                _lastPreviewHwnd = info.Hwnd;
                _hoverCandidate = info;
                _overlay.ShowBounds(info.Bounds);
                UpdateCompactPreview(info);
            }
        }

        private void OnCrosshairMouseUp(object sender, MouseEventArgs e)
        {
            if (!_crosshair.IsDragging || _isHoverPicking) return;
            IntPtr hitSelfRoot;
            TargetWindowInfo info = ProcessInspector.InspectAtCursor(_selfPid, out hitSelfRoot);
            TargetWindowInfo picked = info ?? _hoverCandidate;
            FinishDragging();
            if (picked != null)
            {
                ApplyTargetInfo(picked, updateStatus: true, lockFromWindow: true);
            }
        }

        private void OnCrosshairCaptureChanged(object sender, EventArgs e)
        {
            if (_crosshair.IsDragging && !_isHoverPicking && !_crosshair.Capture)
            {
                FinishDragging();
            }
        }

        private void FinishDragging()
        {
            _crosshair.IsDragging = false;
            _crosshair.Capture = false;
            _overlay.Hide();
            _lastPreviewHwnd = IntPtr.Zero;
            _hoverCandidate = null;
            Cursor.Current = Cursors.Default;
            _crosshair.Invalidate();
            ExitCompactMode();
        }

        private void ApplyTargetInfo(TargetWindowInfo info, bool updateStatus, bool lockFromWindow)
        {
            _currentTarget = info;
            string title = string.IsNullOrWhiteSpace(info.WindowTitle) ? "(无标题)" : info.WindowTitle;
            _windowBox.Text = info.Hwnd != IntPtr.Zero
                ? string.Format("{0}  [{1} | 0x{2:X}]", title, info.ClassName, info.Hwnd.ToInt64())
                : title;
            _processBox.Text = string.Format("{0}  (PID: {1})",
                string.IsNullOrEmpty(info.ProcessName) ? "未知进程" : info.ProcessName,
                info.ProcessId);

            UpdateAncestryDisplay(info.ProcessId);

            if (!string.IsNullOrEmpty(info.ExecutablePath))
            {
                _dirBox.Text = info.RunningDirectory;
                _exeBox.Text = info.ExecutablePath;
                if (updateStatus)
                {
                    SetStatus("已锁定目标，可打开目录或结束进程", StatusTone.Accent);
                }
            }
            else
            {
                _dirBox.Text = string.Empty;
                _exeBox.Text = string.Empty;
                if (updateStatus)
                {
                    SetStatus(string.IsNullOrEmpty(info.ErrorMessage) ? "未能获取程序路径" : info.ErrorMessage, StatusTone.Error);
                }
            }

            if (lockFromWindow && !string.IsNullOrEmpty(info.ProcessName))
            {
                LockProcessName(info.ProcessName, info.ProcessId, syncSearchText: true, updateStatusOnFinish: updateStatus);
            }
            else
            {
                UpdateActionButtons();
            }
        }

        private void UpdateAncestryDisplay(uint pid)
        {
            _currentAncestry = ProcessInspector.InspectProcessAncestry(pid);
            if (_currentAncestry == null || _currentAncestry.Target == null)
            {
                _mainProcBox.Text = string.Empty;
                _infoToolTip.SetToolTip(_mainProcBox, string.Empty);
                return;
            }

            ProcessChainNode mainProc = _currentAncestry.MainProcess;
            ProcessChainNode launcher = _currentAncestry.DirectLauncher;
            int chainCount = _currentAncestry.Chain.Count;

            if (mainProc != null && mainProc.ProcessId != pid)
            {
                string via = (launcher != null && launcher.ProcessId != mainProc.ProcessId)
                    ? string.Format(" · 经由 {0}", launcher.ProcessName)
                    : string.Empty;
                _mainProcBox.Text = string.Format("{0} (PID: {1}){2}  [共{3}级]", mainProc.ProcessName, mainProc.ProcessId, via, chainCount);
            }
            else if (launcher != null)
            {
                _mainProcBox.Text = string.Format("自身即主进程 (启动自 {0} PID:{1})", launcher.ProcessName, launcher.ProcessId);
            }
            else
            {
                _mainProcBox.Text = "自身即主进程 (父进程已退出或无权限)";
            }

            List<string> tipLines = new List<string> { "进程启动链（由上至下）：" };
            for (int i = 0; i < chainCount; i++)
            {
                ProcessChainNode node = _currentAncestry.Chain[i];
                string tag = node.ProcessId == pid
                    ? "当前"
                    : (mainProc != null && node.ProcessId == mainProc.ProcessId
                        ? "主进程"
                        : (node.IsSystemHost ? "系统/外壳" : "上级"));
                string pathPart = string.IsNullOrEmpty(node.ExecutablePath) ? string.Empty : (" - " + node.ExecutablePath);
                tipLines.Add(string.Format("{0}{1} [{2}] {3} (PID: {4}){5}",
                    new string(' ', i * 2),
                    i == 0 ? "●" : "└─",
                    tag,
                    node.ProcessName,
                    node.ProcessId,
                    pathPart));
            }
            _infoToolTip.SetToolTip(_mainProcBox, string.Join(Environment.NewLine, tipLines.ToArray()));
        }

        private void JumpToProcessNode(ProcessChainNode node)
        {
            if (node == null || node.ProcessId == 0) return;
            RefreshProcessSnapshot();
            if (!_processSnapshot.Exists(delegate(ProcessEntry p) { return p.ProcessId == node.ProcessId; }))
            {
                SetStatus(string.Format("进程 [{0}] (PID: {1}) 已退出", node.ProcessName, node.ProcessId), StatusTone.Warn);
                return;
            }

            LockProcessName(node.ProcessName, node.ProcessId, syncSearchText: true, updateStatusOnFinish: false);
            SetStatus(string.Format("已切换查看进程：{0} (PID: {1})", node.ProcessName, node.ProcessId), StatusTone.Accent);
        }

        private void OnInspectMainProcessClick(object sender, EventArgs e)
        {
            if (_currentAncestry == null || _currentAncestry.MainProcess == null) return;
            JumpToProcessNode(_currentAncestry.MainProcess);
        }

        private void OnChainButtonClick(object sender, EventArgs e)
        {
            if (_currentAncestry == null || _currentAncestry.Chain == null || _currentAncestry.Chain.Count == 0) return;

            _chainMenu.Items.Clear();
            uint curPid = _currentTarget != null ? _currentTarget.ProcessId : 0;
            uint mainPid = _currentAncestry.MainProcess != null ? _currentAncestry.MainProcess.ProcessId : 0;

            for (int i = 0; i < _currentAncestry.Chain.Count; i++)
            {
                ProcessChainNode node = _currentAncestry.Chain[i];
                string role = node.ProcessId == curPid
                    ? "当前"
                    : (node.ProcessId == mainPid
                        ? "主进程"
                        : (node.IsSystemHost ? "系统/外壳" : "上级"));

                string text = string.Format("{0}{1} [{2}] {3} (PID: {4})",
                    i == 0 ? "" : new string(' ', Math.Min(i, 4) * 2) + "↳ ",
                    i + 1,
                    role,
                    node.ProcessName,
                    node.ProcessId);

                ToolStripMenuItem item = new ToolStripMenuItem(text)
                {
                    Enabled = node.ProcessId != curPid && node.ProcessId != _selfPid
                };
                if (node.ProcessId == mainPid && mainPid != curPid)
                {
                    item.Font = new Font(_chainMenu.Font, FontStyle.Bold);
                }
                if (!string.IsNullOrEmpty(node.ExecutablePath))
                {
                    item.ToolTipText = node.ExecutablePath;
                }
                ProcessChainNode captured = node;
                item.Click += delegate { JumpToProcessNode(captured); };
                _chainMenu.Items.Add(item);
            }

            _chainMenu.Show(_chainButton, new Point(0, _chainButton.Height + 2));
        }

        private void UpdateActionButtons()
        {
            bool hasTarget = _currentTarget != null && _currentTarget.ProcessId != 0;
            bool hasLock = !string.IsNullOrEmpty(_lockedProcessName);
            bool hasDir = hasTarget && !string.IsNullOrEmpty(_currentTarget.RunningDirectory);
            bool hasDifferentMain = hasTarget
                && _currentAncestry != null
                && _currentAncestry.MainProcess != null
                && _currentAncestry.MainProcess.ProcessId != _currentTarget.ProcessId
                && _currentAncestry.MainProcess.ProcessId != _selfPid;
            bool hasChain = hasTarget
                && _currentAncestry != null
                && _currentAncestry.Chain != null
                && _currentAncestry.Chain.Count >= 2;

            _inspectMainButton.Enabled = hasDifferentMain;
            _chainButton.Enabled = hasChain;
            _openDirButton.Enabled = hasDir;
            _copyDirButton.Enabled = hasDir;
            _killButton.Enabled = hasTarget && hasLock;
            _killChildrenButton.Enabled = hasTarget && hasLock;
            _killAllMatchedButton.Enabled = hasLock && _instanceCombo.Items.Count > 0;
        }

        private void OnOpenDirClick(object sender, EventArgs e)
        {
            if (_currentTarget == null) return;
            try
            {
                if (!string.IsNullOrEmpty(_currentTarget.ExecutablePath) && File.Exists(_currentTarget.ExecutablePath))
                {
                    Process.Start("explorer.exe", string.Format("/select,\"{0}\"", _currentTarget.ExecutablePath));
                }
                else if (!string.IsNullOrEmpty(_currentTarget.RunningDirectory) && Directory.Exists(_currentTarget.RunningDirectory))
                {
                    Process.Start("explorer.exe", string.Format("\"{0}\"", _currentTarget.RunningDirectory));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开目录：\n" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnCopyDirClick(object sender, EventArgs e)
        {
            if (_currentTarget == null || string.IsNullOrEmpty(_currentTarget.RunningDirectory)) return;
            Clipboard.SetText(_currentTarget.RunningDirectory);
            SetStatus("已复制运行目录到剪贴板", StatusTone.Success);
        }

        private void OnKillClick(object sender, EventArgs e)
        {
            if (_currentTarget == null || _currentTarget.ProcessId == 0 || string.IsNullOrEmpty(_lockedProcessName)) return;

            string targetName = _lockedProcessName;
            string name = string.IsNullOrEmpty(_currentTarget.ProcessName) ? targetName : _currentTarget.ProcessName;
            string tip = _killTreeCheck.Checked
                ? string.Format("确定要强制结束进程 [{0}] (PID: {1}) 及其所有子进程吗？\n未保存的数据将会丢失。", name, _currentTarget.ProcessId)
                : string.Format("确定要强制结束进程 [{0}] (PID: {1}) 吗？\n未保存的数据将会丢失。", name, _currentTarget.ProcessId);

            if (MessageBox.Show(this, tip, "确认结束指定进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                uint killedPid = _currentTarget.ProcessId;
                ProcessInspector.KillProcess(killedPid, _killTreeCheck.Checked);
                LockProcessName(targetName, null, syncSearchText: false, updateStatusOnFinish: false);
                SetStatus(string.Format("已结束进程：{0} (PID: {1})", name, killedPid), StatusTone.Success);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "结束进程失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnKillChildrenClick(object sender, EventArgs e)
        {
            if (_currentTarget == null || _currentTarget.ProcessId == 0 || string.IsNullOrEmpty(_lockedProcessName)) return;

            uint targetPid = _currentTarget.ProcessId;
            string targetName = _lockedProcessName;
            List<uint> children = ProcessInspector.GetDescendantPids(targetPid);
            if (children.Count == 0)
            {
                MessageBox.Show(this,
                    string.Format("进程 [{0}] (PID: {1}) 当前没有运行中的子进程。", targetName, targetPid),
                    "无子进程",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            string tip = string.Format(
                "已锁定进程 [{0}] (PID: {1})。\n确定只强制结束它名下的 {2} 个子进程吗？（父进程自身将保留）",
                targetName,
                targetPid,
                children.Count);

            if (MessageBox.Show(this, tip, "确认结束所有子进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            int foundCount;
            string err;
            int killed = ProcessInspector.KillChildProcesses(targetPid, out foundCount, out err);
            if (killed == 0 && !string.IsNullOrEmpty(err))
            {
                MessageBox.Show(this, err, "结束子进程失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            LockProcessName(targetName, targetPid, syncSearchText: false, updateStatusOnFinish: false);
            SetStatus(
                string.IsNullOrEmpty(err)
                    ? string.Format("已结束 PID {0} 下的全部 {1} 个子进程", targetPid, killed)
                    : string.Format("已结束 {0}/{1} 个子进程（部分失败：{2}）", killed, foundCount, err),
                string.IsNullOrEmpty(err) ? StatusTone.Success : StatusTone.Warn);
        }

        private void OnKillAllMatchedClick(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(_lockedProcessName)) return;

            string targetName = _lockedProcessName;
            RefreshProcessSnapshot();
            List<uint> matchedPids = new List<uint>();
            foreach (ProcessEntry p in _processSnapshot)
            {
                if (string.Equals(p.ProcessName, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedPids.Add(p.ProcessId);
                }
            }

            if (matchedPids.Count == 0)
            {
                MessageBox.Show(this,
                    string.Format("当前没有运行中的 [{0}] 进程。", targetName),
                    "无匹配进程",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                LockProcessName(targetName, null, syncSearchText: false, updateStatusOnFinish: true);
                return;
            }

            string pidPreview = string.Join(", ", matchedPids.ConvertAll(delegate(uint id) { return id.ToString(); }).ToArray());
            string tip = string.Format(
                "已精确锁定进程名：[{0}]\n即将强制结束全部 {1} 个同名进程 (PID: {2})。\n\n确定继续吗？",
                targetName,
                matchedPids.Count,
                pidPreview);

            if (MessageBox.Show(this, tip, "确认结束全部同名进程", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            int matchedCount;
            string err;
            int killed = ProcessInspector.KillProcessesByExactName(targetName, _killTreeCheck.Checked, out matchedCount, out err);
            if (killed == 0 && !string.IsNullOrEmpty(err))
            {
                MessageBox.Show(this, err, "结束全部同名进程失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            LockProcessName(targetName, null, syncSearchText: false, updateStatusOnFinish: false);
            SetStatus(
                string.IsNullOrEmpty(err)
                    ? string.Format("已结束全部 {0} 个 [{1}] 进程", killed, targetName)
                    : string.Format("已结束 {0}/{1} 个 [{2}]（部分失败：{3}）", killed, matchedCount, targetName, err),
                string.IsNullOrEmpty(err) ? StatusTone.Success : StatusTone.Warn);
        }

        private void OnElevateClick(object sender, EventArgs e)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                ExitApplication();
            }
            catch
            {
                // Keep current window when user cancels UAC prompt.
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            CancelTrayAnimation();
            StopHoverPick(cancelled: true);
            if (IsHandleCreated) NativeMethods.UnregisterHotKey(Handle, HOTKEY_ID);
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayMenu.Dispose();
            _chainMenu.Dispose();
            _infoToolTip.Dispose();
            _animTimer.Dispose();
            _taskbarCloser.Dispose();
            _mouseHook.Dispose();
            _hoverTimer.Dispose();
            _overlay.Dispose();
            base.OnFormClosed(e);
        }
    }
}
