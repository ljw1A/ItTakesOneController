using ItTakesOneController.Config;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 主控面板（Fluent 暗色高 DPI 现代版式 · 零冗余 · 零截断 · 三标签页清晰分栏）。
/// </summary>
public sealed class MainForm : Form
{
    private static readonly Color FollowCyan = Color.FromArgb(6, 182, 212);

    private readonly AppSettings _settings;
    private readonly ViGEmGamepadManager _gamepadManager = new();
    private readonly GameMemoryReader _worldTracker;
    private readonly DualPlayerRouter _router;
    private readonly GlobalInputInterceptor _interceptor;
    private readonly HudOverlayForm _hudForm = new();
    private readonly System.Windows.Forms.Timer _uiTimer = new();
    private readonly ToolTip _toolTip = new();

    // 顶部主控与导航
    private Panel _modeDot = null!;
    private Label _lblModeTitle = null!;
    private Label _lblModeSub = null!;
    private ModernButton _btnToggleCapture = null!;
    private SegmentedTabBar _tabBar = null!;
    private StatusPill _pillFocus = null!;
    private StatusPill _pillDriver = null!;
    private Panel[] _pages = null!;

    // 页 1：双柄监控
    private ModernButton _btnSwitchPlayer = null!;
    private ModernButton _btnFollowMode = null!;
    private ModernButton _btnSyncMode = null!;
    private ModernButton _btnClearLocks = null!;
    private StickPreviewControl _p1Preview = null!;
    private StickPreviewControl _p2Preview = null!;
    private Label _lblMonitorTip = null!;

    // 页 2：手感设置
    private ModernSliderRow _sldSens = null!;
    private ModernSliderRow _sldAimMult = null!;
    private ModernSliderRow _sldDeadzone = null!;
    private ModernSliderRow _sldSmooth = null!;
    private ModernSliderRow _sldFollowDist = null!;
    private ModernToggleRow _tglInvertY = null!;
    private ModernToggleRow _tglFollowAutoJump = null!;

    private ModernToggleRow _tglOnlyTargetGame = null!;
    private ModernTextBox _txtTargetProcess = null!;
    private ModernToggleRow _tglLockCursor = null!;
    private ModernToggleRow _tglAutoReleaseOnEsc = null!;
    private ModernToggleRow _tglHud = null!;
    private ModernToggleRow _tglHudKeyHints = null!;
    private ModernToggleRow _tglSound = null!;
    private ModernToggleRow _tglSecondary = null!;
    private ModernToggleRow _tglSideButtons = null!;
    private ModernToggleRow _tglFollowCamera = null!;
    private ModernToggleRow _tglSummonTeammate = null!;

    // 底部状态栏
    private Label _lblLastNotice = null!;
    private Color _currentModeDotColor = UiTheme.SuccessGreen;
    private bool _loadingSettings;

    public MainForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        _settings = AppSettings.Load();
        _worldTracker = new GameMemoryReader(_gamepadManager.GetXInputUserIndex);
        _router = new DualPlayerRouter(_gamepadManager, _settings, _worldTracker);
        _interceptor = new GlobalInputInterceptor(_router);

        InitializeLayout();
        ApplySettingsToControls();
        BindEvents();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.TryEnableDarkTitleBar(Handle, UiTheme.CanvasBg);
        StartServices();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_INPUT)
            _interceptor.ProcessRawInputMessage(m.LParam);

        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _settings.Save();
        try { _hudForm.Close(); } catch { }
        try { _interceptor.Dispose(); } catch { }
        try { _router.Dispose(); } catch { }
        try { _worldTracker.Dispose(); } catch { }
        try { _gamepadManager.Dispose(); } catch { }
        base.OnFormClosing(e);
    }

    private int S(float px) => UiTheme.Scale(this, px);

    private void StartServices()
    {
        try
        {
            _gamepadManager.Connect();
            _pillDriver.Text = "双柄在线";
            _pillDriver.DotColor = UiTheme.SuccessGreen;
            _pillDriver.ForeColor = UiTheme.SuccessGreen;
            _pillDriver.PillBg = UiTheme.WithAlpha(UiTheme.SuccessGreen, 24);
            _pillDriver.PillBorder = UiTheme.WithAlpha(UiTheme.SuccessGreen, 85);
            _toolTip.SetToolTip(_pillDriver, _gamepadManager.StatusText);
        }
        catch (Exception ex)
        {
            _pillDriver.Text = "驱动未连";
            _pillDriver.DotColor = UiTheme.DangerRed;
            _pillDriver.ForeColor = UiTheme.DangerRed;
            _pillDriver.PillBg = UiTheme.WithAlpha(UiTheme.DangerRed, 28);
            _pillDriver.PillBorder = UiTheme.WithAlpha(UiTheme.DangerRed, 95);
            _toolTip.SetToolTip(_pillDriver, ex.Message);

            MessageBox.Show(
                $"无法连接 ViGEmBus 驱动，虚拟手柄未就绪：\n{ex.Message}\n\n请确认已安装 ViGEmBus 驱动后重新打开本程序。",
                "驱动连接失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        try
        {
            _interceptor.Install(Handle);
            _router.StartLoop();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"安装全局键鼠钩子失败：\n{ex.Message}",
                "初始化失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        _hudForm.PositionAtTopCenter(_settings.HudX, _settings.HudY);
        if (_settings.ShowHudOverlay)
            _hudForm.Show();

        _uiTimer.Interval = 33;
        _uiTimer.Tick += (_, _) => RefreshUi();
        _uiTimer.Start();
        RefreshUi();
    }

    private void BindEvents()
    {
        _router.StatusNotification += msg =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] {msg}");
        };

        _interceptor.ToggleHudRequested += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => _tglHud.Checked = !_tglHud.Checked);
        };

        _interceptor.EmergencyExitRequested += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(Close);
        };
    }

    private void InitializeLayout()
    {
        Text = "双人成行 · 单人双柄切控器";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(S(920), S(660));
        MinimumSize = new Size(S(840), S(610));
        BackColor = UiTheme.CanvasBg;
        ForeColor = UiTheme.TextPrimary;
        Font = new Font(UiTheme.FontFamilyName, 9f);
        DoubleBuffered = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = UiTheme.ScalePadding(this, 20, 14, 20, 10),
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiTheme.CanvasBg
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(86)));  // 1. 顶部主状态卡 + 唯一主操作按钮
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));  // 2. 三分段导航栏 + 双状态胶囊
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));     // 3. 主内容页
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(26)));  // 4. 底部极简无框状态条
        Controls.Add(root);

        root.Controls.Add(BuildHeaderCard(), 0, 0);
        root.Controls.Add(BuildNavStrip(), 0, 1);

        var pageHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            Margin = new Padding(0, S(6), 0, S(6))
        };
        root.Controls.Add(pageHost, 0, 2);

        _pages =
        [
            BuildMonitorPage(),
            BuildSettingsPage(),
            BuildGuidePage()
        ];
        foreach (var p in _pages)
        {
            p.Dock = DockStyle.Fill;
            p.Visible = false;
            pageHost.Controls.Add(p);
        }
        ShowTabPage(0);

        root.Controls.Add(BuildFooterBar(), 0, 3);
    }

    private Control BuildHeaderCard()
    {
        var card = new RoundedCard
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.CardBg,
            BorderColor = UiTheme.BorderSubtle,
            CornerRadius = 13f,
            Margin = new Padding(0, 0, 0, S(8)),
            Padding = UiTheme.ScalePadding(this, 18, 11, 16, 11)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiTheme.CardBg
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(22)));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(194)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        _modeDot = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.CardBg };
        _modeDot.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float d = S(11);
            float x = (_modeDot.Width - d) / 2f;
            float y = S(10);
            using var halo = new SolidBrush(UiTheme.WithAlpha(_currentModeDotColor, 55));
            e.Graphics.FillEllipse(halo, x - S(4), y - S(4), d + S(8), d + S(8));
            using var dot = new SolidBrush(_currentModeDotColor);
            e.Graphics.FillEllipse(dot, x, y, d, d);
        };
        grid.Controls.Add(_modeDot, 0, 0);

        var textStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.CardBg,
            Padding = new Padding(S(6), 0, S(12), 0)
        };
        textStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        textStack.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        textStack.RowStyles.Add(new RowStyle(SizeType.Percent, 42));

        _lblModeTitle = new Label
        {
            Dock = DockStyle.Fill,
            Text = "菜单自由鼠标",
            Font = new Font(UiTheme.FontFamilyName, 13.5f, FontStyle.Bold),
            ForeColor = UiTheme.SuccessGreen,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        _lblModeSub = new Label
        {
            Dock = DockStyle.Fill,
            Text = "选好章节进入「选择角色」界面后，按 F12 开启双柄接管",
            Font = new Font(UiTheme.FontFamilyName, 8.6f),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        textStack.Controls.Add(_lblModeTitle, 0, 0);
        textStack.Controls.Add(_lblModeSub, 0, 1);
        grid.Controls.Add(textStack, 1, 0);

        var btnHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            Padding = UiTheme.ScalePadding(this, 6, 4, 0, 4)
        };
        _btnToggleCapture = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "开启接管",
            HotkeyHint = "F12",
            IsPrimary = true,
            AccentColor = UiTheme.SuccessBtn,
            HoverAccentColor = UiTheme.SuccessBtnHover,
            CornerRadius = 10f,
            Font = new Font(UiTheme.FontFamilyName, 9.8f, FontStyle.Bold)
        };
        _btnToggleCapture.Click += (_, _) => _router.ToggleCapturing();
        btnHost.Controls.Add(_btnToggleCapture);
        grid.Controls.Add(btnHost, 2, 0);

        return card;
    }

    private Control BuildNavStrip()
    {
        var strip = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.CanvasBg,
            Margin = new Padding(0, S(2), 0, S(4))
        };
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(360)));
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        strip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _tabBar = new SegmentedTabBar
        {
            Dock = DockStyle.Fill,
            Tabs = ["双柄监控", "手感设置", "键位攻略"]
        };
        _tabBar.SelectedIndexChanged += (_, _) => ShowTabPage(_tabBar.SelectedIndex);
        strip.Controls.Add(_tabBar, 0, 0);

        var rightPills = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = UiTheme.CanvasBg,
            Padding = new Padding(0, S(5), 0, S(5))
        };

        _pillDriver = new StatusPill
        {
            Size = new Size(S(112), S(28)),
            Text = "连接中...",
            DotColor = UiTheme.AmberWarn,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(S(8), 0, 0, 0)
        };
        _pillFocus = new StatusPill
        {
            Size = new Size(S(118), S(28)),
            Text = "菜单自由态",
            DotColor = UiTheme.SuccessGreen,
            ForeColor = UiTheme.TextSecondary,
            Margin = new Padding(0)
        };

        rightPills.Controls.Add(_pillDriver);
        rightPills.Controls.Add(_pillFocus);
        strip.Controls.Add(rightPills, 1, 0);

        return strip;
    }

    private void ShowTabPage(int index)
    {
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visible = i == index;
    }

    // ==================== 页 1：双柄监控 ====================
    private Panel BuildMonitorPage()
    {
        var page = new Panel { BackColor = UiTheme.CanvasBg };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 1,
            RowCount = 3
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(52))); // 4 个核心模式按钮
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 双虚拟手柄大卡片
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(52))); // 简洁提示 + 跳转键位
        page.Controls.Add(grid);

        var actionGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, S(8))
        };
        for (int i = 0; i < 4; i++)
            actionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        actionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _btnSwitchPlayer = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "切到 P2",
            HotkeyHint = "Tab",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.MayOrange,
            Margin = new Padding(0, 0, S(6), 0)
        };
        _btnSwitchPlayer.Click += (_, _) => _router.SwitchPlayer();
        _toolTip.SetToolTip(_btnSwitchPlayer, "瞬切角色（P1 科迪 ↔ P2 小梅）；开启跟随时同步互换领跑者");

        _btnFollowMode = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "贴身跟随",
            HotkeyHint = "F2",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = FollowCyan,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        _btnFollowMode.Click += (_, _) => _router.ToggleFollowMode();
        _toolTip.SetToolTip(_btnFollowMode, "只读 3D 坐标闭环 + 领跑动作示教复现：平地贴身直追，遇跳墙/二段跳/抓钩/蹲滑自动学习并复刻你的通关操作");

        _btnSyncMode = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "双人同步",
            HotkeyHint = "~",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.SyncPurple,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        _btnSyncMode.Click += (_, _) => _router.ToggleSyncMode();
        _toolTip.SetToolTip(_btnSyncMode, "一套键鼠 0ms 同时操控 P1 与 P2（同步态长按 Q 可跳过剧情）");

        _btnClearLocks = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "清空锁键",
            HotkeyHint = "R",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.AmberWarn,
            Margin = new Padding(S(6), 0, 0, 0)
        };
        _btnClearLocks.Click += (_, _) => _router.ClearAllLocks();
        _toolTip.SetToolTip(_btnClearLocks, "一键释放 P1 和 P2 全部已锁定的按键与移动方向");

        actionGrid.Controls.Add(_btnSwitchPlayer, 0, 0);
        actionGrid.Controls.Add(_btnFollowMode, 1, 0);
        actionGrid.Controls.Add(_btnSyncMode, 2, 0);
        actionGrid.Controls.Add(_btnClearLocks, 3, 0);
        grid.Controls.Add(actionGrid, 0, 0);

        var padGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(2), 0, S(10))
        };
        padGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        padGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        padGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _p1Preview = new StickPreviewControl { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(7), 0) };
        _p1Preview.Configure("P1 科迪", UiTheme.CodyBlue, "手柄 #1");
        _p1Preview.Click += (_, _) => _router.SelectPlayer(PlayerSlot.Player1);

        _p2Preview = new StickPreviewControl { Dock = DockStyle.Fill, Margin = new Padding(S(7), 0, 0, 0) };
        _p2Preview.Configure("P2 小梅", UiTheme.MayOrange, "手柄 #2");
        _p2Preview.Click += (_, _) => _router.SelectPlayer(PlayerSlot.Player2);

        padGrid.Controls.Add(_p1Preview, 0, 0);
        padGrid.Controls.Add(_p2Preview, 1, 0);
        grid.Controls.Add(padGrid, 0, 1);

        // 底部单行清爽提示 + 快速跳转
        var tipCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Padding = UiTheme.ScalePadding(this, 16, 8, 12, 8)
        };
        var tipGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 2,
            RowCount = 1
        };
        tipGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tipGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(112)));
        tipGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblMonitorTip = new Label
        {
            Dock = DockStyle.Fill,
            Text = "提示：先进「选择角色」再按 F12 确认双柄图标；跑图按 F2 开启角色跟随，按 C 可锁键切人。",
            Font = new Font(UiTheme.FontFamilyName, 8.6f),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };

        var btnToGuide = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "键位攻略 →",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold),
            Margin = new Padding(S(6), S(2), 0, S(2))
        };
        btnToGuide.Click += (_, _) => _tabBar.SelectedIndex = 2;

        tipGrid.Controls.Add(_lblMonitorTip, 0, 0);
        tipGrid.Controls.Add(btnToGuide, 1, 0);
        tipCard.Controls.Add(tipGrid);
        grid.Controls.Add(tipCard, 0, 2);

        return page;
    }

    // ==================== 页 2：手感设置 ====================
    private Panel BuildSettingsPage()
    {
        var page = new Panel { BackColor = UiTheme.CanvasBg };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 1
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);

        var sensCard = CreateSectionCard("鼠标视角手感", UiTheme.CodyBlue);
        sensCard.Margin = new Padding(0, 0, S(7), 0);
        grid.Controls.Add(sensCard, 0, 0);

        var btnResetSens = new ModernButton
        {
            Size = new Size(S(82), S(24)),
            Text = "恢复默认",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.TextSecondary,
            CornerRadius = 6f,
            Font = new Font(UiTheme.FontFamilyName, 8.0f, FontStyle.Regular),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnResetSens.Click += (_, _) => ResetSensitivityDefaults();
        sensCard.Controls.Add(btnResetSens);
        sensCard.Resize += (_, _) =>
        {
            btnResetSens.Location = new Point(sensCard.Width - btnResetSens.Width - S(16), S(7));
        };

        var sensBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 7
        };
        sensBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++)
            sensBody.RowStyles.Add(new RowStyle(SizeType.Percent, 20));
        sensBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(38)));
        sensBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(42)));
        sensCard.Controls.Add(sensBody);
        btnResetSens.BringToFront();

        _sldSens = MakeSlider("视角灵敏度", "基础转头速度", 20, 350, 115, v => $"{v / 100.0:F2}");
        _sldAimMult = MakeSlider("瞄准倍率", "按住右键降敏", 20, 150, 65, v => $"{v / 100.0:F2}x");
        _sldDeadzone = MakeSlider("反死区补偿", "消除摇杆中心死区", 0, 35, 18, v => $"{v}%");
        _sldSmooth = MakeSlider("响应跟手度", "越高越跟手", 15, 90, 55, v => $"{v}%");
        _sldFollowDist = MakeSlider("贴身跟随距离", "闭环停靠目标距离", 80, 300, 120, v => $"{v / 100.0:F2}m");
        _sldFollowDist.AccentColor = FollowCyan;

        sensBody.Controls.Add(_sldSens, 0, 0);
        sensBody.Controls.Add(_sldAimMult, 0, 1);
        sensBody.Controls.Add(_sldDeadzone, 0, 2);
        sensBody.Controls.Add(_sldSmooth, 0, 3);
        sensBody.Controls.Add(_sldFollowDist, 0, 4);

        _tglInvertY = MakeToggle("反转鼠标视角 Y 轴", "", topDivider: true);
        _tglFollowAutoJump = MakeToggle("跟随自动跳障碍", "遇台阶高差或卡墙自动跳跃");
        _tglFollowAutoJump.OnColor = FollowCyan;
        sensBody.Controls.Add(_tglInvertY, 0, 5);
        sensBody.Controls.Add(_tglFollowAutoJump, 0, 6);

        var optCard = CreateSectionCard("运行与防误锁", UiTheme.MayOrange);
        optCard.Margin = new Padding(S(7), 0, 0, 0);
        grid.Controls.Add(optCard, 1, 0);

        var optBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 10
        };
        optBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 10; i++)
            optBody.RowStyles.Add(new RowStyle(SizeType.Percent, 10f));
        optCard.Controls.Add(optBody);

        _tglOnlyTargetGame = MakeToggle("仅接管游戏窗口", "切出桌面自动放行");
        _tglOnlyTargetGame.ExtraRightReservedLogical = 122f;
        _txtTargetProcess = new ModernTextBox { Size = new Size(S(110), S(26)) };
        _txtTargetProcess.InputTextChanged += (_, _) => OnSettingChanged();
        _toolTip.SetToolTip(_txtTargetProcess, "目标游戏进程名关键词（支持逗号分隔多个）");
        _tglOnlyTargetGame.Controls.Add(_txtTargetProcess);
        _tglOnlyTargetGame.Resize += (_, _) =>
        {
            int boxW = S(110);
            int boxH = S(26);
            int rightReserve = S(58);
            _txtTargetProcess.SetBounds(
                Math.Max(S(136), _tglOnlyTargetGame.Width - rightReserve - boxW),
                (_tglOnlyTargetGame.Height - boxH) / 2,
                boxW,
                boxH);
        };
        optBody.Controls.Add(_tglOnlyTargetGame, 0, 0);

        _tglLockCursor = MakeToggle("游戏内锁光标", "按住左Alt临时释放鼠标");
        _tglAutoReleaseOnEsc = MakeToggle("Esc 自动松鼠标", "打开游戏暂停菜单时自动释放");
        _tglHud = MakeToggle("顶部 HUD 浮窗", "置顶穿透状态条 · F10 开关");
        _tglHudKeyHints = MakeToggle("HUD 键位速查条", "浮窗底部显示手柄↔键盘对照");
        _tglSound = MakeToggle("切控轻提示音", "切人 / 跟随 / 锁键 / 同步反馈");
        _tglSecondary = MakeToggle("副手方向键微操", "方向键与小键盘控制另一名角色");
        _tglSideButtons = MakeToggle("鼠标侧键快捷切人", "侧键1瞬切 · 侧键2锁键切人");
        _tglFollowCamera = MakeToggle("跟随自动转视角", "行进时平滑转动副视角朝向你");
        _tglFollowCamera.OnColor = FollowCyan;
        _tglSummonTeammate = MakeToggle("允许 F3 一键拉队友", "默认关闭只读 · 卡地形拉回身旁");
        _tglSummonTeammate.OnColor = UiTheme.AmberWarn;
        _toolTip.SetToolTip(_tglSummonTeammate, "默认关闭以保持绝对纯只读；开启后仅在按下 F3 瞬间临时写入队友坐标到你同平台身旁，绝不修改任何游戏文件");

        optBody.Controls.Add(_tglLockCursor, 0, 1);
        optBody.Controls.Add(_tglAutoReleaseOnEsc, 0, 2);
        optBody.Controls.Add(_tglHud, 0, 3);
        optBody.Controls.Add(_tglHudKeyHints, 0, 4);
        optBody.Controls.Add(_tglSound, 0, 5);
        optBody.Controls.Add(_tglSecondary, 0, 6);
        optBody.Controls.Add(_tglSideButtons, 0, 7);
        optBody.Controls.Add(_tglFollowCamera, 0, 8);
        optBody.Controls.Add(_tglSummonTeammate, 0, 9);

        return page;
    }

    // ==================== 页 3：键位攻略 ====================
    private Panel BuildGuidePage()
    {
        var page = new Panel { BackColor = UiTheme.CanvasBg };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 1,
            RowCount = 2
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(108)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);

        var stepGuide = new StepGuideCard
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, S(12))
        };
        grid.Controls.Add(stepGuide, 0, 0);

        var mapGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 3,
            RowCount = 1
        };
        mapGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        mapGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        mapGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        mapGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(mapGrid, 0, 1);

        var cardControl = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(6), 0) };
        cardControl.Configure("核心切控热键", UiTheme.SyncPurple,
        [
            ("Tab / 侧键1", "瞬切角色 (P1 ↔ P2)"),
            ("F2 / F3", "贴身跟随 / 一键拉队友"),
            ("C / 侧键2", "锁键并切人 (保持动作)"),
            ("~ (波浪键)", "开关双人同步 (P1+P2)"),
            ("R", "一键清空全部锁键"),
            ("F12", "自由鼠标 ↔ 双柄接管"),
            ("左Alt / Esc", "临时松鼠 / 菜单自动松鼠"),
            ("F10", "显示 / 隐藏 HUD 浮窗")
        ]);

        var cardMain = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(4), 0, S(4), 0) };
        cardMain.Configure("主手键位（当前角色）", UiTheme.CodyBlue,
        [
            ("W A S D", "移动 (左摇杆)"),
            ("移动鼠标", "视角 / 瞄准 (右摇杆)"),
            ("左键 / 右键", "主技 RT / 瞄准 LT"),
            ("空格 / 回车", "跳跃 / 二段跳 / 确认 A"),
            ("左 Shift", "冲刺 / 闪避 X"),
            ("左Ctrl / Q", "蹲砸 / 取消 / 返回 B"),
            ("E / F / G", "互动 Y / 抓钩 RB / LB"),
            ("中键 / Caps", "找队友 R3 / 快跑 L3")
        ]);

        var cardSecondary = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(6), 0, 0, 0) };
        cardSecondary.Configure("副手微操（另一角色）", UiTheme.MayOrange,
        [
            ("方向键 ↑↓←→", "独立移动另一名角色"),
            ("Num 0", "跳跃 (A)"),
            ("Num +", "章节主能力 (RT)"),
            ("Num Enter", "章节副能力 / 瞄准 (LT)"),
            ("Delete", "互动 / 机关 (Y)"),
            ("End", "绳索抓钩 (RB)"),
            ("右 Shift", "冲刺 / 闪避 (X)"),
            ("右 Ctrl", "下蹲 / 空中下砸 (B)")
        ]);

        mapGrid.Controls.Add(cardControl, 0, 0);
        mapGrid.Controls.Add(cardMain, 1, 0);
        mapGrid.Controls.Add(cardSecondary, 2, 0);

        return page;
    }

    private Control BuildFooterBar()
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(2), 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(180)));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblLastNotice = new Label
        {
            Dock = DockStyle.Fill,
            Text = "就绪：切入《双人成行》进入「选择角色」界面后按 F12 开启接管。",
            Font = new Font(UiTheme.FontFamilyName, 8.3f),
            ForeColor = UiTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CanvasBg
        };
        var lblEmergency = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Ctrl+Alt+F12 紧急退出",
            Font = new Font(UiTheme.FontFamilyName, 8.2f),
            ForeColor = UiTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = UiTheme.CanvasBg
        };

        footer.Controls.Add(_lblLastNotice, 0, 0);
        footer.Controls.Add(lblEmergency, 1, 0);
        return footer;
    }

    // ==================== 辅助构建方法 ====================
    private RoundedCard CreateSectionCard(string title, Color accent) => new()
    {
        Dock = DockStyle.Fill,
        FillColor = UiTheme.CardBg,
        BorderColor = UiTheme.BorderSubtle,
        CornerRadius = 12f,
        HeaderTitle = title,
        HeaderAccent = accent,
        ShowHeaderDivider = true,
        Padding = UiTheme.ScalePadding(this, 16, 48, 16, 12)
    };

    private ModernSliderRow MakeSlider(string title, string subtitle, int min, int max, int def, Func<int, string> fmt)
    {
        var sld = new ModernSliderRow
        {
            Dock = DockStyle.Fill,
            Title = title,
            Subtitle = subtitle,
            Minimum = min,
            Maximum = max,
            Value = def,
            AccentColor = UiTheme.CodyBlue,
            ValueFormatter = fmt,
            Margin = new Padding(0, S(2), 0, S(2))
        };
        sld.ValueChanged += (_, _) => OnSettingChanged();
        return sld;
    }

    private ModernToggleRow MakeToggle(string title, string subtitle, bool topDivider = false)
    {
        var tgl = new ModernToggleRow
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            Title = title,
            Subtitle = subtitle,
            ShowTopDivider = topDivider,
            OnColor = UiTheme.CodyBlue
        };
        tgl.CheckedChanged += (_, _) => OnSettingChanged();
        return tgl;
    }

    private void ResetSensitivityDefaults()
    {
        var def = new AppSettings();
        _loadingSettings = true;
        try
        {
            _sldSens.Value = (int)Math.Round(def.MouseSensitivity * 100);
            _sldAimMult.Value = (int)Math.Round(def.AimSensitivityMultiplier * 100);
            _sldDeadzone.Value = (int)Math.Round(def.AntiDeadzone * 100);
            _sldSmooth.Value = (int)Math.Round(def.MouseSmoothing * 100);
            _sldFollowDist.Value = (int)Math.Round(def.FollowDistanceMeters * 100);
            _tglInvertY.Checked = def.InvertY;
            _tglFollowAutoJump.Checked = def.FollowAutoJump;
        }
        finally
        {
            _loadingSettings = false;
        }
        OnSettingChanged();
        _lblLastNotice.Text = "已恢复默认视角与贴身跟随参数。";
    }

    private void ApplySettingsToControls()
    {
        _loadingSettings = true;
        try
        {
            _sldSens.Value = Math.Clamp((int)Math.Round(_settings.MouseSensitivity * 100), _sldSens.Minimum, _sldSens.Maximum);
            _sldAimMult.Value = Math.Clamp((int)Math.Round(_settings.AimSensitivityMultiplier * 100), _sldAimMult.Minimum, _sldAimMult.Maximum);
            _sldDeadzone.Value = Math.Clamp((int)Math.Round(_settings.AntiDeadzone * 100), _sldDeadzone.Minimum, _sldDeadzone.Maximum);
            _sldSmooth.Value = Math.Clamp((int)Math.Round(_settings.MouseSmoothing * 100), _sldSmooth.Minimum, _sldSmooth.Maximum);
            _sldFollowDist.Value = Math.Clamp((int)Math.Round(_settings.FollowDistanceMeters * 100), _sldFollowDist.Minimum, _sldFollowDist.Maximum);
            _tglInvertY.Checked = _settings.InvertY;
            _tglFollowAutoJump.Checked = _settings.FollowAutoJump;

            _tglOnlyTargetGame.Checked = _settings.OnlyTargetGameWindow;
            _txtTargetProcess.InputText = _settings.TargetProcessFilter;
            _tglLockCursor.Checked = _settings.LockCursorInGame;
            _tglAutoReleaseOnEsc.Checked = _settings.AutoReleaseMouseOnEsc;
            _tglHud.Checked = _settings.ShowHudOverlay;
            _tglHudKeyHints.Checked = _settings.ShowHudKeyHints;
            _tglSound.Checked = _settings.EnableSoundFeedback;
            _tglSecondary.Checked = _settings.EnableSecondaryMicroControl;
            _tglSideButtons.Checked = _settings.SideButton1SwitchesPlayer;
            _tglFollowCamera.Checked = _settings.FollowCameraRotation;
            _tglSummonTeammate.Checked = _settings.EnableSummonTeammate;
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    private void OnSettingChanged()
    {
        if (_loadingSettings) return;

        _settings.MouseSensitivity = _sldSens.Value / 100.0;
        _settings.AimSensitivityMultiplier = _sldAimMult.Value / 100.0;
        _settings.AntiDeadzone = _sldDeadzone.Value / 100.0;
        _settings.MouseSmoothing = _sldSmooth.Value / 100.0;
        _settings.FollowDistanceMeters = _sldFollowDist.Value / 100.0;
        _settings.InvertY = _tglInvertY.Checked;
        _settings.FollowAutoJump = _tglFollowAutoJump.Checked;

        _settings.OnlyTargetGameWindow = _tglOnlyTargetGame.Checked;
        _settings.TargetProcessFilter = _txtTargetProcess.InputText.Trim();
        _settings.LockCursorInGame = _tglLockCursor.Checked;
        _settings.AutoReleaseMouseOnEsc = _tglAutoReleaseOnEsc.Checked;
        _settings.ShowHudOverlay = _tglHud.Checked;
        _settings.ShowHudKeyHints = _tglHudKeyHints.Checked;
        _settings.EnableSoundFeedback = _tglSound.Checked;
        _settings.EnableSecondaryMicroControl = _tglSecondary.Checked;
        _settings.SideButton1SwitchesPlayer = _tglSideButtons.Checked;
        _settings.SideButton2LocksAndSwitches = _tglSideButtons.Checked;
        _settings.FollowCameraRotation = _tglFollowCamera.Checked;
        _settings.EnableSummonTeammate = _tglSummonTeammate.Checked;

        _router.Settings = _settings;
        _settings.Save();

        if (_settings.ShowHudOverlay)
        {
            if (!_hudForm.Visible)
            {
                _hudForm.PositionAtTopCenter(_settings.HudX, _settings.HudY);
                _hudForm.Show();
            }
        }
        else if (_hudForm.Visible)
        {
            _hudForm.Hide();
        }
    }

    private void RefreshUi()
    {
        var snap = _router.GetTelemetrySnapshot();
        Color nextDotColor;

        if (!snap.IsCapturing)
        {
            nextDotColor = UiTheme.SuccessGreen;
            _lblModeTitle.Text = "菜单自由鼠标";
            _lblModeTitle.ForeColor = UiTheme.SuccessGreen;
            _lblModeSub.Text = "进入「选择角色」界面后，按 F12 开启双柄接管";

            _btnToggleCapture.Text = "开启接管";
            _btnToggleCapture.AccentColor = UiTheme.SuccessBtn;
            _btnToggleCapture.HoverAccentColor = UiTheme.SuccessBtnHover;

            _pillFocus.Text = "菜单自由态";
            _pillFocus.DotColor = UiTheme.SuccessGreen;
            _pillFocus.ForeColor = UiTheme.TextSecondary;
            _pillFocus.PillBg = UiTheme.CardBg;
            _pillFocus.PillBorder = UiTheme.BorderSubtle;
        }
        else
        {
            _btnToggleCapture.Text = "暂停接管";
            _btnToggleCapture.AccentColor = UiTheme.DangerBtn;
            _btnToggleCapture.HoverAccentColor = UiTheme.DangerBtnHover;

            _pillFocus.Text = snap.IsGameWindowFocused ? "接管游戏中" : "等待切入游戏";
            _pillFocus.DotColor = snap.IsGameWindowFocused ? UiTheme.CodyBlue : UiTheme.AmberWarn;
            _pillFocus.ForeColor = snap.IsGameWindowFocused ? UiTheme.CodyBlue : UiTheme.AmberText;
            _pillFocus.PillBg = UiTheme.WithAlpha(_pillFocus.DotColor, 24);
            _pillFocus.PillBorder = UiTheme.WithAlpha(_pillFocus.DotColor, 85);

            string focusHint = snap.IsGameWindowFocused
                ? "正在接管游戏键鼠 · 按住左Alt可临时释放鼠标"
                : "已就绪，切入游戏窗口后自动开始接管";

            switch (snap.Mode)
            {
                case ControlMode.SinglePlayer1:
                    nextDotColor = UiTheme.CodyBlue;
                    _lblModeTitle.Text = snap.IsFollowEnabled ? "P1 科迪 · 贴身跟随" : "P1 科迪";
                    _lblModeTitle.ForeColor = UiTheme.CodyBlue;
                    _lblModeSub.Text = snap.IsFollowEnabled
                        ? BuildFollowSubtitle("P2 小梅", snap)
                        : focusHint;
                    break;
                case ControlMode.SinglePlayer2:
                    nextDotColor = UiTheme.MayOrange;
                    _lblModeTitle.Text = snap.IsFollowEnabled ? "P2 小梅 · 贴身跟随" : "P2 小梅";
                    _lblModeTitle.ForeColor = UiTheme.MayOrange;
                    _lblModeSub.Text = snap.IsFollowEnabled
                        ? BuildFollowSubtitle("P1 科迪", snap)
                        : focusHint;
                    break;
                default:
                    nextDotColor = UiTheme.SyncPurple;
                    _lblModeTitle.Text = "双人同步 (P1 + P2)";
                    _lblModeTitle.ForeColor = UiTheme.SyncPurple;
                    _lblModeSub.Text = "当前键鼠同时驱动科迪与小梅（~ / Tab 退出）";
                    break;
            }
        }

        if (_currentModeDotColor != nextDotColor)
        {
            _currentModeDotColor = nextDotColor;
            _modeDot.Invalidate();
        }

        _lblMonitorTip.Text = snap.TrackingStatus switch
        {
            TrackingStatus.Ready when snap.IsFollowEnabled && snap.IsFollowBlocked =>
                snap.SummonEnabled
                    ? "此处地形卡阻，跟随已暂停重试 · 按 F3 一键拉队友到身旁，或按 Tab 手动过。"
                    : "此处地形卡阻，跟随已暂停重试 · 按 Tab 手动过，或在「手感设置」开启 F3 一键拉队友。",
            TrackingStatus.Ready when snap.IsFollowEnabled =>
                $"3D 坐标已锁定 · 当前双人距离 {snap.CurrentCharacterDistanceMeters:F1}m（目标 {snap.FollowDistanceMeters:F1}m · F2 关闭 / F3 拉回）",
            TrackingStatus.Ready =>
                $"3D 坐标已锁定 · 当前双人距离 {snap.CurrentCharacterDistanceMeters:F1}m · 按 F2 开启贴身跟随，按 C 可锁键切人。",
            TrackingStatus.PausedOrCutscene =>
                $"{snap.TrackingStatusText} · 恢复游玩后自动继续 3D 闭环跟随。",
            _ =>
                $"3D 追踪：{snap.TrackingStatusText} · 进双人关卡后按 F2 开启贴身跟随。"
        };

        bool hasAnyLock = snap.Player1Locks.HasAnyLock || snap.Player2Locks.HasAnyLock;

        _btnSwitchPlayer.Text = snap.Mode == ControlMode.SinglePlayer2 ? "切回 P1" : "切到 P2";
        _btnSwitchPlayer.AccentColor = snap.Mode == ControlMode.SinglePlayer2 ? UiTheme.CodyBlue : UiTheme.MayOrange;
        _btnFollowMode.IsActive = snap.IsFollowEnabled && snap.Mode != ControlMode.SyncBoth;
        _btnSyncMode.IsActive = snap.Mode == ControlMode.SyncBoth;
        _btnClearLocks.IsActive = hasAnyLock;
        _btnClearLocks.Text = hasAnyLock ? "清空锁键" : "清空锁键";

        bool p1Active = snap.IsCapturing && (snap.Mode == ControlMode.SinglePlayer1 || snap.Mode == ControlMode.SyncBoth);
        bool p2Active = snap.IsCapturing && (snap.Mode == ControlMode.SinglePlayer2 || snap.Mode == ControlMode.SyncBoth);
        bool p1Following = snap.IsCapturing && snap.IsFollowEnabled && snap.Mode == ControlMode.SinglePlayer2 && !snap.Player1Locks.HasAnyLock;
        bool p2Following = snap.IsCapturing && snap.IsFollowEnabled && snap.Mode == ControlMode.SinglePlayer1 && !snap.Player2Locks.HasAnyLock;

        _p1Preview.UpdateTelemetry(p1Active, p1Following, snap.Player1State, snap.Player1Locks);
        _p2Preview.UpdateTelemetry(p2Active, p2Following, snap.Player2State, snap.Player2Locks);

        if (_hudForm.Visible)
            _hudForm.UpdateTelemetry(snap, _settings.ShowHudKeyHints);

        string diag = _interceptor.LastDiagnostic;
        if (!string.IsNullOrEmpty(diag) && diag != "等待输入事件..." && _lblLastNotice.Text != diag)
            _lblLastNotice.Text = diag;
    }

    private static string BuildFollowSubtitle(string followerName, RouterTelemetrySnapshot snap)
    {
        if (snap.TrackingStatus == TrackingStatus.Ready)
        {
            if (snap.IsFollowBlocked)
            {
                return snap.SummonEnabled
                    ? $"{followerName} 遇复杂地形暂停 · 按 F3 一键拉回你身旁，或按 Tab 切人"
                    : $"{followerName} 遇复杂地形暂停 · 可按 Tab 手动过或在设置开启 F3 拉队友";
            }
            string state = snap.IsFollowerMoving ? "紧跟中" : "已贴身";
            return $"{followerName} 3D 闭环{state} · 当前距 {snap.CurrentCharacterDistanceMeters:F1}m（目标 {snap.FollowDistanceMeters:F1}m · F2 关闭）";
        }
        return $"{snap.TrackingStatusText}（目标 {snap.FollowDistanceMeters:F1}m · F2 关闭）";
    }
}
