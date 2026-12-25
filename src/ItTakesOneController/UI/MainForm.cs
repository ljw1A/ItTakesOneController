using System.Diagnostics;
using ItTakesOneController.Config;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 主控面板 v2.0（Fluent 暗色高 DPI 现代版式 · 零冗余 · 零截断 · 四标签页清晰分栏）。
/// </summary>
public sealed class MainForm : Form
{
    private static readonly Color EmeraldAccent = Color.FromArgb(16, 185, 129);
    private static readonly Color CyanAccent = Color.FromArgb(6, 182, 212);
    private static readonly Color RoseAccent = Color.FromArgb(244, 114, 182);

    private readonly AppSettings _settings;
    private readonly ViGEmGamepadManager _gamepadManager = new();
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
    private ModernButton _btnCombined = null!;
    private ModernButton _btnSyncMode = null!;
    private ModernButton _btnClearLocks = null!;
    private StickPreviewControl _p1Preview = null!;
    private StickPreviewControl _p2Preview = null!;
    private Label _lblMonitorTip = null!;

    // 页 2：通关辅助
    private ModernButton _btnPackCombined = null!;
    private ModernButton _btnPackFollow = null!;
    private ModernButton _btnPackMirror = null!;
    private ModernSliderRow _sldFollowDelay = null!;
    private ModernSliderRow _sldTurboHz = null!;
    private ModernButton _btnMacroRecord = null!;
    private ModernButton _btnMacroPlayOnce = null!;
    private ModernButton _btnMacroPlayLoop = null!;
    private StatusPill _pillMacroStatus = null!;

    // 页 3：手感设置
    private ModernSliderRow _sldSens = null!;
    private ModernSliderRow _sldAimMult = null!;
    private ModernSliderRow _sldDeadzone = null!;
    private ModernSliderRow _sldSmooth = null!;
    private ModernToggleRow _tglInvertY = null!;

    private ModernToggleRow _tglOnlyTargetGame = null!;
    private ModernTextBox _txtTargetProcess = null!;
    private ModernToggleRow _tglLockCursor = null!;
    private ModernToggleRow _tglAutoReleaseOnEsc = null!;
    private ModernToggleRow _tglHud = null!;
    private ModernToggleRow _tglHudKeyHints = null!;
    private ModernToggleRow _tglSound = null!;
    private ModernToggleRow _tglSecondary = null!;
    private ModernToggleRow _tglSideButtons = null!;

    // 底部状态栏
    private Label _lblLastNotice = null!;
    private Color _currentModeDotColor = UiTheme.SuccessGreen;
    private bool _loadingSettings;

    public MainForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        _settings = AppSettings.Load();
        _router = new DualPlayerRouter(_gamepadManager, _settings);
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
        Text = "双人成行 · 单人双柄切控器 v2.0";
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));  // 2. 四分段导航栏 + 双状态胶囊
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
            BuildAssistPackPage(),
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
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(464)));
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        strip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _tabBar = new SegmentedTabBar
        {
            Dock = DockStyle.Fill,
            Tabs = ["双柄监控", "通关辅助", "手感设置", "键位攻略"]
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(52))); // 简洁提示 + 快速跳转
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
            Text = "切到 P2 小梅",
            HotkeyHint = "Tab",
            AccentColor = UiTheme.MayOrange,
            Margin = new Padding(0, 0, S(6), 0)
        };
        _btnSwitchPlayer.Click += (_, _) => _router.SwitchPlayer();

        _btnCombined = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "合体模式",
            HotkeyHint = "F3",
            AccentColor = EmeraldAccent,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        _btnCombined.Click += (_, _) => _router.ToggleCombinedMode();
        _toolTip.SetToolTip(_btnCombined, "左手移动/跳冲控一人，右手鼠标瞄准开火控另一人（Tab 互换）");

        _btnSyncMode = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "双人同步",
            HotkeyHint = "~",
            AccentColor = UiTheme.SyncPurple,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        _btnSyncMode.Click += (_, _) => _router.ToggleSyncMode();

        _btnClearLocks = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "全部清空",
            HotkeyHint = "R",
            AccentColor = UiTheme.AmberWarn,
            Margin = new Padding(S(6), 0, 0, 0)
        };
        _btnClearLocks.Click += (_, _) => _router.ClearAllLocks();
        _toolTip.SetToolTip(_btnClearLocks, "一键清除全部长按锁、连发锁并停止宏回放");

        actionGrid.Controls.Add(_btnSwitchPlayer, 0, 0);
        actionGrid.Controls.Add(_btnCombined, 1, 0);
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
            ColumnCount = 3,
            RowCount = 1
        };
        tipGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tipGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(108)));
        tipGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(108)));
        tipGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblMonitorTip = new Label
        {
            Dock = DockStyle.Fill,
            Text = "上手提示：先用自由鼠标进「选择角色」，按 F12 确认两人脚下均为手柄图标。",
            Font = new Font(UiTheme.FontFamilyName, 8.6f),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };

        var btnToAssist = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "通关辅助 →",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = EmeraldAccent,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold),
            Margin = new Padding(S(6), S(2), S(4), S(2))
        };
        btnToAssist.Click += (_, _) => _tabBar.SelectedIndex = 1;

        var btnToGuide = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "键位攻略 →",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold),
            Margin = new Padding(S(4), S(2), 0, S(2))
        };
        btnToGuide.Click += (_, _) => _tabBar.SelectedIndex = 3;

        tipGrid.Controls.Add(_lblMonitorTip, 0, 0);
        tipGrid.Controls.Add(btnToAssist, 1, 0);
        tipGrid.Controls.Add(btnToGuide, 2, 0);
        tipCard.Controls.Add(tipGrid);
        grid.Controls.Add(tipCard, 0, 2);

        return page;
    }

    // ==================== 页 2：通关辅助 ====================
    private Panel BuildAssistPackPage()
    {
        var page = new Panel { BackColor = UiTheme.CanvasBg };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 2
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        page.Controls.Add(grid);

        // 1. 左上卡：协同驾驶与跟跑
        var c1 = CreateSectionCard("协同与跟跑", EmeraldAccent);
        c1.Margin = new Padding(0, 0, S(7), S(7));
        grid.Controls.Add(c1, 0, 0);

        var c1Body = CreateThreeRowCardBody(S(42), S(74));
        c1.Controls.Add(c1Body);

        var c1Btns = CreateEqualColumns(3);
        _btnPackCombined = MakeCompactBtn("合体", "F3", EmeraldAccent, () => _router.ToggleCombinedMode(),
            "左手 WASD+跳冲 控角色 A，右手鼠标瞄准开火控角色 B（Tab 互换），专治空战/划船/Boss");
        _btnPackFollow = MakeCompactBtn("跟跑", "F2", CyanAccent, () => _router.ToggleDelayedFollow(),
            "副角色自动延迟复刻你的走位/跳/冲/抓钩，跑酷滑轨只跑一遍");
        _btnPackMirror = MakeCompactBtn("镜像", "F4", RoseAccent, () => _router.ToggleMirrorSyncMode(),
            "双人左右反向同步（A/D 与水平视角镜像），专治对称机关与划船", last: true);
        c1Btns.Controls.Add(_btnPackCombined, 0, 0);
        c1Btns.Controls.Add(_btnPackFollow, 1, 0);
        c1Btns.Controls.Add(_btnPackMirror, 2, 0);
        c1Body.Controls.Add(c1Btns, 0, 0);

        _sldFollowDelay = new ModernSliderRow
        {
            Dock = DockStyle.Fill,
            Title = "延迟跟跑间隔",
            Subtitle = "副角色滞后复刻时间",
            Minimum = 20,
            Maximum = 150,
            Value = 55,
            AccentColor = CyanAccent,
            ValueFormatter = v => $"{v / 100.0:F2}s",
            Margin = new Padding(0, S(8), 0, 0)
        };
        _sldFollowDelay.ValueChanged += (_, _) => OnSettingChanged();
        c1Body.Controls.Add(_sldFollowDelay, 0, 1);

        c1Body.Controls.Add(MakeFootnote("合体左移右射 · 跟跑自动复刻 · 镜像左右反向（悬停按钮看详解）"), 0, 2);

        // 2. 右上卡：锁键与 QTE 连发
        var c2 = CreateSectionCard("锁键与 QTE 连发", UiTheme.AmberWarn);
        c2.Margin = new Padding(S(7), 0, 0, S(7));
        grid.Controls.Add(c2, 1, 0);

        var c2Body = CreateThreeRowCardBody(S(42), S(74));
        c2.Controls.Add(c2Body);

        var c2Btns = CreateEqualColumns(3);
        c2Btns.Controls.Add(MakeCompactBtn("长按锁切", "C", UiTheme.AmberWarn, () => _router.LockCurrentAndSwitch(),
            "按住喷树液/时间回溯/磁铁/拉杆时按 C（或鼠标侧键2），前一人保持按住并立刻切控另一人"), 0, 0);
        c2Btns.Controls.Add(MakeCompactBtn("连发锁切", "V", UiTheme.MayOrange, () => _router.TurboLockCurrentAndSwitch(),
            "按住 E/左键/空格 时按 V，前一人高频自动连点（专治 QTE 狂按挣脱/打气）；重按原键或 R 解锁"), 1, 0);
        c2Btns.Controls.Add(MakeCompactBtn("全解锁", "R", UiTheme.TextSecondary, () => _router.ClearAllLocks(),
            "清空双角色全部长按锁与连发锁，并停止动作回放", last: true), 2, 0);
        c2Body.Controls.Add(c2Btns, 0, 0);

        _sldTurboHz = new ModernSliderRow
        {
            Dock = DockStyle.Fill,
            Title = "连发锁频率",
            Subtitle = "QTE 狂按 / 自动连射速率",
            Minimum = 5,
            Maximum = 20,
            Value = 14,
            AccentColor = UiTheme.MayOrange,
            ValueFormatter = v => $"{v}次/s",
            Margin = new Padding(0, S(8), 0, 0)
        };
        _sldTurboHz.ValueChanged += (_, _) => OnSettingChanged();
        c2Body.Controls.Add(_sldTurboHz, 0, 1);

        c2Body.Controls.Add(MakeFootnote("按住技能按 C 死死按住切人 · 按 V 高频连点挣脱"), 0, 2);

        // 3. 左下卡：动作录播宏
        var c3 = CreateSectionCard("动作录播宏", UiTheme.CodyBlue);
        c3.Margin = new Padding(0, S(7), S(7), 0);
        grid.Controls.Add(c3, 0, 1);

        var c3Body = CreateThreeRowCardBody(S(42), S(46));
        c3.Controls.Add(c3Body);

        var c3Btns = CreateEqualColumns(3);
        _btnMacroRecord = MakeCompactBtn("录制/停", "F6", UiTheme.DangerRed, () => _router.ToggleMacroRecording(),
            "控角色 A 时按 F6 录制一段操作（最长 30 秒），再按 F6 停止");
        _btnMacroPlayOnce = MakeCompactBtn("单次播", "F7", UiTheme.CodyBlue, () => _router.ToggleMacroPlayback(loop: false),
            "切到角色 B 后按 F7，把录好的操作单次回放给角色 A 执行");
        _btnMacroPlayLoop = MakeCompactBtn("循环播", "F8", UiTheme.SyncPurple, () => _router.ToggleMacroPlayback(loop: true),
            "切到角色 B 后按 F8，循环回放给角色 A（适合往返踩板/定时开火），按 R 停止", last: true);
        c3Btns.Controls.Add(_btnMacroRecord, 0, 0);
        c3Btns.Controls.Add(_btnMacroPlayOnce, 1, 0);
        c3Btns.Controls.Add(_btnMacroPlayLoop, 2, 0);
        c3Body.Controls.Add(c3Btns, 0, 0);

        _pillMacroStatus = new StatusPill
        {
            Dock = DockStyle.Fill,
            Text = "尚未录制（按 F6 录制当前角色，最长 30s）",
            DotColor = UiTheme.TextMuted,
            PillBg = UiTheme.InputBg,
            PillBorder = UiTheme.Divider,
            Margin = new Padding(0, S(10), 0, S(4))
        };
        c3Body.Controls.Add(_pillMacroStatus, 0, 1);

        c3Body.Controls.Add(MakeFootnote("F6 录角色A动作 → 切角色B按 F7 单次或 F8 循环代操"), 0, 2);

        // 4. 右下卡：同步脉冲与存档
        var c4 = CreateSectionCard("同步脉冲与存档", UiTheme.SyncPurple);
        c4.Margin = new Padding(S(7), S(7), 0, 0);
        grid.Controls.Add(c4, 1, 1);

        var c4Body = CreateThreeRowCardBody(S(42), S(48));
        c4.Controls.Add(c4Body);

        var c4Btns = CreateEqualColumns(3);
        c4Btns.Controls.Add(MakeCompactBtn("同步互动", "G", UiTheme.SyncPurple, () => _router.TriggerSyncCombo(SyncComboKind.SyncInteract),
            "向两个虚拟手柄 0ms 同步发送 Y 互动脉冲，秒过双人同步拉闸"), 0, 0);
        c4Btns.Controls.Add(MakeCompactBtn("同步跳砸", "B", UiTheme.SyncPurple, () => _router.TriggerSyncCombo(SyncComboKind.SyncGroundPound),
            "向两个虚拟手柄 0ms 同步发送跳起+空中下砸，秒过同步臀压按钮"), 1, 0);
        c4Btns.Controls.Add(MakeCompactBtn("双方互找", "H", CyanAccent, () => _router.TriggerSyncCombo(SyncComboKind.SyncFindPartner),
            "双人同时触发 R3 查找队友位置", last: true), 2, 0);
        c4Body.Controls.Add(c4Btns, 0, 0);

        var backupRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, S(10), 0, S(2))
        };
        backupRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        backupRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        backupRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var btnBackup = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "一键备份原版存档",
            AccentColor = UiTheme.SuccessGreen,
            ShowLeadingDot = true,
            UseElevatedSurface = true,
            CornerRadius = 9f,
            Font = new Font(UiTheme.FontFamilyName, 8.8f, FontStyle.Bold),
            Margin = new Padding(0, 0, S(8), 0)
        };
        btnBackup.Click += (_, _) =>
        {
            var res = SaveBackupHelper.BackupGameSaves();
            MessageBox.Show(res.Message, res.Success ? "存档备份成功" : "备份提示",
                MessageBoxButtons.OK, res.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        };
        _toolTip.SetToolTip(btnBackup, "只读复制《双人成行》本地存档到本程序 backups\\ 目录，绝不改动原存档");

        var btnOpenBak = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "打开备份目录",
            AccentColor = UiTheme.TextSecondary,
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            CornerRadius = 9f,
            Font = new Font(UiTheme.FontFamilyName, 8.6f, FontStyle.Regular)
        };
        btnOpenBak.Click += (_, _) =>
        {
            string dir = SaveBackupHelper.GetBackupRootDirectory();
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        };

        backupRow.Controls.Add(btnBackup, 0, 0);
        backupRow.Controls.Add(btnOpenBak, 1, 0);
        c4Body.Controls.Add(backupRow, 0, 1);

        c4Body.Controls.Add(MakeFootnote("G/B/H 双柄零延迟精准脉冲 · 存档备份仅只读复制"), 0, 2);

        return page;
    }

    // ==================== 页 3：手感设置 ====================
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

        // 左卡：鼠标视角手感
        var sensCard = CreateSectionCard("鼠标视角手感", UiTheme.CodyBlue);
        sensCard.Margin = new Padding(0, 0, S(7), 0);
        grid.Controls.Add(sensCard, 0, 0);

        // 标题栏右上角「恢复默认」轻按钮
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
            RowCount = 5
        };
        sensBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++)
            sensBody.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
        sensBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(48)));
        sensCard.Controls.Add(sensBody);
        btnResetSens.BringToFront();

        _sldSens = MakeSlider("视角灵敏度", "基础转头速度", 20, 350, 115, v => $"{v / 100.0:F2}");
        _sldAimMult = MakeSlider("瞄准倍率", "按住右键降敏", 20, 150, 65, v => $"{v / 100.0:F2}x");
        _sldDeadzone = MakeSlider("反死区补偿", "消除摇杆中心死区", 0, 35, 18, v => $"{v}%");
        _sldSmooth = MakeSlider("响应跟手度", "越高越跟手", 15, 90, 55, v => $"{v}%");

        sensBody.Controls.Add(_sldSens, 0, 0);
        sensBody.Controls.Add(_sldAimMult, 0, 1);
        sensBody.Controls.Add(_sldDeadzone, 0, 2);
        sensBody.Controls.Add(_sldSmooth, 0, 3);

        _tglInvertY = MakeToggle("反转鼠标视角 Y 轴", "", topDivider: true);
        sensBody.Controls.Add(_tglInvertY, 0, 4);

        // 右卡：运行与防误锁（8 行笔直右对齐，零滚动条）
        var optCard = CreateSectionCard("运行与防误锁", UiTheme.MayOrange);
        optCard.Margin = new Padding(S(7), 0, 0, 0);
        grid.Controls.Add(optCard, 1, 0);

        var optBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 8
        };
        optBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 8; i++)
            optBody.RowStyles.Add(new RowStyle(SizeType.Percent, 12.5f));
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
        _tglSound = MakeToggle("切控轻提示音", "切人 / 锁键 / 增强模式反馈");
        _tglSecondary = MakeToggle("副手方向键微操", "方向键与小键盘控制另一名角色");
        _tglSideButtons = MakeToggle("鼠标侧键快捷切人", "侧键1瞬切 · 侧键2长按锁切");

        optBody.Controls.Add(_tglLockCursor, 0, 1);
        optBody.Controls.Add(_tglAutoReleaseOnEsc, 0, 2);
        optBody.Controls.Add(_tglHud, 0, 3);
        optBody.Controls.Add(_tglHudKeyHints, 0, 4);
        optBody.Controls.Add(_tglSound, 0, 5);
        optBody.Controls.Add(_tglSecondary, 0, 6);
        optBody.Controls.Add(_tglSideButtons, 0, 7);

        return page;
    }

    // ==================== 页 4：键位攻略 ====================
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

        var cardAssist = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(6), 0) };
        cardAssist.Configure("增强与切控热键", EmeraldAccent,
        [
            ("Tab / 侧1", "瞬切 / 合体互换"),
            ("C / 侧2", "长按锁键并切人"),
            ("V", "QTE 连发锁切"),
            ("F3 / F2", "合体 / 延迟跟跑"),
            ("~ / F4", "同向 / 镜像同步"),
            ("G / B / H", "双互 / 双砸 / 互找"),
            ("F6 / F7 / F8", "录宏 / 单次 / 循环"),
            ("R / F12 / Alt", "全清 / 接管 / 松鼠")
        ]);

        var cardMain = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(4), 0, S(4), 0) };
        cardMain.Configure("主手键位（键鼠）", UiTheme.CodyBlue,
        [
            ("W A S D", "移动 (左摇杆)"),
            ("移动鼠标", "视角 (右摇杆)"),
            ("左键 / 右键", "主技 RT / 瞄准 LT"),
            ("空格 / 回车", "跳跃 / 确认 A"),
            ("左 Shift", "冲刺 / 闪避 X"),
            ("左Ctrl / 退格", "蹲砸 / 返回 B"),
            ("E / F / Q", "互动 Y / 抓钩 / LB"),
            ("中键 / Caps", "找队友 R3 / 快跑")
        ]);

        var cardChapters = new KeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(6), 0, 0, 0) };
        cardChapters.Configure("卡关推荐 & 副手", UiTheme.MayOrange,
        [
            ("树液 / 磁铁", "按住按 C 长按锁切"),
            ("空战 / 划船", "开 F3 合体左移右射"),
            ("跑酷 / 滑轨", "开 F2 延迟自动跟跑"),
            ("QTE 狂按", "按住按 V 连发锁切"),
            ("拉闸 / 臀压", "按 G 双互 / B 双砸"),
            ("往返机关", "F6 录制 + F8 循环"),
            ("方向键", "副手移动另一角色"),
            ("Num0 / + / Del", "副手 跳 / 技 / 互")
        ]);

        mapGrid.Controls.Add(cardAssist, 0, 0);
        mapGrid.Controls.Add(cardMain, 1, 0);
        mapGrid.Controls.Add(cardChapters, 2, 0);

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

    private static TableLayoutPanel CreateThreeRowCardBody(int row0Height, int row1Height)
    {
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 3
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, row0Height));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, row1Height));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return body;
    }

    private static TableLayoutPanel CreateEqualColumns(int count)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = count,
            RowCount = 1
        };
        float pct = 100f / count;
        for (int i = 0; i < count; i++)
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, pct));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return row;
    }

    private ModernButton MakeCompactBtn(string text, string hotkey, Color accent, Action onClick, string tooltip, bool last = false)
    {
        var btn = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = text,
            HotkeyHint = hotkey,
            AccentColor = accent,
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            CornerRadius = 9f,
            Font = new Font(UiTheme.FontFamilyName, 8.8f, FontStyle.Bold),
            Margin = new Padding(0, 0, last ? 0 : S(8), 0)
        };
        btn.Click += (_, _) => onClick();
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
    }

    private Label MakeFootnote(string text) => new()
    {
        Dock = DockStyle.Fill,
        Text = text,
        Font = new Font(UiTheme.FontFamilyName, 8.1f),
        ForeColor = UiTheme.TextMuted,
        TextAlign = ContentAlignment.BottomLeft,
        AutoEllipsis = true,
        BackColor = UiTheme.CardBg,
        Padding = new Padding(S(2), 0, 0, S(2))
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
            _tglInvertY.Checked = def.InvertY;
        }
        finally
        {
            _loadingSettings = false;
        }
        OnSettingChanged();
        _lblLastNotice.Text = "已恢复默认鼠标视角手感参数。";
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
            _sldFollowDelay.Value = Math.Clamp((int)Math.Round(_settings.DelayedFollowSeconds * 100), _sldFollowDelay.Minimum, _sldFollowDelay.Maximum);
            _sldTurboHz.Value = Math.Clamp((int)Math.Round(_settings.TurboFrequencyHz), _sldTurboHz.Minimum, _sldTurboHz.Maximum);
            _tglInvertY.Checked = _settings.InvertY;

            _tglOnlyTargetGame.Checked = _settings.OnlyTargetGameWindow;
            _txtTargetProcess.InputText = _settings.TargetProcessFilter;
            _tglLockCursor.Checked = _settings.LockCursorInGame;
            _tglAutoReleaseOnEsc.Checked = _settings.AutoReleaseMouseOnEsc;
            _tglHud.Checked = _settings.ShowHudOverlay;
            _tglHudKeyHints.Checked = _settings.ShowHudKeyHints;
            _tglSound.Checked = _settings.EnableSoundFeedback;
            _tglSecondary.Checked = _settings.EnableSecondaryMicroControl;
            _tglSideButtons.Checked = _settings.SideButton1SwitchesPlayer;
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
        _settings.DelayedFollowSeconds = _sldFollowDelay.Value / 100.0;
        _settings.TurboFrequencyHz = _sldTurboHz.Value;
        _settings.InvertY = _tglInvertY.Checked;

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
                    _lblModeTitle.Text = snap.DelayedFollowEnabled ? "P1 科迪 · 跟跑中" : "P1 科迪";
                    _lblModeTitle.ForeColor = UiTheme.CodyBlue;
                    _lblModeSub.Text = snap.DelayedFollowEnabled
                        ? $"P2 小梅延迟 {snap.DelayedFollowSeconds:F2}s 自动复刻你的操作（F2 关闭）"
                        : focusHint;
                    break;
                case ControlMode.SinglePlayer2:
                    nextDotColor = UiTheme.MayOrange;
                    _lblModeTitle.Text = snap.DelayedFollowEnabled ? "P2 小梅 · 跟跑中" : "P2 小梅";
                    _lblModeTitle.ForeColor = UiTheme.MayOrange;
                    _lblModeSub.Text = snap.DelayedFollowEnabled
                        ? $"P1 科迪延迟 {snap.DelayedFollowSeconds:F2}s 自动复刻你的操作（F2 关闭）"
                        : focusHint;
                    break;
                case ControlMode.CombinedP1MoveP2Aim:
                    nextDotColor = EmeraldAccent;
                    _lblModeTitle.Text = "合体模式 · P1 走位 + P2 瞄射";
                    _lblModeTitle.ForeColor = EmeraldAccent;
                    _lblModeSub.Text = "左手 WASD/跳冲 控科迪 · 右手鼠标瞄射 控小梅（Tab 互换）";
                    break;
                case ControlMode.CombinedP2MoveP1Aim:
                    nextDotColor = EmeraldAccent;
                    _lblModeTitle.Text = "合体模式 · P2 走位 + P1 瞄射";
                    _lblModeTitle.ForeColor = EmeraldAccent;
                    _lblModeSub.Text = "左手 WASD/跳冲 控小梅 · 右手鼠标瞄射 控科迪（Tab 互换）";
                    break;
                case ControlMode.MirrorSyncBoth:
                    nextDotColor = RoseAccent;
                    _lblModeTitle.Text = "左右镜像同步";
                    _lblModeTitle.ForeColor = RoseAccent;
                    _lblModeSub.Text = "A/D 与水平视角反向同步驱动双角色（F4 / Tab 退出）";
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

        bool isCombined = snap.Mode is ControlMode.CombinedP1MoveP2Aim or ControlMode.CombinedP2MoveP1Aim;
        bool hasAnyLockOrMacro = snap.Player1Locks.HasAnyLock || snap.Player2Locks.HasAnyLock || snap.Macro.IsPlaying;

        _btnSwitchPlayer.Text = isCombined
            ? "互换左右手"
            : (snap.Mode == ControlMode.SinglePlayer2 ? "切回 P1 科迪" : "切到 P2 小梅");
        _btnSwitchPlayer.AccentColor = isCombined
            ? EmeraldAccent
            : (snap.Mode == ControlMode.SinglePlayer2 ? UiTheme.CodyBlue : UiTheme.MayOrange);

        _btnCombined.IsActive = isCombined;
        _btnPackCombined.IsActive = isCombined;
        _btnPackFollow.IsActive = snap.DelayedFollowEnabled;
        _btnSyncMode.IsActive = snap.Mode == ControlMode.SyncBoth;
        _btnPackMirror.IsActive = snap.Mode == ControlMode.MirrorSyncBoth;
        _btnClearLocks.IsActive = hasAnyLockOrMacro;
        _btnClearLocks.Text = hasAnyLockOrMacro ? "清空 (进行中)" : "全部清空";

        var (p1Active, p1Badge, p2Active, p2Badge) = ResolvePreviewBadges(snap);
        _p1Preview.UpdateTelemetry(p1Active, p1Badge, snap.Player1State, snap.Player1Locks);
        _p2Preview.UpdateTelemetry(p2Active, p2Badge, snap.Player2State, snap.Player2Locks);

        // 宏录制/回放状态刷新
        _btnMacroRecord.IsActive = snap.Macro.IsRecording;
        _btnMacroPlayOnce.IsActive = snap.Macro.IsPlaying && !snap.Macro.IsLooping;
        _btnMacroPlayLoop.IsActive = snap.Macro.IsPlaying && snap.Macro.IsLooping;

        if (snap.Macro.IsRecording)
        {
            _pillMacroStatus.Text = $"录制中：{snap.Macro.RecordedDurationSeconds:F1}s（{snap.Macro.FrameCount} 帧），按 F6 停止";
            _pillMacroStatus.DotColor = UiTheme.DangerRed;
            _pillMacroStatus.ForeColor = UiTheme.DangerRed;
        }
        else if (snap.Macro.IsPlaying)
        {
            string who = snap.Macro.TargetSlot == PlayerSlot.Player1 ? "P1 科迪" : "P2 小梅";
            _pillMacroStatus.Text = $"{(snap.Macro.IsLooping ? "循环" : "单次")}回放 → {who}（{snap.Macro.RecordedDurationSeconds:F1}s，R 停）";
            _pillMacroStatus.DotColor = UiTheme.CodyBlue;
            _pillMacroStatus.ForeColor = UiTheme.CodyBlue;
        }
        else if (snap.Macro.FrameCount > 0)
        {
            _pillMacroStatus.Text = $"已录好：{snap.Macro.RecordedDurationSeconds:F1}s（切人后按 F7 单次 / F8 循环）";
            _pillMacroStatus.DotColor = UiTheme.SuccessGreen;
            _pillMacroStatus.ForeColor = UiTheme.TextPrimary;
        }
        else
        {
            _pillMacroStatus.Text = "尚未录制（按 F6 录制当前角色，最长 30s）";
            _pillMacroStatus.DotColor = UiTheme.TextMuted;
            _pillMacroStatus.ForeColor = UiTheme.TextSecondary;
        }

        if (_hudForm.Visible)
            _hudForm.UpdateTelemetry(snap, _settings.ShowHudKeyHints);

        string diag = _interceptor.LastDiagnostic;
        if (!string.IsNullOrEmpty(diag) && diag != "等待输入事件..." && _lblLastNotice.Text != diag)
            _lblLastNotice.Text = diag;
    }

    private static (bool P1Active, string P1Badge, bool P2Active, string P2Badge) ResolvePreviewBadges(RouterTelemetrySnapshot snap)
    {
        if (!snap.IsCapturing)
            return (false, "待命", false, "待命");

        return snap.Mode switch
        {
            ControlMode.SinglePlayer1 => (true, "操控中", snap.DelayedFollowEnabled, snap.DelayedFollowEnabled ? "自动跟跑" : "待命"),
            ControlMode.SinglePlayer2 => (snap.DelayedFollowEnabled, snap.DelayedFollowEnabled ? "自动跟跑" : "待命", true, "操控中"),
            ControlMode.CombinedP1MoveP2Aim => (true, "左手走位", true, "右手瞄射"),
            ControlMode.CombinedP2MoveP1Aim => (true, "右手瞄射", true, "左手走位"),
            ControlMode.MirrorSyncBoth => (true, "镜像同步", true, "镜像反向"),
            _ => (true, "双人同步", true, "双人同步")
        };
    }
}
