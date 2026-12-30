using ItTakesOneController.Config;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 主控面板（Fluent 暗色高 DPI 现代版式 · 零冗余 · 零截断 · 五标签页清晰分栏）。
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
    private TableLayoutPanel _singleActionGrid = null!;
    private TableLayoutPanel _dualActionGrid = null!;
    private TableLayoutPanel _remoteActionGrid = null!;
    private ModernButton _btnSwitchPlayer = null!;
    private ModernButton _btnFollowMode = null!;
    private ModernButton _btnSyncMode = null!;
    private ModernButton _btnClearLocks = null!;
    private StickPreviewControl _p1Preview = null!;
    private StickPreviewControl _p2Preview = null!;
    private Label _lblMonitorTip = null!;
    private ModernButton _btnMonitorJump = null!;

    // 页 2：本机双键（原生分屏双键鼠）
    private ModernToggleRow _tglDualKbmMode = null!;
    private ModernButton _btnDualPair = null!;
    private ModernButton _btnDualSwapKbd = null!;
    private ModernButton _btnDualSwapMouse = null!;
    private ModernButton _btnDualSwap = null!;
    private ModernButton _btnDualReset = null!;
    private DualDeviceRow _rowP1Kbd = null!;
    private DualDeviceRow _rowP1Mouse = null!;
    private DualDeviceRow _rowP2Kbd = null!;
    private DualDeviceRow _rowP2Mouse = null!;
    private DualSlotPreviewBar _previewP1 = null!;
    private DualSlotPreviewBar _previewP2 = null!;
    private ModernSliderRow _sldDualP1Sens = null!;
    private ModernSliderRow _sldDualP2Sens = null!;
    private Label _lblDualStatus = null!;
    private Label _lblDualIsolationHint = null!;

    // 页 3：远程串流（本地手柄 #1 + 远端原生键鼠）
    private ModernToggleRow _tglRemoteCoopMode = null!;
    private RemoteFlowHeroCard _remoteLocalHero = null!;
    private RemoteFlowHeroCard _remoteGuestHero = null!;
    private DualSlotPreviewBar _remoteLocalPreview = null!;
    private RemoteTraitChipBar _remoteGuestTraits = null!;
    private ModernToggleRow _tglRemoteSinglePad = null!;
    private ModernSliderRow _sldRemoteSens = null!;
    private Label _lblRemoteDiagMain = null!;

    // 页 3：手感设置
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

    // 页 5：键位设置（可视化自定义改键 + 一键恢复默认）
    private Label _lblKeyBindHint = null!;
    private ModernButton _btnResetKeyBindings = null!;
    private InteractiveKeyMapCard _cardKeyMoveMouse = null!;
    private InteractiveKeyMapCard _cardKeyActions = null!;
    private InteractiveKeyMapCard _cardKeyExtra = null!;
    private BindableAction? _recordingKeyAction;
    private int _keyExtraTabIndex; // 0=热键, 1=副手
    private string? _keyBindFeedbackText;
    private Color _keyBindFeedbackColor = UiTheme.TextSecondary;

    // 底部状态栏
    private Label _lblLastNotice = null!;
    private Color _currentModeDotColor = UiTheme.SuccessGreen;
    private DualBindingSnapshot? _latestDualBinding;
    private int _lastDriverPadCount = -1;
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
        {
            _interceptor.ProcessRawInputMessage(m.LParam);
        }
        else if (m.Msg == NativeMethods.WM_INPUT_DEVICE_CHANGE)
        {
            _interceptor.ProcessRawDeviceChangeMessage(m.WParam, m.LParam);
        }

        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_interceptor.IsCapturingRebind)
            return true;

        if (_interceptor.HandleOwnWindowHotkeyFallback(keyData))
            return true;

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (_recordingKeyAction.HasValue)
            CancelKeyRebind(silent: true);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _interceptor.Binder.WriteToSettings(_settings);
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
            UpdateDriverPill(_gamepadManager.ActiveGamepadCount);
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

        _latestDualBinding = _interceptor.Binder.GetSnapshot();
        _hudForm.PositionAtTopCenter(_settings.HudX, _settings.HudY);
        if (_settings.ShowHudOverlay)
            _hudForm.Show();

        _uiTimer.Interval = 33;
        _uiTimer.Tick += (_, _) => RefreshUi();
        _uiTimer.Start();
        RefreshUi();
    }

    private void UpdateDriverPill(int activePadCount)
    {
        if (!_gamepadManager.IsConnected) return;
        if (_lastDriverPadCount == activePadCount) return;

        _lastDriverPadCount = activePadCount;
        _pillDriver.Text = activePadCount == 1 ? "单柄在线" : "双柄在线";
        _pillDriver.DotColor = UiTheme.SuccessGreen;
        _pillDriver.ForeColor = UiTheme.SuccessGreen;
        _pillDriver.PillBg = UiTheme.WithAlpha(UiTheme.SuccessGreen, 24);
        _pillDriver.PillBorder = UiTheme.WithAlpha(UiTheme.SuccessGreen, 85);
        _toolTip.SetToolTip(_pillDriver, _gamepadManager.StatusText);
    }

    private void BindEvents()
    {
        _interceptor.ShouldIgnorePairingMouseClick = () =>
        {
            if (!_interceptor.Binder.IsPairing || IsDisposed || !_btnDualPair.Visible)
                return false;
            var screenRect = _btnDualPair.RectangleToScreen(_btnDualPair.ClientRectangle);
            return screenRect.Contains(Cursor.Position);
        };

        _interceptor.ShouldAcceptRebindLeftClick = () =>
        {
            if (!_recordingKeyAction.HasValue || IsDisposed) return false;
            var pos = Cursor.Position;
            return _cardKeyMoveMouse.IsScreenPointOverRecordingKeycap(pos)
                || _cardKeyActions.IsScreenPointOverRecordingKeycap(pos)
                || _cardKeyExtra.IsScreenPointOverRecordingKeycap(pos);
        };

        _interceptor.RebindInputCaptured += bind =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => HandleCapturedRebindInput(bind));
        };

        _interceptor.RebindCancelled += () =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => CancelKeyRebind(silent: false));
        };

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

        _interceptor.DualBindingChanged += snap =>
        {
            _latestDualBinding = snap;
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() => ApplyDualBindingSnapshot(snap));
        };

        _interceptor.PairingFeedbackReceived += fb =>
        {
            if (fb.Accepted)
            {
                _interceptor.Binder.WriteToSettings(_settings);
                _settings.Save();
            }

            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] {fb.Message}";
                if (_latestDualBinding is not null)
                    ApplyDualBindingSnapshot(_latestDualBinding);
            });
        };
    }

    private void InitializeLayout()
    {
        Text = "双人成行 · 双柄键鼠切控器";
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
            BuildDualKbmPage(),
            BuildRemoteCoopPage(),
            BuildSettingsPage(),
            BuildKeyBindingsPage()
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
        _btnToggleCapture.Click += (_, _) =>
        {
            if (_interceptor.Binder.IsPairing)
                _interceptor.CancelDualPairing();
            _router.ToggleCapturing();
        };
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
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(510)));
        strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        strip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _tabBar = new SegmentedTabBar
        {
            Dock = DockStyle.Fill,
            Tabs = ["双柄监控", "本机双键", "远程串流", "手感设置", "键位设置"]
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
            Text = "自由鼠标",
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
        if (_recordingKeyAction.HasValue && index != 4)
            CancelKeyRebind(silent: true);

        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visible = i == index;

        UpdatePreviewFlags();
    }

    private void UpdatePreviewFlags()
    {
        _interceptor.IsDualPreviewEnabled = _tabBar.SelectedIndex == 1 && _router.IsDualKbmMode;
        _interceptor.IsRemotePreviewEnabled = _tabBar.SelectedIndex == 2 && _router.IsRemoteCoopMode;
        if (!_interceptor.IsDualPreviewEnabled && !_interceptor.IsRemotePreviewEnabled)
            _interceptor.ClearPreviewState();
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(52))); // 核心模式按钮条
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 双虚拟手柄大卡片
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(52))); // 简洁提示 + 跳转
        page.Controls.Add(grid);

        var actionHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            Margin = new Padding(0, 0, 0, S(8))
        };

        // 1A. 单人模式 4 按钮条
        _singleActionGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 4,
            RowCount = 1
        };
        for (int i = 0; i < 4; i++)
            _singleActionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        _singleActionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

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

        _singleActionGrid.Controls.Add(_btnSwitchPlayer, 0, 0);
        _singleActionGrid.Controls.Add(_btnFollowMode, 1, 0);
        _singleActionGrid.Controls.Add(_btnSyncMode, 2, 0);
        _singleActionGrid.Controls.Add(_btnClearLocks, 3, 0);

        // 1B. 本机双键鼠 3 按钮条
        _dualActionGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 3,
            RowCount = 1,
            Visible = false
        };
        for (int i = 0; i < 3; i++)
            _dualActionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        _dualActionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var btnGoPair = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "设备配对",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = FollowCyan,
            Margin = new Padding(0, 0, S(6), 0)
        };
        btnGoPair.Click += (_, _) => _tabBar.SelectedIndex = 1;
        _toolTip.SetToolTip(btnGoPair, "前往「本机双键」页识别或单独互换键盘/鼠标");

        var btnSwapDual = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "整组互换",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.SyncPurple,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        btnSwapDual.Click += (_, _) => SwapDualPlayersAndSave();
        _toolTip.SetToolTip(btnSwapDual, "整组互换 P1 与 P2 的键盘和鼠标绑定（单独互换键盘或鼠标请到「本机双键」页）");

        var btnBackSoloFromDual = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "切回单人",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            Margin = new Padding(S(6), 0, 0, 0)
        };
        btnBackSoloFromDual.Click += (_, _) => SwitchOperatingMode(OperatingMode.SinglePlayerSwitch);
        _toolTip.SetToolTip(btnBackSoloFromDual, "立即归零双柄并切回原有单人双柄切控模式");

        _dualActionGrid.Controls.Add(btnGoPair, 0, 0);
        _dualActionGrid.Controls.Add(btnSwapDual, 1, 0);
        _dualActionGrid.Controls.Add(btnBackSoloFromDual, 2, 0);

        // 1C. 远程串流同乐 3 按钮条
        _remoteActionGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 3,
            RowCount = 1,
            Visible = false
        };
        for (int i = 0; i < 3; i++)
            _remoteActionGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333f));
        _remoteActionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var btnGoRemote = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "远程配置",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.SuccessGreen,
            Margin = new Padding(0, 0, S(6), 0)
        };
        btnGoRemote.Click += (_, _) => _tabBar.SelectedIndex = 2;
        _toolTip.SetToolTip(btnGoRemote, "前往「远程串流」页查看通道自检与调整灵敏度");

        var btnSwitchToLocalDual = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "本机双键",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = FollowCyan,
            Margin = new Padding(S(4), 0, S(4), 0)
        };
        btnSwitchToLocalDual.Click += (_, _) => SwitchOperatingMode(OperatingMode.DualKbm);
        _toolTip.SetToolTip(btnSwitchToLocalDual, "切换至本机两套物理键鼠模式（如串流使用虚拟 HID 驱动时改用此模式）");

        var btnBackSoloFromRemote = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "切回单人",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            Margin = new Padding(S(6), 0, 0, 0)
        };
        btnBackSoloFromRemote.Click += (_, _) => SwitchOperatingMode(OperatingMode.SinglePlayerSwitch);
        _toolTip.SetToolTip(btnBackSoloFromRemote, "恢复双虚拟手柄并切回原有单人双柄切控模式");

        _remoteActionGrid.Controls.Add(btnGoRemote, 0, 0);
        _remoteActionGrid.Controls.Add(btnSwitchToLocalDual, 1, 0);
        _remoteActionGrid.Controls.Add(btnBackSoloFromRemote, 2, 0);

        actionHost.Controls.Add(_singleActionGrid);
        actionHost.Controls.Add(_dualActionGrid);
        actionHost.Controls.Add(_remoteActionGrid);
        grid.Controls.Add(actionHost, 0, 0);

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

        _btnMonitorJump = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "键位设置 →",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold),
            Margin = new Padding(S(6), S(2), 0, S(2))
        };
        _btnMonitorJump.Click += (_, _) => _tabBar.SelectedIndex = _router.OperatingMode switch
        {
            OperatingMode.DualKbm => 1,
            OperatingMode.RemoteCoop => 2,
            _ => 4
        };

        tipGrid.Controls.Add(_lblMonitorTip, 0, 0);
        tipGrid.Controls.Add(_btnMonitorJump, 1, 0);
        tipCard.Controls.Add(tipGrid);
        grid.Controls.Add(tipCard, 0, 2);

        return page;
    }

    // ==================== 页 2：本机双键（原版舒展单行顶栏布局） ====================
    private Panel BuildDualKbmPage()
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(60)));  // 1. 模式开关 + 5 个操作按钮
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));     // 2. 左右对称 P1 / P2 设备与灵敏度卡片
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(64)));  // 3. 配对引导 / 诊断提示条
        page.Controls.Add(grid);

        // 顶部模式切换与快捷操作卡（100% 保持原版清爽单行比例）
        var topCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Margin = new Padding(0, 0, 0, S(8)),
            Padding = UiTheme.ScalePadding(this, 12, 6, 12, 6)
        };
        var topGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 2,
            RowCount = 1
        };
        topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(446)));
        topGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _tglDualKbmMode = new ModernToggleRow
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            Title = "双人双键鼠模式",
            Subtitle = "原生分屏 · 同键位独立控双柄",
            OnColor = FollowCyan
        };
        _tglDualKbmMode.CheckedChanged += (_, _) =>
        {
            if (_loadingSettings) return;
            SwitchOperatingMode(_tglDualKbmMode.Checked ? OperatingMode.DualKbm : OperatingMode.SinglePlayerSwitch);
        };
        _toolTip.SetToolTip(_tglDualKbmMode, "开启后停用单人切换/跟随/锁键/侧键（与远程串流互斥）；关闭立即归零双柄并恢复单人切控模式");

        var btnStrip = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 5,
            RowCount = 1,
            Padding = new Padding(S(8), S(4), 0, S(4))
        };
        for (int i = 0; i < 5; i++)
            btnStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        btnStrip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _btnDualPair = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "开始配对",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = FollowCyan,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold),
            Margin = new Padding(0, 0, S(4), 0)
        };
        _btnDualPair.Click += (_, _) =>
        {
            if (_interceptor.Binder.IsPairing)
            {
                _interceptor.CancelDualPairing();
                return;
            }

            if (!_router.IsDualKbmMode)
                SwitchOperatingMode(OperatingMode.DualKbm);

            _interceptor.StartFullDualPairing();
        };
        _toolTip.SetToolTip(_btnDualPair, "依次引导识别 P1 键盘(W) → P1 鼠标(左击) → P2 键盘(W) → P2 鼠标(左击)，配对期间不向手柄发动作");

        _btnDualSwapKbd = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "互换键盘",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.CodyBlue,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold),
            Margin = new Padding(S(2), 0, S(2), 0)
        };
        _btnDualSwapKbd.Click += (_, _) => SwapDualKeyboardsAndSave();
        _toolTip.SetToolTip(_btnDualSwapKbd, "仅互换 P1 与 P2 的键盘绑定，两只鼠标归属保持不变");

        _btnDualSwapMouse = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "互换鼠标",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.MayOrange,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold),
            Margin = new Padding(S(2), 0, S(2), 0)
        };
        _btnDualSwapMouse.Click += (_, _) => SwapDualMiceAndSave();
        _toolTip.SetToolTip(_btnDualSwapMouse, "仅互换 P1 与 P2 的鼠标绑定，两把键盘归属保持不变");

        _btnDualSwap = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "整组互换",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.SyncPurple,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold),
            Margin = new Padding(S(2), 0, S(2), 0)
        };
        _btnDualSwap.Click += (_, _) => SwapDualPlayersAndSave();
        _toolTip.SetToolTip(_btnDualSwap, "同时整组互换 P1 与 P2 的键盘和鼠标绑定");

        _btnDualReset = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "清空绑定",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.AmberWarn,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold),
            Margin = new Padding(S(4), 0, 0, 0)
        };
        _btnDualReset.Click += (_, _) =>
        {
            _interceptor.ClearDualBindings(_settings);
            _settings.Save();
            _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] 已清空双人四设备绑定。";
        };
        _toolTip.SetToolTip(_btnDualReset, "清除当前四台设备绑定以便重新识别");

        btnStrip.Controls.Add(_btnDualPair, 0, 0);
        btnStrip.Controls.Add(_btnDualSwapKbd, 1, 0);
        btnStrip.Controls.Add(_btnDualSwapMouse, 2, 0);
        btnStrip.Controls.Add(_btnDualSwap, 3, 0);
        btnStrip.Controls.Add(_btnDualReset, 4, 0);

        topGrid.Controls.Add(_tglDualKbmMode, 0, 0);
        topGrid.Controls.Add(btnStrip, 1, 0);
        topCard.Controls.Add(topGrid);
        grid.Controls.Add(topCard, 0, 0);

        var pairGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, S(8))
        };
        pairGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pairGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pairGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var p1Card = BuildDualPlayerCard(
            "P1 键鼠组 · 手柄 #1",
            UiTheme.CodyBlue,
            DualBindingSlot.P1Keyboard,
            DualBindingSlot.P1Mouse,
            out _rowP1Kbd,
            out _rowP1Mouse,
            out _previewP1,
            out _sldDualP1Sens);
        p1Card.Margin = new Padding(0, 0, S(7), 0);

        var p2Card = BuildDualPlayerCard(
            "P2 键鼠组 · 手柄 #2",
            UiTheme.MayOrange,
            DualBindingSlot.P2Keyboard,
            DualBindingSlot.P2Mouse,
            out _rowP2Kbd,
            out _rowP2Mouse,
            out _previewP2,
            out _sldDualP2Sens);
        p2Card.Margin = new Padding(S(7), 0, 0, 0);

        pairGrid.Controls.Add(p1Card, 0, 0);
        pairGrid.Controls.Add(p2Card, 1, 0);
        grid.Controls.Add(pairGrid, 0, 1);

        var statusCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Padding = UiTheme.ScalePadding(this, 14, 7, 14, 7)
        };
        var statusStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 2
        };
        statusStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusStack.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        statusStack.RowStyles.Add(new RowStyle(SizeType.Percent, 44));

        _lblDualStatus = new Label
        {
            Dock = DockStyle.Fill,
            Text = "点击「开始配对」，依次完成 P1 键盘(W) → P1 鼠标(左击) → P2 键盘(W) → P2 鼠标(左击)",
            Font = new Font(UiTheme.FontFamilyName, 8.7f, FontStyle.Bold),
            ForeColor = UiTheme.TextPrimary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        _lblDualIsolationHint = new Label
        {
            Dock = DockStyle.Fill,
            Text = "输入隔离：双鼠标已由底层钩子阻断传统消息；无过滤驱动下原始键盘透传以保留设备区分（远程开黑建议用「远程串流」）。",
            Font = new Font(UiTheme.FontFamilyName, 7.9f),
            ForeColor = UiTheme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        _toolTip.SetToolTip(
            _lblDualIsolationHint,
            "本机免驱动双键鼠模式下，鼠标移动/点击由底层钩子阻断，键盘按键透传给 Raw Input 区分设备；\n" +
            "若你是远程串流（SendInput 注入）双人联机，切换到「远程串流」标签页即可免驱动实现键盘+鼠标双向 0 串扰。");

        statusStack.Controls.Add(_lblDualStatus, 0, 0);
        statusStack.Controls.Add(_lblDualIsolationHint, 0, 1);
        statusCard.Controls.Add(statusStack);
        grid.Controls.Add(statusCard, 0, 2);

        return page;
    }

    // ==================== 页 3：远程串流（本地手柄 #1 + 远端原生键鼠） ====================
    private Panel BuildRemoteCoopPage()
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(60)));  // 1. 远程串流总开关（与本机双键顶栏等高）
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));     // 2. 左右完全对称图形化通道卡片
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(50)));  // 3. 底部极简单行提示 + 键位攻略跳转
        page.Controls.Add(grid);

        var topCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Margin = new Padding(0, 0, 0, S(8)),
            Padding = UiTheme.ScalePadding(this, 14, 6, 14, 6)
        };
        _tglRemoteCoopMode = new ModernToggleRow
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            Title = "远程串流同乐模式",
            Subtitle = "本地物理键鼠 → 手柄 #1 · 远端 SendInput 直通原生键鼠（免驱动零串扰）",
            OnColor = UiTheme.SuccessGreen
        };
        _tglRemoteCoopMode.CheckedChanged += (_, _) =>
        {
            if (_loadingSettings) return;
            SwitchOperatingMode(_tglRemoteCoopMode.Checked ? OperatingMode.RemoteCoop : OperatingMode.SinglePlayerSwitch);
        };
        _toolTip.SetToolTip(_tglRemoteCoopMode, "开启后自动停用单人切控与本机双键鼠模式；关闭即恢复默认单人模式并自动恢复双虚拟手柄");
        topCard.Controls.Add(_tglRemoteCoopMode);
        grid.Controls.Add(topCard, 0, 0);

        var cardsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CanvasBg,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, S(8))
        };
        cardsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cardsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cardsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 左卡：本地房主（物理键鼠 → 虚拟手柄 #1）
        var hostCard = CreateSectionCard("本地房主 · 手柄 #1", UiTheme.CodyBlue);
        hostCard.Margin = new Padding(0, 0, S(7), 0);
        hostCard.Padding = UiTheme.ScalePadding(this, 14, 46, 14, 12);

        var hostBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 3
        };
        hostBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hostBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        hostBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(46)));
        hostBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(64)));

        _remoteLocalHero = new RemoteFlowHeroCard
        {
            Dock = DockStyle.Fill,
            LeftIcon = RemoteNodeIcon.LocalKbm,
            RightIcon = RemoteNodeIcon.Gamepad,
            LeftLabel = "本地键鼠",
            RightLabel = "手柄 #1",
            AccentColor = UiTheme.CodyBlue,
            Margin = new Padding(0, 0, 0, S(8))
        };
        _remoteLocalHero.UpdateStatus("未开启", isEnabled: false, isLive: false);
        _toolTip.SetToolTip(_remoteLocalHero, "接管后拦截本地物理键盘与点击映射为虚拟手柄 #1，鼠标走 Raw Input 读相对位移，不调用 SetCursorPos 拉光标");

        _remoteLocalPreview = new DualSlotPreviewBar
        {
            Dock = DockStyle.Fill,
            AccentColor = UiTheme.CodyBlue,
            Margin = new Padding(0, S(2), 0, S(6))
        };

        _sldRemoteSens = MakeSlider("视角灵敏度", "鼠标转右摇杆速度", 20, 350, 115, v => $"{v / 100.0:F2}");
        _sldRemoteSens.AccentColor = UiTheme.CodyBlue;

        hostBody.Controls.Add(_remoteLocalHero, 0, 0);
        hostBody.Controls.Add(_remoteLocalPreview, 0, 1);
        hostBody.Controls.Add(_sldRemoteSens, 0, 2);
        hostCard.Controls.Add(hostBody);

        // 右卡：远端好友（远程串流 → 原生键鼠）
        var guestCard = CreateSectionCard("远端好友 · 原生键鼠", UiTheme.SuccessGreen);
        guestCard.Margin = new Padding(S(7), 0, 0, 0);
        guestCard.Padding = UiTheme.ScalePadding(this, 14, 46, 14, 12);

        var guestBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 3
        };
        guestBody.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        guestBody.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        guestBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(46)));
        guestBody.RowStyles.Add(new RowStyle(SizeType.Absolute, S(64)));

        _remoteGuestHero = new RemoteFlowHeroCard
        {
            Dock = DockStyle.Fill,
            LeftIcon = RemoteNodeIcon.RemoteStream,
            RightIcon = RemoteNodeIcon.NativeKbm,
            LeftLabel = "远端串流",
            RightLabel = "原生键鼠",
            AccentColor = UiTheme.SuccessGreen,
            Margin = new Padding(0, 0, 0, S(8))
        };
        _remoteGuestHero.UpdateStatus("未开启", isEnabled: false, isLive: false);
        _toolTip.SetToolTip(_remoteGuestHero, "自动放行 ToDesk / Parsec / Moonlight / RustDesk 等带 SendInput 注入标志的远端键鼠，直达游戏原生键鼠角色");

        _remoteGuestTraits = new RemoteTraitChipBar
        {
            Dock = DockStyle.Fill,
            Caption = "通道特性",
            AccentColor = UiTheme.SuccessGreen,
            Margin = new Padding(0, S(2), 0, S(6))
        };
        _remoteGuestTraits.UpdateState(enabled: false, sendInputLive: false);
        _toolTip.SetToolTip(_remoteGuestTraits, "SendInput：自动直通远端注入事件\n不抢光标：本地不调用 SetCursorPos\n选键盘图标：好友用键盘选角，房主按 F12 用手柄 #1 选角");

        var singlePadHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            Padding = new Padding(0, S(8), 0, S(6))
        };
        _tglRemoteSinglePad = MakeToggle("仅启用 1 只虚拟手柄", "隐藏手柄 #2，选角更清爽", topDivider: false);
        _tglRemoteSinglePad.OnColor = UiTheme.SuccessGreen;
        _toolTip.SetToolTip(_tglRemoteSinglePad, "推荐开启：开启远程串流时暂断开手柄 #2，选角只显示 1 手柄 + 1 键鼠；切回其他模式自动恢复双柄");
        singlePadHost.Controls.Add(_tglRemoteSinglePad);

        guestBody.Controls.Add(_remoteGuestHero, 0, 0);
        guestBody.Controls.Add(_remoteGuestTraits, 0, 1);
        guestBody.Controls.Add(singlePadHost, 0, 2);
        guestCard.Controls.Add(guestBody);

        cardsGrid.Controls.Add(hostCard, 0, 0);
        cardsGrid.Controls.Add(guestCard, 1, 0);
        grid.Controls.Add(cardsGrid, 0, 1);

        // 底部极简单行提示栏 + 键位攻略入口
        var diagCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Padding = UiTheme.ScalePadding(this, 16, 8, 12, 8)
        };
        var diagGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 2,
            RowCount = 1
        };
        diagGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diagGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(112)));
        diagGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblRemoteDiagMain = new Label
        {
            Dock = DockStyle.Fill,
            Text = "打开上方开关即可启用；支持 ToDesk / Parsec / Moonlight 等串流。",
            Font = new Font(UiTheme.FontFamilyName, 8.6f),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        _toolTip.SetToolTip(_lblRemoteDiagMain, "通道自检：请好友动一下键鼠，右侧「远端好友」卡片亮起即走 SendInput；若点亮左侧「本地房主」说明串流走虚拟 HID，请改切「本机双键」配对。");

        var btnRemoteGuide = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "键位设置 →",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.SuccessGreen,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold),
            Margin = new Padding(S(6), S(2), 0, S(2))
        };
        btnRemoteGuide.Click += (_, _) => _tabBar.SelectedIndex = 4;

        diagGrid.Controls.Add(_lblRemoteDiagMain, 0, 0);
        diagGrid.Controls.Add(btnRemoteGuide, 1, 0);
        diagCard.Controls.Add(diagGrid);
        grid.Controls.Add(diagCard, 0, 2);

        return page;
    }

    private void SyncCoopToggleStates()
    {
        OperatingMode cur = _router.OperatingMode;
        bool prevLoading = _loadingSettings;
        _loadingSettings = true;
        try
        {
            _tglDualKbmMode.Checked = cur == OperatingMode.DualKbm;
            _tglRemoteCoopMode.Checked = cur == OperatingMode.RemoteCoop;
        }
        finally
        {
            _loadingSettings = prevLoading;
        }

        if (cur != OperatingMode.DualKbm)
        {
            _previewP1.UpdateActivity(MoveDirections.None, GamepadButtons.None, false);
            _previewP2.UpdateActivity(MoveDirections.None, GamepadButtons.None, false);
            if (_latestDualBinding is not null)
                ApplyDualBindingSnapshot(_latestDualBinding);
        }

        if (cur != OperatingMode.RemoteCoop)
        {
            ResetRemoteIdlePreviews();
        }

        UpdatePreviewFlags();
    }

    private void ResetRemoteIdlePreviews()
    {
        _remoteLocalPreview.UpdateActivity(MoveDirections.None, GamepadButtons.None, false);
        _remoteLocalHero.UpdateStatus("未开启", isEnabled: false, isLive: false);
        _remoteGuestHero.UpdateStatus("未开启", isEnabled: false, isLive: false);
        _remoteGuestTraits.UpdateState(enabled: false, sendInputLive: false);
        _lblRemoteDiagMain.Text = "打开上方开关即可启用；支持 ToDesk / Parsec / Moonlight 等串流。";
        _lblRemoteDiagMain.ForeColor = UiTheme.TextSecondary;
    }

    private RoundedCard BuildDualPlayerCard(
        string title,
        Color accent,
        DualBindingSlot kbdSlot,
        DualBindingSlot mouseSlot,
        out DualDeviceRow kbdRow,
        out DualDeviceRow mouseRow,
        out DualSlotPreviewBar previewBar,
        out ModernSliderRow sensSlider)
    {
        var card = new RoundedCard
        {
            Dock = DockStyle.Fill,
            FillColor = UiTheme.CardBg,
            BorderColor = UiTheme.BorderSubtle,
            CornerRadius = 12f,
            HeaderTitle = title,
            HeaderAccent = accent,
            ShowHeaderDivider = true,
            Padding = UiTheme.ScalePadding(this, 14, 46, 14, 10)
        };

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 1,
            RowCount = 4
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, S(54)));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, S(54)));
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, S(42)));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        kbdRow = new DualDeviceRow
        {
            Dock = DockStyle.Fill,
            KindLabel = "键盘",
            AccentColor = accent,
            Margin = new Padding(0, 0, 0, S(4))
        };
        kbdRow.RebindClicked += (_, _) =>
        {
            if (!_router.IsDualKbmMode) SwitchOperatingMode(OperatingMode.DualKbm);
            _interceptor.StartSingleDualPairing(kbdSlot);
        };
        _toolTip.SetToolTip(kbdRow, "按物理设备稳定标识（序列号/USB口）绑定，不按枚举顺序恢复");

        mouseRow = new DualDeviceRow
        {
            Dock = DockStyle.Fill,
            KindLabel = "鼠标",
            AccentColor = accent,
            Margin = new Padding(0, 0, 0, S(4))
        };
        mouseRow.RebindClicked += (_, _) =>
        {
            if (!_router.IsDualKbmMode) SwitchOperatingMode(OperatingMode.DualKbm);
            _interceptor.StartSingleDualPairing(mouseSlot);
        };
        _toolTip.SetToolTip(mouseRow, "按物理鼠标分别累计相对位移与按键，独立控制该槽位右摇杆与扳机");

        previewBar = new DualSlotPreviewBar
        {
            Dock = DockStyle.Fill,
            AccentColor = accent,
            Margin = new Padding(0, S(2), 0, S(2))
        };
        _toolTip.SetToolTip(previewBar, "仅在本页前台实时显示绑定设备的映射活动状态，不保存原始键入内容");

        string slotTag = kbdSlot == DualBindingSlot.P1Keyboard ? "P1" : "P2";
        sensSlider = MakeSlider($"{slotTag} 视角灵敏度", "该玩家独立转头速度", 20, 350, 115, v => $"{v / 100.0:F2}");
        sensSlider.AccentColor = accent;

        body.Controls.Add(kbdRow, 0, 0);
        body.Controls.Add(mouseRow, 0, 1);
        body.Controls.Add(previewBar, 0, 2);
        body.Controls.Add(sensSlider, 0, 3);
        card.Controls.Add(body);
        return card;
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

        _sldSens = MakeSlider("视角灵敏度", "单人模式基础速度", 20, 350, 115, v => $"{v / 100.0:F2}");
        _sldAimMult = MakeSlider("瞄准倍率", "按住右键降敏（通用）", 20, 150, 65, v => $"{v / 100.0:F2}x");
        _sldDeadzone = MakeSlider("反死区补偿", "消除摇杆死区（通用）", 0, 35, 18, v => $"{v}%");
        _sldSmooth = MakeSlider("响应跟手度", "越高越跟手（通用）", 15, 90, 55, v => $"{v}%");
        _sldFollowDist = MakeSlider("贴身跟随距离", "单人闭环停靠距离", 80, 300, 120, v => $"{v / 100.0:F2}m");
        _sldFollowDist.AccentColor = FollowCyan;

        sensBody.Controls.Add(_sldSens, 0, 0);
        sensBody.Controls.Add(_sldAimMult, 0, 1);
        sensBody.Controls.Add(_sldDeadzone, 0, 2);
        sensBody.Controls.Add(_sldSmooth, 0, 3);
        sensBody.Controls.Add(_sldFollowDist, 0, 4);

        _tglInvertY = MakeToggle("反转鼠标视角 Y 轴", "", topDivider: true);
        _tglFollowAutoJump = MakeToggle("跟随自动跳障碍", "仅单人模式 · 遇高差自动跳");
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
        _tglAutoReleaseOnEsc = MakeToggle("Esc 自动释放鼠标", "打开游戏暂停菜单时自动释放");
        _tglHud = MakeToggle("顶部 HUD 浮窗", "置顶穿透状态条 · F10 开关");
        _tglHudKeyHints = MakeToggle("HUD 键位速查条", "浮窗底部显示手柄↔键盘对照");
        _tglSound = MakeToggle("切控轻提示音", "切人 / 跟随 / 锁键 / 同步反馈");
        _tglSecondary = MakeToggle("副手方向键微操", "仅单人模式 · 方向键控另一角");
        _tglSideButtons = MakeToggle("鼠标侧键快捷切人", "仅单人模式 · 侧键1瞬切/2锁切");
        _tglFollowCamera = MakeToggle("跟随自动转视角", "仅单人模式 · 副视角朝向领跑");
        _tglFollowCamera.OnColor = FollowCyan;
        _tglSummonTeammate = MakeToggle("允许 F3 一键拉队友", "仅单人模式 · 默认关闭纯只读");
        _tglSummonTeammate.OnColor = UiTheme.AmberWarn;
        _toolTip.SetToolTip(_tglSummonTeammate, "默认关闭以保持绝对纯只读；仅单人模式有效，双人同乐模式下完全停用内存读写");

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

    // ==================== 页 5：键位设置（可视化自定义改键 + 一键恢复默认） ====================
    private Panel BuildKeyBindingsPage()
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
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, S(54)));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(grid);

        // 顶部状态提示 + 一键恢复默认按钮
        var topCard = new RoundedCard
        {
            Dock = DockStyle.Fill,
            CornerRadius = 11f,
            Margin = new Padding(0, 0, 0, S(10)),
            Padding = UiTheme.ScalePadding(this, 16, 6, 12, 6)
        };
        var topGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.CardBg,
            ColumnCount = 2,
            RowCount = 1
        };
        topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(116)));
        topGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblKeyBindHint = new Label
        {
            Dock = DockStyle.Fill,
            Text = "点击任意键帽即可自定义改键（支持键盘与鼠标按键），重复键位自动互换。",
            Font = new Font(UiTheme.FontFamilyName, 8.7f, FontStyle.Bold),
            ForeColor = UiTheme.TextSecondary,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            BackColor = UiTheme.CardBg
        };
        _toolTip.SetToolTip(
            _lblKeyBindHint,
            "单人切控、本机双键、远程串流共用主控键位；\n录入期间按 Esc 可取消，按键盘键或鼠标右键/中键/侧键即生效，再次点击闪烁键帽可绑定为鼠标左键。");

        _btnResetKeyBindings = new ModernButton
        {
            Dock = DockStyle.Fill,
            Text = "恢复默认",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = UiTheme.AmberWarn,
            CornerRadius = 8f,
            Font = new Font(UiTheme.FontFamilyName, 8.5f, FontStyle.Bold),
            Margin = new Padding(S(8), S(2), 0, S(2))
        };
        _btnResetKeyBindings.Click += (_, _) => ResetKeyBindingsToDefault();
        _toolTip.SetToolTip(_btnResetKeyBindings, "一键将全部主控键位、切控热键与副手微操恢复为出厂默认映射");

        topGrid.Controls.Add(_lblKeyBindHint, 0, 0);
        topGrid.Controls.Add(_btnResetKeyBindings, 1, 0);
        topCard.Controls.Add(topGrid);
        grid.Controls.Add(topCard, 0, 0);

        // 三列对称交互式键位卡片（零滚动条、一屏完整改键）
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

        _cardKeyMoveMouse = new InteractiveKeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(6), 0) };
        _cardKeyActions = new InteractiveKeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(4), 0, S(4), 0) };
        _cardKeyExtra = new InteractiveKeyMapCard { Dock = DockStyle.Fill, Margin = new Padding(S(6), 0, 0, 0) };

        _cardKeyMoveMouse.ActionClicked += StartKeyRebind;
        _cardKeyActions.ActionClicked += StartKeyRebind;
        _cardKeyExtra.ActionClicked += StartKeyRebind;
        _cardKeyMoveMouse.BlankAreaClicked += () => { if (_recordingKeyAction.HasValue) CancelKeyRebind(silent: true); };
        _cardKeyActions.BlankAreaClicked += () => { if (_recordingKeyAction.HasValue) CancelKeyRebind(silent: true); };
        _cardKeyExtra.BlankAreaClicked += () => { if (_recordingKeyAction.HasValue) CancelKeyRebind(silent: true); };
        _lblKeyBindHint.MouseDown += (_, _) => { if (_recordingKeyAction.HasValue) CancelKeyRebind(silent: true); };
        _cardKeyExtra.HeaderTabChanged += tab =>
        {
            if (_recordingKeyAction.HasValue)
                CancelKeyRebind(silent: true);
            _keyExtraTabIndex = tab;
            RefreshKeyBindingsUi();
        };

        mapGrid.Controls.Add(_cardKeyMoveMouse, 0, 0);
        mapGrid.Controls.Add(_cardKeyActions, 1, 0);
        mapGrid.Controls.Add(_cardKeyExtra, 2, 0);

        RefreshKeyBindingsUi();
        return page;
    }

    private void StartKeyRebind(BindableAction action)
    {
        if (_interceptor.Binder.IsPairing)
            _interceptor.CancelDualPairing();

        _recordingKeyAction = action;
        _keyBindFeedbackText = null;
        _interceptor.StartRebindCapture();
        RefreshKeyBindingsUi();
    }

    private void CancelKeyRebind(bool silent)
    {
        _recordingKeyAction = null;
        _interceptor.CancelRebindCapture();
        if (!silent)
        {
            _keyBindFeedbackText = "已取消按键录入。";
            _keyBindFeedbackColor = UiTheme.TextSecondary;
        }
        RefreshKeyBindingsUi();
    }

    private void HandleCapturedRebindInput(InputBind bind)
    {
        if (!_recordingKeyAction.HasValue)
            return;

        BindableAction target = _recordingKeyAction.Value;
        bool ok = _settings.KeyBindings.TryApplyBinding(target, bind, out string msg, out _);
        if (!ok)
        {
            // 被系统键或类型不匹配拒绝时继续保持录入，方便用户直接按另一个合法键
            _keyBindFeedbackText = msg;
            _keyBindFeedbackColor = UiTheme.DangerRed;
            _interceptor.StartRebindCapture();
            RefreshKeyBindingsUi();
            return;
        }

        _recordingKeyAction = null;
        _settings.Save();
        _router.Settings = _settings;
        _router.ForceResetAll(msg);

        _keyBindFeedbackText = msg;
        _keyBindFeedbackColor = UiTheme.SuccessGreen;
        _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        SyncMonitorHotkeyHints();
        RefreshKeyBindingsUi();
    }

    private void ResetKeyBindingsToDefault()
    {
        if (_recordingKeyAction.HasValue)
            CancelKeyRebind(silent: true);

        _settings.KeyBindings.ResetToDefaults();
        _settings.Save();
        _router.Settings = _settings;
        _router.ForceResetAll("已恢复出厂默认键位映射");

        _keyBindFeedbackText = "已恢复默认键位映射（同步生效于全部模式与顶部 HUD）。";
        _keyBindFeedbackColor = UiTheme.SuccessGreen;
        _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] 已恢复默认键位映射。";
        SyncMonitorHotkeyHints();
        RefreshKeyBindingsUi();
    }

    private void SyncMonitorHotkeyHints()
    {
        var b = _settings.KeyBindings;
        _btnSwitchPlayer.HotkeyHint = b.SwitchPlayer.ToCompactName();
        _btnFollowMode.HotkeyHint = b.ToggleFollow.ToCompactName();
        _btnSyncMode.HotkeyHint = b.ToggleSync.ToCompactName();
        _btnClearLocks.HotkeyHint = b.ClearLocks.ToCompactName();
    }

    private KeyBindRowItem MakeBindRow(BindableAction action, string label)
    {
        var b = _settings.KeyBindings;
        return new KeyBindRowItem(
            action,
            label,
            b.Get(action).ToDisplayName(),
            b.IsCustomized(action),
            IsReadOnly: false);
    }

    private void RefreshKeyBindingsUi()
    {
        if (_cardKeyMoveMouse is null) return;

        int customCount = _settings.KeyBindings.CountCustomized();
        _btnResetKeyBindings.IsActive = customCount > 0;

        if (_recordingKeyAction.HasValue)
        {
            var meta = KeyBindingsConfig.GetMeta(_recordingKeyAction.Value);
            if (!string.IsNullOrEmpty(_keyBindFeedbackText))
            {
                _lblKeyBindHint.Text = _keyBindFeedbackText;
                _lblKeyBindHint.ForeColor = _keyBindFeedbackColor;
            }
            else
            {
                _lblKeyBindHint.Text = meta.AllowsMouse
                    ? $"正在录入「{meta.ShortLabel}」：请按新键盘键或鼠标键（再点闪烁键帽设为鼠标左键 · Esc 取消）"
                    : $"正在录入「{meta.ShortLabel}」：请按下新的键盘按键（Esc 取消）";
                _lblKeyBindHint.ForeColor = UiTheme.AmberText;
            }
        }
        else if (!string.IsNullOrEmpty(_keyBindFeedbackText))
        {
            _lblKeyBindHint.Text = _keyBindFeedbackText;
            _lblKeyBindHint.ForeColor = _keyBindFeedbackColor;
        }
        else if (customCount > 0)
        {
            _lblKeyBindHint.Text = $"已自定义 {customCount} 项键位（实时同步至全部模式与顶部 HUD），点击键帽可继续调整。";
            _lblKeyBindHint.ForeColor = FollowCyan;
        }
        else
        {
            _lblKeyBindHint.Text = "点击任意键帽即可自定义改键（支持键盘与鼠标按键），重复键位自动互换。";
            _lblKeyBindHint.ForeColor = UiTheme.TextSecondary;
        }

        _cardKeyMoveMouse.Configure(
            "移动 & 鼠标功能",
            UiTheme.CodyBlue,
            [
                MakeBindRow(BindableAction.MoveUp, "向上移动 (LS ↑)"),
                MakeBindRow(BindableAction.MoveDown, "向下移动 (LS ↓)"),
                MakeBindRow(BindableAction.MoveLeft, "向左移动 (LS ←)"),
                MakeBindRow(BindableAction.MoveRight, "向右移动 (LS →)"),
                MakeBindRow(BindableAction.RightTrigger, "章节主能力 (RT)"),
                MakeBindRow(BindableAction.LeftTrigger, "瞄准 / 副能力 (LT)"),
                MakeBindRow(BindableAction.RightThumb, "查找队友 (R3)"),
                MakeBindRow(BindableAction.LeftThumb, "快跑 (L3)"),
                MakeBindRow(BindableAction.Start, "暂停菜单 (Start)")
            ],
            _recordingKeyAction);

        _cardKeyActions.Configure(
            "主控动作键位",
            FollowCyan,
            [
                MakeBindRow(BindableAction.ButtonA, "跳跃 / 确认 (A)"),
                MakeBindRow(BindableAction.ButtonX, "冲刺 / 闪避 (X)"),
                MakeBindRow(BindableAction.ButtonB, "蹲砸 / 取消 (B)"),
                MakeBindRow(BindableAction.ButtonBAlt, "蹲砸备用 (B)"),
                MakeBindRow(BindableAction.ButtonY, "互动 / 机关 (Y)"),
                MakeBindRow(BindableAction.RightShoulder, "绳索抓钩 (RB)"),
                MakeBindRow(BindableAction.LeftShoulder, "辅助技能 (LB)"),
                new KeyBindRowItem(null, "视角 / 瞄准 (RS)", "移动鼠标", false, true),
                new KeyBindRowItem(null, "菜单确认 / 返回", "回车 / 退格", false, true)
            ],
            _recordingKeyAction);

        if (_keyExtraTabIndex == 0)
        {
            _cardKeyExtra.Configure(
                "单人热键",
                UiTheme.SyncPurple,
                [
                    MakeBindRow(BindableAction.SwitchPlayer, "瞬切角色"),
                    MakeBindRow(BindableAction.LockAndSwitch, "锁键并切人"),
                    MakeBindRow(BindableAction.ToggleSync, "双人同步"),
                    MakeBindRow(BindableAction.ClearLocks, "清空锁键"),
                    MakeBindRow(BindableAction.ToggleFollow, "贴身跟随"),
                    MakeBindRow(BindableAction.SummonTeammate, "一键拉队友"),
                    new KeyBindRowItem(null, "接管 / 暂停（固定）", "F12", false, true),
                    new KeyBindRowItem(null, "隐藏浮窗（固定）", "F10", false, true),
                    new KeyBindRowItem(null, "临时释放鼠标", "按住左 Alt", false, true)
                ],
                _recordingKeyAction,
                headerTabs: ["热键", "副手"],
                selectedHeaderTab: 0);
        }
        else
        {
            _cardKeyExtra.Configure(
                "副手微操",
                UiTheme.MayOrange,
                [
                    MakeBindRow(BindableAction.SecondaryMoveUp, "副手向上"),
                    MakeBindRow(BindableAction.SecondaryMoveDown, "副手向下"),
                    MakeBindRow(BindableAction.SecondaryMoveLeft, "副手向左"),
                    MakeBindRow(BindableAction.SecondaryMoveRight, "副手向右"),
                    MakeBindRow(BindableAction.SecondaryA, "副手跳跃 (A)"),
                    MakeBindRow(BindableAction.SecondaryX, "副手冲刺 (X)"),
                    MakeBindRow(BindableAction.SecondaryB, "副手蹲砸 (B)"),
                    MakeBindRow(BindableAction.SecondaryY, "副手互动 (Y)"),
                    MakeBindRow(BindableAction.SecondaryRB, "副手抓钩 (RB)"),
                    MakeBindRow(BindableAction.SecondaryRT, "副手主技 (RT)"),
                    MakeBindRow(BindableAction.SecondaryLT, "副手副技 (LT)")
                ],
                _recordingKeyAction,
                headerTabs: ["热键", "副手"],
                selectedHeaderTab: 1);
        }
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

    // ==================== 辅助构建与状态切换 ====================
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

    private void SwitchOperatingMode(OperatingMode mode)
    {
        if (_interceptor.Binder.IsPairing)
            _interceptor.CancelDualPairing();

        _settings.OperatingMode = mode;
        _router.SetOperatingMode(mode);
        _settings.Save();

        _interceptor.ClearPreviewState();
        _interceptor.ResetRemoteCoopTelemetry();

        _interceptor.SyncDualBindingState();
        SyncCoopToggleStates();
        UpdateDriverPill(_gamepadManager.ActiveGamepadCount);
        RefreshUi();
    }

    private void SwapDualPlayersAndSave()
    {
        _interceptor.SwapDualPlayers(_settings);
        _settings.Save();
        _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] 已整组互换 P1 与 P2 的键鼠绑定。";
    }

    private void SwapDualKeyboardsAndSave()
    {
        _interceptor.SwapDualKeyboards(_settings);
        _settings.Save();
        _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] 已单独互换 P1 与 P2 的键盘绑定（鼠标不变）。";
    }

    private void SwapDualMiceAndSave()
    {
        _interceptor.SwapDualMice(_settings);
        _settings.Save();
        _lblLastNotice.Text = $"[{DateTime.Now:HH:mm:ss}] 已单独互换 P1 与 P2 的鼠标绑定（键盘不变）。";
    }

    private void ResetSensitivityDefaults()
    {
        var def = new AppSettings();
        _loadingSettings = true;
        try
        {
            _sldSens.Value = (int)Math.Round(def.MouseSensitivity * 100);
            _sldDualP1Sens.Value = (int)Math.Round(def.DualP1MouseSensitivity * 100);
            _sldDualP2Sens.Value = (int)Math.Round(def.DualP2MouseSensitivity * 100);
            _sldRemoteSens.Value = (int)Math.Round(def.RemoteLocalMouseSensitivity * 100);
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
            _sldDualP1Sens.Value = Math.Clamp((int)Math.Round(_settings.DualP1MouseSensitivity * 100), _sldDualP1Sens.Minimum, _sldDualP1Sens.Maximum);
            _sldDualP2Sens.Value = Math.Clamp((int)Math.Round(_settings.DualP2MouseSensitivity * 100), _sldDualP2Sens.Minimum, _sldDualP2Sens.Maximum);
            _sldRemoteSens.Value = Math.Clamp((int)Math.Round(_settings.RemoteLocalMouseSensitivity * 100), _sldRemoteSens.Minimum, _sldRemoteSens.Maximum);
            _tglRemoteSinglePad.Checked = _settings.RemoteCoopSingleGamepad;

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

        SyncCoopToggleStates();
        SyncMonitorHotkeyHints();
        RefreshKeyBindingsUi();
    }

    private void OnSettingChanged()
    {
        if (_loadingSettings) return;

        _settings.DualP1MouseSensitivity = _sldDualP1Sens.Value / 100.0;
        _settings.DualP2MouseSensitivity = _sldDualP2Sens.Value / 100.0;
        _settings.RemoteLocalMouseSensitivity = _sldRemoteSens.Value / 100.0;
        _settings.RemoteCoopSingleGamepad = _tglRemoteSinglePad.Checked;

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
        UpdateDriverPill(_gamepadManager.ActiveGamepadCount);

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

    private void ApplyDualBindingSnapshot(DualBindingSnapshot snap)
    {
        _rowP1Kbd.UpdateStatus(snap.P1Keyboard, snap.PairingStep == DualPairingStep.WaitingP1Keyboard);
        _rowP1Mouse.UpdateStatus(snap.P1Mouse, snap.PairingStep == DualPairingStep.WaitingP1Mouse);
        _rowP2Kbd.UpdateStatus(snap.P2Keyboard, snap.PairingStep == DualPairingStep.WaitingP2Keyboard);
        _rowP2Mouse.UpdateStatus(snap.P2Mouse, snap.PairingStep == DualPairingStep.WaitingP2Mouse);

        bool pairing = snap.PairingStep != DualPairingStep.Idle;
        _btnDualPair.Text = pairing ? "取消配对" : "开始配对";
        _btnDualPair.IsActive = pairing;
        _btnDualPair.AccentColor = pairing ? UiTheme.DangerRed : FollowCyan;

        if (!string.IsNullOrEmpty(snap.LastRejection))
        {
            _lblDualStatus.Text = snap.LastRejection;
            _lblDualStatus.ForeColor = UiTheme.DangerRed;
        }
        else if (pairing)
        {
            _lblDualStatus.Text = snap.PairingPrompt;
            _lblDualStatus.ForeColor = FollowCyan;
        }
        else if (snap.AllReady)
        {
            _lblDualStatus.Text = _router.IsDualKbmMode
                ? snap.SummaryText
                : "四设备已就绪（当前未开启，打开上方「双人双键鼠模式」开关即可启用）";
            _lblDualStatus.ForeColor = _router.IsDualKbmMode ? UiTheme.SuccessGreen : UiTheme.TextSecondary;
        }
        else
        {
            _lblDualStatus.Text = _router.IsDualKbmMode
                ? snap.SummaryText
                : $"未开启双人双键鼠（{snap.SummaryText}）";
            _lblDualStatus.ForeColor = _router.IsDualKbmMode ? UiTheme.AmberText : UiTheme.TextSecondary;
        }
    }

    private void RefreshUi()
    {
        _interceptor.RefreshForegroundFocus();
        var snap = _router.GetTelemetrySnapshot();
        var opMode = snap.OperatingMode;
        Color nextDotColor;

        UpdateDriverPill(snap.ActiveGamepadCount);

        bool wantSingle = opMode == OperatingMode.SinglePlayerSwitch;
        bool wantDual = opMode == OperatingMode.DualKbm;
        bool wantRemote = opMode == OperatingMode.RemoteCoop;

        if (_singleActionGrid.Visible != wantSingle || _dualActionGrid.Visible != wantDual || _remoteActionGrid.Visible != wantRemote)
        {
            _singleActionGrid.Visible = wantSingle;
            _dualActionGrid.Visible = wantDual;
            _remoteActionGrid.Visible = wantRemote;
            _btnMonitorJump.Text = opMode switch
            {
                OperatingMode.DualKbm => "本机双键 →",
                OperatingMode.RemoteCoop => "远程串流 →",
                _ => "键位设置 →"
            };
        }

        if (wantRemote)
        {
            if (!snap.IsCapturing)
            {
                nextDotColor = UiTheme.SuccessGreen;
                _lblModeTitle.Text = "远程同乐 · 自由鼠标";
                _lblModeTitle.ForeColor = UiTheme.SuccessGreen;
                _lblModeSub.Text = "进「选择角色」后：好友用键鼠选角，本地按 F12 用手柄 #1 选角";

                _btnToggleCapture.Text = "开启接管";
                _btnToggleCapture.AccentColor = UiTheme.SuccessBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.SuccessBtnHover;

                _pillFocus.Text = "自由鼠标";
                _pillFocus.DotColor = UiTheme.SuccessGreen;
                _pillFocus.ForeColor = UiTheme.TextSecondary;
                _pillFocus.PillBg = UiTheme.CardBg;
                _pillFocus.PillBorder = UiTheme.BorderSubtle;
            }
            else
            {
                nextDotColor = snap.IsGameWindowFocused ? UiTheme.SuccessGreen : UiTheme.AmberWarn;
                _lblModeTitle.Text = snap.IsGameWindowFocused ? "远程同乐 · 双向分流中" : "远程同乐 · 等待游戏";
                _lblModeTitle.ForeColor = nextDotColor;
                _lblModeSub.Text = snap.IsGameWindowFocused
                    ? (snap.DualKbmWaitingRelease
                        ? "已恢复焦点，等待按住的按键松开后生效 · 按住左Alt临时释放鼠标"
                        : "本地键鼠 → 手柄 #1 · 远端 SendInput → 原生键鼠（F12 暂停）")
                    : "已就绪，切入游戏窗口后自动拦截本地物理键鼠 → 手柄 #1";

                _btnToggleCapture.Text = "暂停接管";
                _btnToggleCapture.AccentColor = UiTheme.DangerBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.DangerBtnHover;

                _pillFocus.Text = snap.IsGameWindowFocused ? "远程分流中" : "等待切入游戏";
                _pillFocus.DotColor = nextDotColor;
                _pillFocus.ForeColor = snap.IsGameWindowFocused ? UiTheme.SuccessGreen : UiTheme.AmberText;
                _pillFocus.PillBg = UiTheme.WithAlpha(nextDotColor, 24);
                _pillFocus.PillBorder = UiTheme.WithAlpha(nextDotColor, 85);
            }

            _p1Preview.Configure("本地房主", UiTheme.CodyBlue, "手柄 #1", "本地物理键鼠全拦截映射 · Raw Input 零光标拉扯");
            string p2Sub = snap.ActiveGamepadCount == 1 ? "原生键鼠" : "手柄 #2 闲置";
            string p2Hint = snap.ActiveGamepadCount == 1
                ? "手柄 #2 已隐藏 · 远端通过 SendInput 直通游戏原生键鼠"
                : "远程同乐仅驱动手柄 #1 · 远端走原生键鼠";
            _p2Preview.Configure("远端好友", UiTheme.SuccessGreen, p2Sub, p2Hint);

            _p1Preview.UpdateTelemetry(snap.IsCapturing, false, snap.Player1State, snap.Player1Locks);
            _p2Preview.UpdateTelemetry(false, false, GamepadState.Neutral, new PlayerLockSnapshot(GamepadButtons.None, MoveDirections.None));

            var remoteAct = _interceptor.GetRemoteCoopActivity();
            _remoteLocalPreview.UpdateActivity(remoteAct.LocalMove, remoteAct.LocalButtons, remoteAct.LocalMouseMovedRecently);

            string localStatus = snap.IsCapturing
                ? (remoteAct.LocalActiveRecently ? $"分流中 · {remoteAct.LocalPhysicalEvents}" : "手柄接管中")
                : (remoteAct.LocalActiveRecently ? $"已检测到 · {remoteAct.LocalPhysicalEvents}" : "自由鼠标");
            _remoteLocalHero.UpdateStatus(localStatus, isEnabled: true, isLive: remoteAct.LocalActiveRecently || snap.IsCapturing);

            bool guestHasSignal = remoteAct.RemoteInjectedEvents > 0;
            string guestStatus = remoteAct.RemoteInjectedRecently
                ? $"直通活跃 · {remoteAct.RemoteInjectedEvents}"
                : (guestHasSignal ? $"已直通 · {remoteAct.RemoteInjectedEvents}" : "等待好友输入");
            _remoteGuestHero.UpdateStatus(guestStatus, isEnabled: true, isLive: remoteAct.RemoteInjectedRecently || guestHasSignal);
            _remoteGuestTraits.UpdateState(enabled: true, sendInputLive: remoteAct.RemoteInjectedRecently || guestHasSignal);

            _lblRemoteDiagMain.Text = guestHasSignal
                ? $"通道已验证（直通 {remoteAct.RemoteInjectedEvents} 次）：进选角后好友选键盘，本地按 F12 选手柄 #1。"
                : "通道自检：请好友动一下键鼠，右侧亮起即就绪；若亮左侧请改切「本机双键」。";
            _lblRemoteDiagMain.ForeColor = guestHasSignal ? UiTheme.SuccessGreen : UiTheme.TextSecondary;

            _lblMonitorTip.Text = remoteAct.RemoteInjectedEvents > 0
                ? $"远程同乐运行中 · 已放行远端 SendInput 注入 {remoteAct.RemoteInjectedEvents} 次，本地走手柄 #1 零光标拉扯。"
                : "远程同乐就绪：好友用原生键鼠选角，本地按 F12 用手柄 #1 选角；暂停接管时本地会临时合入键鼠。";
        }
        else if (wantDual)
        {
            if (!snap.DualKbmDevicesReady)
            {
                nextDotColor = UiTheme.AmberWarn;
                _lblModeTitle.Text = "本机双键鼠 · 待配对";
                _lblModeTitle.ForeColor = UiTheme.AmberText;
                _lblModeSub.Text = string.IsNullOrWhiteSpace(snap.DualKbmStatusText)
                    ? "请前往「本机双键」页识别四台独立设备后再按 F12 开启接管"
                    : snap.DualKbmStatusText;

                _btnToggleCapture.Text = "开启接管";
                _btnToggleCapture.AccentColor = UiTheme.SuccessBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.SuccessBtnHover;

                _pillFocus.Text = "设备待就绪";
                _pillFocus.DotColor = UiTheme.AmberWarn;
                _pillFocus.ForeColor = UiTheme.AmberText;
                _pillFocus.PillBg = UiTheme.WithAlpha(UiTheme.AmberWarn, 24);
                _pillFocus.PillBorder = UiTheme.WithAlpha(UiTheme.AmberWarn, 85);
            }
            else if (!snap.IsCapturing)
            {
                nextDotColor = UiTheme.SuccessGreen;
                _lblModeTitle.Text = "本机双键鼠 · 自由鼠标";
                _lblModeTitle.ForeColor = UiTheme.SuccessGreen;
                _lblModeSub.Text = "四设备已就绪 · 进「选择角色」后按 F12，两套键鼠分别选角并确认双柄图标";

                _btnToggleCapture.Text = "开启接管";
                _btnToggleCapture.AccentColor = UiTheme.SuccessBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.SuccessBtnHover;

                _pillFocus.Text = "自由鼠标";
                _pillFocus.DotColor = UiTheme.SuccessGreen;
                _pillFocus.ForeColor = UiTheme.TextSecondary;
                _pillFocus.PillBg = UiTheme.CardBg;
                _pillFocus.PillBorder = UiTheme.BorderSubtle;
            }
            else
            {
                nextDotColor = snap.IsGameWindowFocused ? FollowCyan : UiTheme.AmberWarn;
                _lblModeTitle.Text = snap.IsGameWindowFocused ? "本机双键鼠 · 独立接管中" : "本机双键鼠 · 等待游戏";
                _lblModeTitle.ForeColor = nextDotColor;
                _lblModeSub.Text = snap.IsGameWindowFocused
                    ? (snap.DualKbmWaitingRelease
                        ? "已恢复焦点，等待按住的按键松开后生效 · 按住左Alt临时释放鼠标"
                        : "P1 / P2 同时独立控双柄 · 按住左Alt临时释放鼠标 · Esc/F12 暂停")
                    : "已就绪，切入游戏窗口后自动进入双人双柄独立接管";

                _btnToggleCapture.Text = "暂停接管";
                _btnToggleCapture.AccentColor = UiTheme.DangerBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.DangerBtnHover;

                _pillFocus.Text = snap.IsGameWindowFocused ? "双人接管中" : "等待切入游戏";
                _pillFocus.DotColor = nextDotColor;
                _pillFocus.ForeColor = snap.IsGameWindowFocused ? FollowCyan : UiTheme.AmberText;
                _pillFocus.PillBg = UiTheme.WithAlpha(nextDotColor, 24);
                _pillFocus.PillBorder = UiTheme.WithAlpha(nextDotColor, 85);
            }

            var dualSnap = _latestDualBinding ?? _interceptor.Binder.GetSnapshot();
            string p1Hint = dualSnap.P1Keyboard.Health == DeviceSlotHealth.Connected && dualSnap.P1Mouse.Health == DeviceSlotHealth.Connected
                ? $"已绑：{dualSnap.P1Keyboard.DisplayName} + {dualSnap.P1Mouse.DisplayName}"
                : $"P1 设备状态：键({dualSnap.P1Keyboard.StatusText}) · 鼠({dualSnap.P1Mouse.StatusText})";
            string p2Hint = dualSnap.P2Keyboard.Health == DeviceSlotHealth.Connected && dualSnap.P2Mouse.Health == DeviceSlotHealth.Connected
                ? $"已绑：{dualSnap.P2Keyboard.DisplayName} + {dualSnap.P2Mouse.DisplayName}"
                : $"P2 设备状态：键({dualSnap.P2Keyboard.StatusText}) · 鼠({dualSnap.P2Mouse.StatusText})";

            _p1Preview.Configure("P1 玩家", UiTheme.CodyBlue, "手柄 #1", p1Hint);
            _p2Preview.Configure("P2 玩家", UiTheme.MayOrange, "手柄 #2", p2Hint);

            bool dualActive = snap.IsCapturing && snap.DualKbmDevicesReady;
            _p1Preview.UpdateTelemetry(dualActive, false, snap.Player1State, snap.Player1Locks);
            _p2Preview.UpdateTelemetry(dualActive, false, snap.Player2State, snap.Player2Locks);

            _lblMonitorTip.Text = dualSnap.AllReady
                ? "本机双键鼠就绪：两套键鼠同键位同时独立驱动双柄；单人切控、锁键、跟随与侧键已自动停用。"
                : dualSnap.SummaryText;

            ApplyDualBindingSnapshot(dualSnap);

            var preview = _interceptor.GetDualPreviewActivity();
            _previewP1.UpdateActivity(preview.P1Move, preview.P1Buttons, preview.P1MouseMovedRecently);
            _previewP2.UpdateActivity(preview.P2Move, preview.P2Buttons, preview.P2MouseMovedRecently);
        }
        else
        {
            if (!snap.IsCapturing)
            {
                nextDotColor = UiTheme.SuccessGreen;
                _lblModeTitle.Text = "菜单自由鼠标";
                _lblModeTitle.ForeColor = UiTheme.SuccessGreen;
                _lblModeSub.Text = "进入「选择角色」界面后，按 F12 开启双柄接管";

                _btnToggleCapture.Text = "开启接管";
                _btnToggleCapture.AccentColor = UiTheme.SuccessBtn;
                _btnToggleCapture.HoverAccentColor = UiTheme.SuccessBtnHover;

                _pillFocus.Text = "自由鼠标";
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

            _p1Preview.Configure("P1 科迪", UiTheme.CodyBlue, "手柄 #1");
            _p2Preview.Configure("P2 小梅", UiTheme.MayOrange, "手柄 #2");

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

            bool p1Active = snap.IsCapturing && (snap.Mode == ControlMode.SinglePlayer1 || snap.Mode == ControlMode.SyncBoth);
            bool p2Active = snap.IsCapturing && (snap.Mode == ControlMode.SinglePlayer2 || snap.Mode == ControlMode.SyncBoth);
            bool p1Following = snap.IsCapturing && snap.IsFollowEnabled && snap.Mode == ControlMode.SinglePlayer2 && !snap.Player1Locks.HasAnyLock;
            bool p2Following = snap.IsCapturing && snap.IsFollowEnabled && snap.Mode == ControlMode.SinglePlayer1 && !snap.Player2Locks.HasAnyLock;

            _p1Preview.UpdateTelemetry(p1Active, p1Following, snap.Player1State, snap.Player1Locks);
            _p2Preview.UpdateTelemetry(p2Active, p2Following, snap.Player2State, snap.Player2Locks);

            if (_latestDualBinding is not null)
                ApplyDualBindingSnapshot(_latestDualBinding);
            ResetRemoteIdlePreviews();
            _previewP1.UpdateActivity(MoveDirections.None, GamepadButtons.None, false);
            _previewP2.UpdateActivity(MoveDirections.None, GamepadButtons.None, false);
        }

        if (_currentModeDotColor != nextDotColor)
        {
            _currentModeDotColor = nextDotColor;
            _modeDot.Invalidate();
        }

        if (_hudForm.Visible)
            _hudForm.UpdateTelemetry(snap, _settings.ShowHudKeyHints, _settings.KeyBindings);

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
