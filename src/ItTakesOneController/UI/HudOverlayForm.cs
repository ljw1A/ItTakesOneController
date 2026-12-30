using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ItTakesOneController.Config;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 全 DPI 自适应、无紫边置顶透明鼠标穿透游戏内 HUD 状态条。
/// 底部按键对照采用「Xbox 经典配色徽章 + 高亮加粗键名」成对微胶囊分组展示，一眼精准配对。
/// </summary>
public sealed class HudOverlayForm : Form
{
    private static readonly Color ChromaKey = Color.FromArgb(1, 2, 3);

    // Xbox 经典按键配色 + 肩键/扳机区分色
    private static readonly Color XboxGreen = Color.FromArgb(34, 197, 94);
    private static readonly Color XboxRed = Color.FromArgb(239, 68, 68);
    private static readonly Color XboxBlue = Color.FromArgb(56, 189, 248);
    private static readonly Color XboxYellow = Color.FromArgb(250, 204, 21);
    private static readonly Color ShoulderViolet = Color.FromArgb(167, 139, 250);
    private static readonly Color ShoulderTeal = Color.FromArgb(45, 212, 191);
    private static readonly Color TriggerOrange = Color.FromArgb(251, 146, 60);
    private static readonly Color TriggerAmber = Color.FromArgb(251, 191, 36);
    private static readonly Color StickSilver = Color.FromArgb(148, 163, 184);
    private static readonly Color FollowCyan = Color.FromArgb(6, 182, 212);

    private readonly record struct KeyHintPair(
        string PadLabel,
        string KeyLabel,
        Color PadColor,
        bool IsCircle,
        bool DarkTextOnPad,
        bool GroupBreakBefore = false);

    private KeyHintPair[] _keyHintPairs = BuildKeyHintPairs(KeyBindingsConfig.Default);
    private KeyBindingsConfig _bindings = KeyBindingsConfig.Default;
    private string _bindingsFingerprint = string.Empty;

    private static KeyHintPair[] BuildKeyHintPairs(KeyBindingsConfig b) =>
    [
        // 第 1 组：Xbox 四色主功能键
        new("A",  b.ButtonA.ToCompactName(),       XboxGreen,      IsCircle: true,  DarkTextOnPad: true),
        new("B",  b.FormatHudBLabel(),             XboxRed,        IsCircle: true,  DarkTextOnPad: false),
        new("X",  b.ButtonX.ToCompactName(),       XboxBlue,       IsCircle: true,  DarkTextOnPad: true),
        new("Y",  b.ButtonY.ToCompactName(),       XboxYellow,     IsCircle: true,  DarkTextOnPad: true),
        // 第 2 组：肩键
        new("RB", b.RightShoulder.ToCompactName(), ShoulderViolet, IsCircle: false, DarkTextOnPad: true,  GroupBreakBefore: true),
        new("LB", b.LeftShoulder.ToCompactName(),  ShoulderTeal,   IsCircle: false, DarkTextOnPad: true),
        // 第 3 组：扳机 & 摇杆键
        new("RT", b.RightTrigger.ToCompactName(),  TriggerOrange,  IsCircle: false, DarkTextOnPad: true,  GroupBreakBefore: true),
        new("LT", b.LeftTrigger.ToCompactName(),   TriggerAmber,   IsCircle: false, DarkTextOnPad: true),
        new("R3", b.RightThumb.ToCompactName(),    StickSilver,    IsCircle: false, DarkTextOnPad: true)
    ];

    private static string ComputeBindingsFingerprint(KeyBindingsConfig b) => string.Join('|',
        b.ButtonA.ToCompactName(), b.ButtonB.ToCompactName(), b.ButtonBAlt.ToCompactName(),
        b.ButtonX.ToCompactName(), b.ButtonY.ToCompactName(), b.RightShoulder.ToCompactName(),
        b.LeftShoulder.ToCompactName(), b.RightTrigger.ToCompactName(), b.LeftTrigger.ToCompactName(),
        b.RightThumb.ToCompactName(), b.SwitchPlayer.ToCompactName(), b.LockAndSwitch.ToCompactName(),
        b.ToggleSync.ToCompactName(), b.ClearLocks.ToCompactName(), b.ToggleFollow.ToCompactName(),
        b.SummonTeammate.ToCompactName());

    private readonly record struct RichSegment(string Text, Color Color, bool Bold);

    private RouterTelemetrySnapshot? _snapshot;
    private bool _showKeyHints = true;
    private int _logicalWidth = 740;
    private int _logicalHeight = 80;

    public HudOverlayForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = ChromaKey;
        TransparencyKey = ChromaKey;
        DoubleBuffered = true;
        Opacity = 0.94;
        ApplyScaledSize();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                        | NativeMethods.WS_EX_TRANSPARENT
                        | NativeMethods.WS_EX_TOOLWINDOW
                        | NativeMethods.WS_EX_NOACTIVATE
                        | NativeMethods.WS_EX_TOPMOST;
            return cp;
        }
    }

    private void ApplyScaledSize()
    {
        Size = new Size(UiTheme.Scale(this, _logicalWidth), UiTheme.Scale(this, _logicalHeight));
    }

    public void PositionAtTopCenter(int customX = -1, int customY = 16)
    {
        ApplyScaledSize();
        var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        int x = customX >= 0 ? customX : bounds.Left + (bounds.Width - Width) / 2;
        int y = customY >= 0 ? customY : bounds.Top + UiTheme.Scale(this, 16);
        Location = new Point(x, y);
    }

    public void UpdateTelemetry(RouterTelemetrySnapshot snapshot, bool showKeyHints, KeyBindingsConfig? bindings = null)
    {
        var effectiveBindings = bindings ?? KeyBindingsConfig.Default;
        string fp = ComputeBindingsFingerprint(effectiveBindings);

        if (_snapshot is not null
            && _showKeyHints == showKeyHints
            && _bindingsFingerprint == fp
            && _snapshot.IsCapturing == snapshot.IsCapturing
            && _snapshot.IsGameWindowFocused == snapshot.IsGameWindowFocused
            && _snapshot.Mode == snapshot.Mode
            && _snapshot.IsFollowEnabled == snapshot.IsFollowEnabled
            && _snapshot.TrackingStatus == snapshot.TrackingStatus
            && _snapshot.IsFollowerMoving == snapshot.IsFollowerMoving
            && _snapshot.IsFollowBlocked == snapshot.IsFollowBlocked
            && _snapshot.SummonEnabled == snapshot.SummonEnabled
            && Math.Abs(_snapshot.FollowDistanceMeters - snapshot.FollowDistanceMeters) < 0.01
            && (int)Math.Round(_snapshot.CurrentCharacterDistanceMeters * 10) == (int)Math.Round(snapshot.CurrentCharacterDistanceMeters * 10)
            && _snapshot.Player1Locks == snapshot.Player1Locks
            && _snapshot.Player2Locks == snapshot.Player2Locks
            && _snapshot.OperatingMode == snapshot.OperatingMode
            && _snapshot.DualKbmDevicesReady == snapshot.DualKbmDevicesReady
            && _snapshot.DualKbmWaitingRelease == snapshot.DualKbmWaitingRelease
            && _snapshot.DualKbmStatusText == snapshot.DualKbmStatusText
            && _snapshot.ActiveGamepadCount == snapshot.ActiveGamepadCount)
        {
            return;
        }

        if (_bindingsFingerprint != fp)
        {
            _bindings = effectiveBindings.Clone();
            _bindingsFingerprint = fp;
            _keyHintPairs = BuildKeyHintPairs(_bindings);
        }

        _snapshot = snapshot;
        _showKeyHints = showKeyHints;

        int targetW = showKeyHints ? 740 : (snapshot.SummonEnabled ? 560 : 500);
        int targetH = showKeyHints ? 80 : 44;

        if (_logicalWidth != targetW || _logicalHeight != targetH)
        {
            _logicalWidth = targetW;
            _logicalHeight = targetH;
            PositionAtTopCenter(-1, Location.Y);
        }

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var snap = _snapshot;
        var rect = new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f);

        Color accent;
        string mainText;
        RichSegment[] subSegments;

        bool summonEnabled = snap?.SummonEnabled == true;
        bool isDualKbm = snap?.OperatingMode == OperatingMode.DualKbm;
        bool isRemoteCoop = snap?.OperatingMode == OperatingMode.RemoteCoop;

        if (isRemoteCoop)
        {
            if (snap is null || !snap.IsCapturing)
            {
                accent = UiTheme.SuccessGreen;
                mainText = "远程自由鼠标";
                subSegments =
                [
                    new("好友选键盘 · 本地进选角按 ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 用手柄 #1 选角", UiTheme.TextSecondary, false)
                ];
            }
            else if (!snap.IsGameWindowFocused)
            {
                accent = UiTheme.TextSecondary;
                mainText = "等待切入游戏";
                subSegments =
                [
                    new("切回游戏自动生效  ·  ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 暂停接管  ·  ", UiTheme.TextSecondary, false),
                    new("F10", UiTheme.TextPrimary, true),
                    new(" 隐藏浮窗", UiTheme.TextSecondary, false)
                ];
            }
            else
            {
                accent = UiTheme.SuccessGreen;
                mainText = "远程串流中";
                subSegments = snap.DualKbmWaitingRelease
                    ? [
                        new("松开当前按键后生效  ·  ", UiTheme.AmberText, true),
                        new("Alt", UiTheme.TextPrimary, true),
                        new(" 释放鼠标  ·  ", UiTheme.TextSecondary, false),
                        new("F12", UiTheme.TextPrimary, true),
                        new(" 暂停", UiTheme.TextSecondary, false)
                      ]
                    : [
                        new("本地→手柄#1 · 远端→原生键鼠  ·  ", UiTheme.TextSecondary, false),
                        new("Alt", UiTheme.TextPrimary, true),
                        new(" 释放鼠标  ·  ", UiTheme.TextSecondary, false),
                        new("F12", UiTheme.TextPrimary, true),
                        new(" 暂停", UiTheme.TextSecondary, false)
                      ];
            }
        }
        else if (isDualKbm)
        {
            if (snap is null || !snap.DualKbmDevicesReady)
            {
                accent = UiTheme.AmberWarn;
                mainText = "设备待配对";
                subSegments =
                [
                    new("请先在「本机双键」页完成四台设备识别或插回断开设备", UiTheme.AmberText, false)
                ];
            }
            else if (!snap.IsCapturing)
            {
                accent = UiTheme.SuccessGreen;
                mainText = "双人自由鼠标";
                subSegments =
                [
                    new("四设备就绪 · 进「选择角色」后按 ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 开启双柄接管", UiTheme.TextSecondary, false)
                ];
            }
            else if (!snap.IsGameWindowFocused)
            {
                accent = UiTheme.TextSecondary;
                mainText = "等待切入游戏";
                subSegments =
                [
                    new("切回游戏自动生效  ·  ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 暂停接管  ·  ", UiTheme.TextSecondary, false),
                    new("F10", UiTheme.TextPrimary, true),
                    new(" 隐藏浮窗", UiTheme.TextSecondary, false)
                ];
            }
            else
            {
                accent = FollowCyan;
                mainText = "本机双键中";
                subSegments = snap.DualKbmWaitingRelease
                    ? [
                        new("松开当前按键后生效  ·  ", UiTheme.AmberText, true),
                        new("Alt", UiTheme.TextPrimary, true),
                        new(" 释放鼠标  ·  ", UiTheme.TextSecondary, false),
                        new("F12", UiTheme.TextPrimary, true),
                        new(" 暂停", UiTheme.TextSecondary, false)
                      ]
                    : [
                        new("P1+P2 双柄独立  ·  ", UiTheme.TextSecondary, false),
                        new("Alt", UiTheme.TextPrimary, true),
                        new(" 释放鼠标  ·  ", UiTheme.TextSecondary, false),
                        new("Esc", UiTheme.TextPrimary, true),
                        new(" 进菜单  ·  ", UiTheme.TextSecondary, false),
                        new("F12", UiTheme.TextPrimary, true),
                        new(" 暂停", UiTheme.TextSecondary, false)
                      ];
            }
        }
        else if (snap is null || !snap.IsCapturing)
        {
            accent = UiTheme.SuccessGreen;
            mainText = "自由鼠标";
            subSegments = summonEnabled
                ? [
                    new("进入「选择角色」界面后按 ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 开启接管  ·  ", UiTheme.TextSecondary, false),
                    new("F3", UiTheme.AmberText, true),
                    new(" 拉队友", UiTheme.TextSecondary, false)
                  ]
                : [
                    new("进入「选择角色」界面后按 ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 开启双柄接管", UiTheme.TextSecondary, false)
                  ];
        }
        else if (!snap.IsGameWindowFocused)
        {
            accent = UiTheme.TextSecondary;
            mainText = "等待切入游戏";
            subSegments = summonEnabled
                ? [
                    new("切回游戏自动生效  ·  ", UiTheme.TextSecondary, false),
                    new("F3", UiTheme.AmberText, true),
                    new(" 拉队友  ·  ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 暂停接管  ·  ", UiTheme.TextSecondary, false),
                    new("F10", UiTheme.TextPrimary, true),
                    new(" 隐藏", UiTheme.TextSecondary, false)
                  ]
                : [
                    new("切回游戏自动生效  ·  ", UiTheme.TextSecondary, false),
                    new("F12", UiTheme.TextPrimary, true),
                    new(" 暂停接管  ·  ", UiTheme.TextSecondary, false),
                    new("F10", UiTheme.TextPrimary, true),
                    new(" 隐藏浮窗", UiTheme.TextSecondary, false)
                  ];
        }
        else
        {
            switch (snap.Mode)
            {
                case ControlMode.SinglePlayer1:
                    accent = UiTheme.CodyBlue;
                    mainText = "P1 科迪";
                    subSegments = BuildActiveSubSegments(summonEnabled);
                    break;
                case ControlMode.SinglePlayer2:
                    accent = UiTheme.MayOrange;
                    mainText = "P2 小梅";
                    subSegments = BuildActiveSubSegments(summonEnabled);
                    break;
                default:
                    accent = UiTheme.SyncPurple;
                    mainText = "双人同步";
                    subSegments = summonEnabled
                        ? [
                            new(_bindings.ToggleSync.ToCompactName(), UiTheme.SyncPurple, true),
                            new(" / ", UiTheme.TextMuted, false),
                            new(_bindings.SwitchPlayer.ToCompactName(), UiTheme.TextPrimary, true),
                            new(" 退出同步  ·  ", UiTheme.TextSecondary, false),
                            new(_bindings.SummonTeammate.ToCompactName(), UiTheme.AmberText, true),
                            new(" 拉队友  ·  ", UiTheme.TextSecondary, false),
                            new(_bindings.ClearLocks.ToCompactName(), UiTheme.AmberText, true),
                            new(" 清锁  ·  ", UiTheme.TextSecondary, false),
                            new("F12", UiTheme.TextPrimary, true),
                            new(" 暂停", UiTheme.TextSecondary, false)
                          ]
                        : [
                            new(_bindings.ToggleSync.ToCompactName(), UiTheme.SyncPurple, true),
                            new(" / ", UiTheme.TextMuted, false),
                            new(_bindings.SwitchPlayer.ToCompactName(), UiTheme.TextPrimary, true),
                            new(" 退出同步  ·  ", UiTheme.TextSecondary, false),
                            new(_bindings.ClearLocks.ToCompactName(), UiTheme.AmberText, true),
                            new(" 清锁  ·  ", UiTheme.TextSecondary, false),
                            new("F12", UiTheme.TextPrimary, true),
                            new(" 暂停接管", UiTheme.TextSecondary, false)
                          ];
                    break;
            }
        }

        using var path = UiTheme.CreateRoundedRect(rect, 13f * s);
        using var bgBrush = new SolidBrush(Color.FromArgb(16, 20, 29));
        g.FillPath(bgBrush, path);

        using var borderPen = new Pen(UiTheme.WithAlpha(accent, 185), 1.4f * s);
        g.DrawPath(borderPen, path);

        using var mainFont = new Font(UiTheme.FontFamilyName, 9.6f, FontStyle.Bold);
        using var subFont = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Regular);
        using var subBoldFont = new Font(UiTheme.FontFamilyName, 8.3f, FontStyle.Bold);
        using var badgeFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Bold);
        using var sfNear = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        float row1H = _showKeyHints ? 40f * s : Height;
        float padX = 14f * s;

        // 左侧模式状态胶囊
        var mainSize = g.MeasureString(mainText, mainFont);
        float pillW = mainSize.Width + 24f * s;
        float pillH = 24f * s;
        var pillRect = new RectangleF(padX, (row1H - pillH) / 2f, pillW, pillH);
        using var pillPath = UiTheme.CreateRoundedRect(pillRect, pillH / 2f);
        using var pillBg = new SolidBrush(UiTheme.WithAlpha(accent, 38));
        g.FillPath(pillBg, pillPath);

        float dotD = 7f * s;
        using var dotBrush = new SolidBrush(accent);
        g.FillEllipse(dotBrush, pillRect.X + 9f * s, pillRect.Y + (pillH - dotD) / 2f, dotD, dotD);

        using var mainBrush = new SolidBrush(accent);
        g.DrawString(mainText, mainFont, mainBrush, new RectangleF(pillRect.X + 19f * s, pillRect.Y, pillW - 22f * s, pillH), sfNear);

        float nextX = pillRect.Right + 12f * s;
        float availW = Math.Max(40f * s, Width - nextX - padX);

        bool isCoopMode = isDualKbm || isRemoteCoop;
        bool followActive = !isCoopMode && snap is not null && snap.IsCapturing && snap.IsFollowEnabled && snap.Mode != ControlMode.SyncBoth;
        var statusTags = new List<string>(3);
        bool hasLocks = false;

        if (followActive && snap is not null)
        {
            string follower = snap.Mode == ControlMode.SinglePlayer1 ? "P2" : "P1";
            if (snap.TrackingStatus == TrackingStatus.Ready)
            {
                if (snap.IsFollowBlocked)
                {
                    statusTags.Add(snap.SummonEnabled ? "地形卡阻 · 按 F3 拉队友" : "地形卡阻 · Tab 切人 / 开 F3");
                    hasLocks = true; // 使用暖琥珀色醒目提示
                }
                else
                {
                    statusTags.Add($"贴身 {follower} · {snap.CurrentCharacterDistanceMeters:F1}m");
                }
            }
            else if (snap.TrackingStatus == TrackingStatus.PausedOrCutscene)
            {
                statusTags.Add("跟随暂停 · 菜单/剧情");
            }
            else
            {
                statusTags.Add("跟随待命 · 等待关卡");
            }
        }

        if (!isCoopMode && snap is not null && snap.IsCapturing)
        {
            if (snap.Player1Locks.HasAnyLock)
            {
                statusTags.Add($"P1锁:{snap.Player1Locks.ToDisplayString()}");
                hasLocks = true;
            }
            if (snap.Player2Locks.HasAnyLock)
            {
                statusTags.Add($"P2锁:{snap.Player2Locks.ToDisplayString()}");
                hasLocks = true;
            }
        }

        if (statusTags.Count > 0)
        {
            string badgeText = string.Join(" · ", statusTags);
            var badgeSize = g.MeasureString(badgeText, badgeFont);
            var badgeRect = new RectangleF(nextX, (row1H - pillH) / 2f, Math.Min(badgeSize.Width + 16f * s, availW), pillH);
            using var badgePath = UiTheme.CreateRoundedRect(badgeRect, 7f * s);
            Color bgCol = hasLocks ? UiTheme.WithAlpha(UiTheme.AmberWarn, 44) : UiTheme.WithAlpha(FollowCyan, 42);
            Color fgCol = hasLocks ? UiTheme.AmberText : Color.FromArgb(165, 243, 252);
            using var bBg = new SolidBrush(bgCol);
            g.FillPath(bBg, badgePath);
            using var bFg = new SolidBrush(fgCol);
            g.DrawString(badgeText, badgeFont, bFg, new RectangleF(badgeRect.X + 8f * s, badgeRect.Y, badgeRect.Width - 14f * s, badgeRect.Height), sfNear);

            // 若开启了 F3 拉队友且当前徽章未自带 F3 提示，右侧空间充足时直接补上醒目的 F3 拉队友速查
            float remainX = badgeRect.Right + 12f * s;
            float remainW = Width - remainX - padX;
            if (summonEnabled && snap is { IsFollowBlocked: false } && remainW >= 80f * s)
            {
                RichSegment[] summonHint =
                [
                    new("F3", UiTheme.AmberText, true),
                    new(" 拉队友  ·  ", UiTheme.TextSecondary, false),
                    new("F2", FollowCyan, true),
                    new(" 关跟随", UiTheme.TextSecondary, false)
                ];
                DrawRichSegments(g, summonHint, remainX, row1H, remainW, subFont, subBoldFont);
            }
        }
        else
        {
            DrawRichSegments(g, subSegments, nextX, row1H, availW, subFont, subBoldFont);
        }

        // 第二行：成对彩色按键速查胶囊条
        if (_showKeyHints)
        {
            using var sepPen = new Pen(UiTheme.Divider, 1f);
            g.DrawLine(sepPen, padX, row1H, Width - padX, row1H);

            DrawKeyHintStrip(g, new RectangleF(padX, row1H + 1f * s, Width - padX * 2f, Height - row1H - 3f * s), s);
        }
    }

    private RichSegment[] BuildActiveSubSegments(bool summonEnabled) => summonEnabled
        ? [
            new(_bindings.SwitchPlayer.ToCompactName(), UiTheme.CodyBlue, true),
            new(" 切人  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.ToggleFollow.ToCompactName(), FollowCyan, true),
            new(" 跟随  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.SummonTeammate.ToCompactName(), UiTheme.AmberText, true),
            new(" 拉队友  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.LockAndSwitch.ToCompactName(), UiTheme.AmberText, true),
            new(" 锁切  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.ToggleSync.ToCompactName(), UiTheme.SyncPurple, true),
            new(" 同步  ·  ", UiTheme.TextSecondary, false),
            new("Alt", UiTheme.TextPrimary, true),
            new(" 释放鼠标", UiTheme.TextSecondary, false)
          ]
        : [
            new(_bindings.SwitchPlayer.ToCompactName(), UiTheme.CodyBlue, true),
            new(" 切人  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.ToggleFollow.ToCompactName(), FollowCyan, true),
            new(" 跟随  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.LockAndSwitch.ToCompactName(), UiTheme.AmberText, true),
            new(" 锁切  ·  ", UiTheme.TextSecondary, false),
            new(_bindings.ToggleSync.ToCompactName(), UiTheme.SyncPurple, true),
            new(" 同步  ·  ", UiTheme.TextSecondary, false),
            new("Alt", UiTheme.TextPrimary, true),
            new(" 释放鼠标", UiTheme.TextSecondary, false)
          ];

    private static void DrawRichSegments(Graphics g, RichSegment[] segments, float startX, float rowH, float maxW, Font regularFont, Font boldFont)
    {
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces
        };

        float curX = startX;
        float rightLimit = startX + maxW;
        foreach (var seg in segments)
        {
            var font = seg.Bold ? boldFont : regularFont;
            float w = g.MeasureString(seg.Text, font, 1000, sf).Width;
            if (curX >= rightLimit) break;

            using var brush = new SolidBrush(seg.Color);
            g.DrawString(seg.Text, font, brush, new RectangleF(curX, 0, Math.Max(1f, rightLimit - curX), rowH), sf);
            curX += w + (seg.Bold ? 1.5f : 0f);
        }
    }

    private void DrawKeyHintStrip(Graphics g, RectangleF area, float s)
    {
        using var padFont = new Font(UiTheme.FontFamilyName, 7.6f, FontStyle.Bold);
        using var keyFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Bold);
        using var sfCenter = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
        };

        float chipH = 24f * s;
        float badgeH = 18f * s;
        float chipPadLeft = 4f * s;
        float chipPadRight = 8f * s;
        float innerGap = 6f * s;
        float itemGap = 7f * s;
        float groupDividerExtra = 12f * s;

        var pairs = _keyHintPairs;
        // 1. 预测量每一对微胶囊的精确宽度（使用与绘制完全一致的 GenericTypographic + 充裕留白，绝不截字）
        var chipWidths = new float[pairs.Length];
        var badgeWidths = new float[pairs.Length];
        var keyWidths = new float[pairs.Length];
        float totalW = 0f;

        for (int i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            float padTextW = g.MeasureString(pair.PadLabel, padFont, 200, sfCenter).Width;
            float padW = pair.IsCircle
                ? badgeH
                : Math.Max(24f * s, padTextW + 10f * s);
            float keyW = g.MeasureString(pair.KeyLabel, keyFont, 200, sfCenter).Width + 4f * s;

            badgeWidths[i] = padW;
            keyWidths[i] = keyW;
            chipWidths[i] = chipPadLeft + padW + innerGap + keyW + chipPadRight;

            if (i > 0)
                totalW += itemGap + (pair.GroupBreakBefore ? groupDividerExtra : 0f);
            totalW += chipWidths[i];
        }

        // 若极窄 DPI 下超出宽度，微缩间距保底
        if (totalW > area.Width && pairs.Length > 1)
        {
            float overflow = totalW - area.Width;
            float shrink = overflow / (pairs.Length - 1);
            itemGap = Math.Max(3f * s, itemGap - shrink);
            totalW = Math.Min(totalW, area.Width);
        }

        float curX = area.X + Math.Max(0f, (area.Width - totalW) / 2f);
        float chipY = area.Y + (area.Height - chipH) / 2f;

        using var sepPen = new Pen(UiTheme.BorderSubtle, 1f);

        for (int i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];

            if (i > 0)
            {
                if (pair.GroupBreakBefore)
                {
                    float divX = curX + (itemGap + groupDividerExtra) / 2f;
                    g.DrawLine(sepPen, divX, chipY + 4f * s, divX, chipY + chipH - 4f * s);
                    curX += itemGap + groupDividerExtra;
                }
                else
                {
                    curX += itemGap;
                }
            }

            float cw = chipWidths[i];
            float bw = badgeWidths[i];
            float kw = keyWidths[i];

            // 成对微胶囊底壳：用极柔和的主题色微染边界把“手柄标 + 键盘键”视觉绑定成一对
            var chipRect = new RectangleF(curX, chipY, cw, chipH);
            using var chipPath = UiTheme.CreateRoundedRect(chipRect, 7f * s);
            using var chipBg = new SolidBrush(UiTheme.Blend(Color.FromArgb(23, 28, 40), pair.PadColor, 0.08f));
            g.FillPath(chipBg, chipPath);
            using var chipBorder = new Pen(UiTheme.WithAlpha(pair.PadColor, 95), 1f);
            g.DrawPath(chipBorder, chipPath);

            // 左侧：Xbox 彩色手柄徽章（ABXY 实心圆钮 / 肩键扳机彩色圆角标）
            float badgeY = chipY + (chipH - badgeH) / 2f;
            var badgeRect = new RectangleF(curX + chipPadLeft, badgeY, bw, badgeH);

            if (pair.IsCircle)
            {
                using var padBg = new SolidBrush(pair.PadColor);
                g.FillEllipse(padBg, badgeRect);
            }
            else
            {
                using var badgePath = UiTheme.CreateRoundedRect(badgeRect, 5f * s);
                using var padBg = new SolidBrush(pair.PadColor);
                g.FillPath(padBg, badgePath);
            }

            using var padTextBrush = new SolidBrush(pair.DarkTextOnPad ? Color.FromArgb(12, 16, 24) : Color.White);
            g.DrawString(pair.PadLabel, padFont, padTextBrush, badgeRect, sfCenter);

            // 右侧：高对比度加粗对应键盘/鼠标键名（亮白微染对应主题色，醒目不刺眼）
            float keyX = badgeRect.Right + innerGap;
            var keyRect = new RectangleF(keyX, chipY, kw, chipH);
            using var keyBrush = new SolidBrush(UiTheme.Blend(Color.White, pair.PadColor, 0.16f));
            g.DrawString(pair.KeyLabel, keyFont, keyBrush, keyRect, sfCenter);

            curX += cw;
        }
    }
}
