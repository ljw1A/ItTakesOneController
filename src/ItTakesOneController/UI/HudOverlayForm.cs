using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 全 DPI 自适应、无紫边置顶透明鼠标穿透游戏内 HUD 状态条（v2.0）。
/// </summary>
public sealed class HudOverlayForm : Form
{
    private static readonly Color ChromaKey = Color.FromArgb(1, 2, 3);

    private RouterTelemetrySnapshot? _snapshot;
    private bool _showKeyHints = true;
    private int _logicalWidth = 680;
    private int _logicalHeight = 72;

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
        Opacity = 0.93;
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

    public void UpdateTelemetry(RouterTelemetrySnapshot snapshot, bool showKeyHints)
    {
        if (_snapshot is not null
            && _showKeyHints == showKeyHints
            && _snapshot.IsCapturing == snapshot.IsCapturing
            && _snapshot.IsGameWindowFocused == snapshot.IsGameWindowFocused
            && _snapshot.Mode == snapshot.Mode
            && _snapshot.DelayedFollowEnabled == snapshot.DelayedFollowEnabled
            && _snapshot.ActiveComboName == snapshot.ActiveComboName
            && _snapshot.Macro == snapshot.Macro
            && _snapshot.Player1Locks == snapshot.Player1Locks
            && _snapshot.Player2Locks == snapshot.Player2Locks)
        {
            return;
        }

        _snapshot = snapshot;
        _showKeyHints = showKeyHints;

        int targetW = showKeyHints ? 680 : 520;
        int targetH = showKeyHints ? 74 : 44;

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
        string subText;

        if (snap is null || !snap.IsCapturing)
        {
            accent = UiTheme.SuccessGreen;
            mainText = "自由鼠标";
            subText = "进入「选择角色」界面后按 F12 开启接管";
        }
        else if (!snap.IsGameWindowFocused)
        {
            accent = UiTheme.TextSecondary;
            mainText = "等待游戏";
            subText = "切入游戏自动接管 · F12 松鼠 · F10 隐藏";
        }
        else
        {
            switch (snap.Mode)
            {
                case ControlMode.SinglePlayer1:
                    accent = UiTheme.CodyBlue;
                    mainText = "P1 科迪";
                    subText = "Tab 切人 · C 锁 · V 连发 · F2 跟跑 · F3 合体";
                    break;
                case ControlMode.SinglePlayer2:
                    accent = UiTheme.MayOrange;
                    mainText = "P2 小梅";
                    subText = "Tab 切人 · C 锁 · V 连发 · F2 跟跑 · F3 合体";
                    break;
                case ControlMode.CombinedP1MoveP2Aim:
                    accent = Color.FromArgb(52, 211, 153);
                    mainText = "合体 P1移+P2射";
                    subText = "Tab 互换 · F3 退出";
                    break;
                case ControlMode.CombinedP2MoveP1Aim:
                    accent = Color.FromArgb(52, 211, 153);
                    mainText = "合体 P2移+P1射";
                    subText = "Tab 互换 · F3 退出";
                    break;
                case ControlMode.MirrorSyncBoth:
                    accent = Color.FromArgb(244, 114, 182);
                    mainText = "镜像同步";
                    subText = "F4 / Tab 退出";
                    break;
                default:
                    accent = UiTheme.SyncPurple;
                    mainText = "双人同步";
                    subText = "~ / Tab 退出 · R 清空";
                    break;
            }
        }

        using var path = UiTheme.CreateRoundedRect(rect, 13f * s);
        using var bgBrush = new SolidBrush(Color.FromArgb(16, 20, 29));
        g.FillPath(bgBrush, path);

        using var borderPen = new Pen(UiTheme.WithAlpha(accent, 185), 1.4f * s);
        g.DrawPath(borderPen, path);

        using var mainFont = new Font(UiTheme.FontFamilyName, 9.6f, FontStyle.Bold);
        using var subFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Regular);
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

        // 左侧状态胶囊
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

        float nextX = pillRect.Right + 10f * s;
        float availW = Math.Max(40f * s, Width - nextX - padX);

        string? statusBadge = null;
        Color badgeBgColor = UiTheme.WithAlpha(UiTheme.AmberWarn, 44);
        Color badgeFgColor = UiTheme.AmberText;

        if (snap is not null && snap.IsCapturing)
        {
            if (snap.Macro.IsRecording)
            {
                statusBadge = $"录制中 {snap.Macro.RecordedDurationSeconds:F1}s (F6 停)";
                badgeBgColor = Color.FromArgb(115, 28, 28);
                badgeFgColor = Color.FromArgb(254, 202, 202);
            }
            else if (!string.IsNullOrEmpty(snap.ActiveComboName))
            {
                statusBadge = $"同步触发: {snap.ActiveComboName}";
                badgeBgColor = Color.FromArgb(84, 34, 165);
                badgeFgColor = Color.FromArgb(233, 213, 255);
            }
            else if (snap.Macro.IsPlaying)
            {
                string who = snap.Macro.TargetSlot == PlayerSlot.Player1 ? "P1" : "P2";
                statusBadge = $"{(snap.Macro.IsLooping ? "循环" : "单次")}回放 → {who} (R 停)";
                badgeBgColor = Color.FromArgb(28, 56, 128);
                badgeFgColor = Color.FromArgb(191, 219, 254);
            }
            else
            {
                var tags = new List<string>(3);
                if (snap.DelayedFollowEnabled && snap.Mode is ControlMode.SinglePlayer1 or ControlMode.SinglePlayer2)
                {
                    tags.Add($"跟跑 {snap.DelayedFollowSeconds:F2}s");
                    badgeBgColor = Color.FromArgb(22, 74, 94);
                    badgeFgColor = Color.FromArgb(165, 243, 252);
                }
                if (snap.Player1Locks.HasAnyLock)
                {
                    tags.Add($"P1锁:{snap.Player1Locks.ToDisplayString()}");
                    badgeBgColor = UiTheme.WithAlpha(UiTheme.AmberWarn, 44);
                    badgeFgColor = UiTheme.AmberText;
                }
                if (snap.Player2Locks.HasAnyLock)
                {
                    tags.Add($"P2锁:{snap.Player2Locks.ToDisplayString()}");
                    badgeBgColor = UiTheme.WithAlpha(UiTheme.AmberWarn, 44);
                    badgeFgColor = UiTheme.AmberText;
                }

                if (tags.Count > 0)
                    statusBadge = string.Join(" · ", tags);
            }
        }

        if (!string.IsNullOrEmpty(statusBadge))
        {
            var badgeSize = g.MeasureString(statusBadge, badgeFont);
            var badgeRect = new RectangleF(nextX, (row1H - pillH) / 2f, Math.Min(badgeSize.Width + 16f * s, availW), pillH);
            using var badgePath = UiTheme.CreateRoundedRect(badgeRect, 7f * s);
            using var bBg = new SolidBrush(badgeBgColor);
            g.FillPath(bBg, badgePath);
            using var bFg = new SolidBrush(badgeFgColor);
            g.DrawString(statusBadge, badgeFont, bFg, new RectangleF(badgeRect.X + 8f * s, badgeRect.Y, badgeRect.Width - 14f * s, badgeRect.Height), sfNear);
        }
        else
        {
            using var subBrush = new SolidBrush(UiTheme.TextSecondary);
            g.DrawString(subText, subFont, subBrush, new RectangleF(nextX, 0, availW, row1H), sfNear);
        }

        if (_showKeyHints)
        {
            using var sepPen = new Pen(UiTheme.Divider, 1f);
            g.DrawLine(sepPen, padX, row1H, Width - padX, row1H);

            using var hintFont = new Font(UiTheme.FontFamilyName, 7.9f, FontStyle.Regular);
            using var hintBrush = new SolidBrush(UiTheme.TextSecondary);
            using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            const string hintLine = "A跳 空格 · X冲 Shift · B砸 Ctrl · Y互 E · RB钩 F · RT主 左键 · LT瞄 右键  |  G双互 · B双砸 · F6录/F7单/F8循";
            g.DrawString(hintLine, hintFont, hintBrush, new RectangleF(padX, row1H, Width - padX * 2f, Height - row1H - 2f * s), sfCenter);
        }
    }
}
