using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ItTakesOneController.Core;
using ItTakesOneController.Input;

namespace ItTakesOneController.UI;

/// <summary>
/// 双人双键鼠设备绑定行：左侧类型胶囊（键盘/鼠标）+ 设备名与在线状态 + 右侧单槽位重绑按钮。
/// </summary>
internal sealed class DualDeviceRow : Control
{
    private readonly ModernButton _btnRebind;
    private string _kindLabel = "键盘";
    private string _deviceName = "未绑定";
    private string _statusText = "待识别";
    private DeviceSlotHealth _health = DeviceSlotHealth.Unbound;
    private bool _isWaitingThisSlot;
    private Color _accentColor = UiTheme.CodyBlue;

    public event EventHandler? RebindClicked;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string KindLabel
    {
        get => _kindLabel;
        set { if (_kindLabel != value) { _kindLabel = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor
    {
        get => _accentColor;
        set { if (_accentColor != value) { _accentColor = value; _btnRebind.AccentColor = value; Invalidate(); } }
    }

    public DualDeviceRow()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;

        _btnRebind = new ModernButton
        {
            Text = "识别",
            ShowLeadingDot = false,
            UseElevatedSurface = true,
            AccentColor = _accentColor,
            CornerRadius = 7f,
            Font = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Bold)
        };
        _btnRebind.Click += (_, _) => RebindClicked?.Invoke(this, EventArgs.Empty);
        Controls.Add(_btnRebind);
    }

    public void UpdateStatus(DualSlotStatus status, bool isWaitingThisSlot)
    {
        string nextName = string.IsNullOrWhiteSpace(status.DisplayName) ? "未绑定" : status.DisplayName;
        string nextStatus = isWaitingThisSlot
            ? (_kindLabel == "键盘" ? "请按该键盘 W 键..." : "请单击该鼠标左键...")
            : status.StatusText;
        string nextBtn = isWaitingThisSlot ? "等待" : (status.Health == DeviceSlotHealth.Unbound ? "识别" : "重绑");

        if (_deviceName == nextName
            && _statusText == nextStatus
            && _health == status.Health
            && _isWaitingThisSlot == isWaitingThisSlot
            && _btnRebind.Text == nextBtn)
        {
            return;
        }

        _deviceName = nextName;
        _statusText = nextStatus;
        _health = status.Health;
        _isWaitingThisSlot = isWaitingThisSlot;
        _btnRebind.Text = nextBtn;
        _btnRebind.IsActive = isWaitingThisSlot;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int btnW = UiTheme.Scale(this, 56);
        int btnH = UiTheme.Scale(this, 28);
        int padR = UiTheme.Scale(this, 10);
        _btnRebind.SetBounds(
            Math.Max(0, Width - padR - btnW),
            Math.Max(0, (Height - btnH) / 2),
            btnW,
            btnH);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CardBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 1.5f * s, Width - 1.5f, Height - 3f * s);
        Color stateColor = GetStateColor();

        Color fill = _isWaitingThisSlot
            ? UiTheme.Blend(UiTheme.InputBg, _accentColor, 0.14f)
            : UiTheme.InputBg;
        Color border = _isWaitingThisSlot
            ? _accentColor
            : (_health is DeviceSlotHealth.Disconnected or DeviceSlotHealth.AmbiguousPortChange or DeviceSlotHealth.DuplicateConflict
                ? UiTheme.WithAlpha(stateColor, 140)
                : UiTheme.BorderSubtle);

        using var path = UiTheme.CreateRoundedRect(rect, 9f * s);
        using var bg = new SolidBrush(fill);
        g.FillPath(bg, path);
        using var pen = new Pen(border, _isWaitingThisSlot ? 1.4f * s : 1f);
        g.DrawPath(pen, path);

        // 左侧设备类型胶囊
        float tagW = 42f * s;
        float tagH = 24f * s;
        float tagX = 10f * s;
        float tagY = (Height - tagH) / 2f;
        var tagRect = new RectangleF(tagX, tagY, tagW, tagH);
        using var tagPath = UiTheme.CreateRoundedRect(tagRect, 6f * s);
        using var tagBg = new SolidBrush(UiTheme.WithAlpha(_accentColor, 34));
        g.FillPath(tagBg, tagPath);

        using var tagFont = new Font(UiTheme.FontFamilyName, 8.1f, FontStyle.Bold);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var tagBrush = new SolidBrush(_accentColor);
        g.DrawString(_kindLabel, tagFont, tagBrush, tagRect, sfCenter);

        // 中部设备名称 + 状态小圆点
        float textLeft = tagRect.Right + 10f * s;
        float textRight = Math.Max(textLeft + 30f * s, _btnRebind.Left - 8f * s);
        float textW = textRight - textLeft;

        using var nameFont = new Font(UiTheme.FontFamilyName, 8.8f, FontStyle.Bold);
        using var subFont = new Font(UiTheme.FontFamilyName, 7.8f, FontStyle.Regular);
        using var sfNear = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        float mid = Height / 2f;
        using var nameBrush = new SolidBrush(_health == DeviceSlotHealth.Unbound ? UiTheme.TextSecondary : UiTheme.TextPrimary);
        g.DrawString(_deviceName, nameFont, nameBrush, new RectangleF(textLeft, 4f * s, textW, mid - 3f * s), sfNear);

        float dotD = 6.5f * s;
        float subTop = mid + 1f * s;
        float subH = Height - mid - 5f * s;
        using var dotBrush = new SolidBrush(stateColor);
        g.FillEllipse(dotBrush, textLeft, subTop + (subH - dotD) / 2f, dotD, dotD);

        using var statusBrush = new SolidBrush(stateColor);
        g.DrawString(_statusText, subFont, statusBrush, new RectangleF(textLeft + dotD + 6f * s, subTop, Math.Max(10f, textW - dotD - 6f * s), subH), sfNear);
    }

    private Color GetStateColor()
    {
        if (_isWaitingThisSlot) return _accentColor;
        return _health switch
        {
            DeviceSlotHealth.Connected => UiTheme.SuccessGreen,
            DeviceSlotHealth.AmbiguousPortChange => UiTheme.AmberText,
            DeviceSlotHealth.Disconnected => UiTheme.DangerRed,
            DeviceSlotHealth.DuplicateConflict => UiTheme.DangerRed,
            _ => UiTheme.TextMuted
        };
    }
}

/// <summary>
/// 单槽位实时输入预览条（仅显示移动/视角/映射动作指示灯，不记录或展示原始键入内容）。
/// </summary>
internal sealed class DualSlotPreviewBar : Control
{
    private MoveDirections _move;
    private GamepadButtons _buttons;
    private bool _mouseMoved;
    private Color _accentColor = UiTheme.CodyBlue;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor
    {
        get => _accentColor;
        set { if (_accentColor != value) { _accentColor = value; Invalidate(); } }
    }

    public DualSlotPreviewBar()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;
    }

    public void UpdateActivity(MoveDirections move, GamepadButtons buttons, bool mouseMoved)
    {
        if (_move == move && _buttons == buttons && _mouseMoved == mouseMoved)
            return;

        _move = move;
        _buttons = buttons;
        _mouseMoved = mouseMoved;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CardBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 2f * s, Width - 1.5f, Height - 4f * s);
        using var path = UiTheme.CreateRoundedRect(rect, 8f * s);
        using var bg = new SolidBrush(UiTheme.SurfaceBg);
        g.FillPath(bg, path);
        using var border = new Pen(UiTheme.Divider, 1f);
        g.DrawPath(border, path);

        using var labelFont = new Font(UiTheme.FontFamilyName, 8.0f, FontStyle.Regular);
        using var chipFont = new Font(UiTheme.FontFamilyName, 8.0f, FontStyle.Bold);
        using var sfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

        float padX = 10f * s;
        float labelW = 62f * s;
        using var lblBrush = new SolidBrush(UiTheme.TextSecondary);
        g.DrawString("输入预览", labelFont, lblBrush, new RectangleF(padX, rect.Y, labelW, rect.Height), sfNear);

        string moveText = FormatMove(_move);
        string btnText = FormatButtons(_buttons);
        string mouseText = _mouseMoved ? "视角移动" : "视角静止";

        float areaLeft = padX + labelW + 4f * s;
        float areaW = Math.Max(60f * s, Width - padX - areaLeft);
        float gap = 6f * s;
        float chipW = (areaW - gap * 2f) / 3f;
        float chipH = Math.Min(rect.Height - 8f * s, 24f * s);
        float chipY = rect.Y + (rect.Height - chipH) / 2f;

        DrawChip(g, new RectangleF(areaLeft, chipY, chipW, chipH), moveText, _move != MoveDirections.None, _accentColor, chipFont, sfCenter, s);
        DrawChip(g, new RectangleF(areaLeft + chipW + gap, chipY, chipW, chipH), mouseText, _mouseMoved, _accentColor, chipFont, sfCenter, s);
        DrawChip(g, new RectangleF(areaLeft + (chipW + gap) * 2f, chipY, chipW, chipH), btnText, _buttons != GamepadButtons.None, UiTheme.AmberWarn, chipFont, sfCenter, s);
    }

    private static void DrawChip(Graphics g, RectangleF r, string text, bool active, Color accent, Font font, StringFormat sf, float s)
    {
        using var path = UiTheme.CreateRoundedRect(r, 6f * s);
        using var bg = new SolidBrush(active ? UiTheme.WithAlpha(accent, 48) : UiTheme.InputBg);
        g.FillPath(bg, path);
        using var pen = new Pen(active ? UiTheme.WithAlpha(accent, 175) : UiTheme.BorderSubtle, 1f);
        g.DrawPath(pen, path);
        using var brush = new SolidBrush(active ? UiTheme.TextPrimary : UiTheme.TextMuted);
        g.DrawString(text, font, brush, r, sf);
    }

    private static string FormatMove(MoveDirections move)
    {
        if (move == MoveDirections.None) return "移动: 无";
        string dir = "";
        if (move.HasFlag(MoveDirections.Up)) dir += "↑";
        if (move.HasFlag(MoveDirections.Down)) dir += "↓";
        if (move.HasFlag(MoveDirections.Left)) dir += "←";
        if (move.HasFlag(MoveDirections.Right)) dir += "→";
        return $"移动 {dir}";
    }

    private static string FormatButtons(GamepadButtons b)
    {
        if (b == GamepadButtons.None) return "按键: 无";
        if (b.HasFlag(GamepadButtons.RightTrigger)) return "RT 主技";
        if (b.HasFlag(GamepadButtons.LeftTrigger)) return "LT 瞄准";
        if (b.HasFlag(GamepadButtons.A)) return "A 跳跃";
        if (b.HasFlag(GamepadButtons.X)) return "X 冲刺";
        if (b.HasFlag(GamepadButtons.B)) return "B 蹲/取消";
        if (b.HasFlag(GamepadButtons.Y)) return "Y 互动";
        if (b.HasFlag(GamepadButtons.RightShoulder)) return "RB 抓钩";
        if (b.HasFlag(GamepadButtons.LeftShoulder)) return "LB 技能";
        if (b.HasFlag(GamepadButtons.RightThumb)) return "R3 找人";
        if (b.HasFlag(GamepadButtons.LeftThumb)) return "L3 快跑";
        if (b.HasFlag(GamepadButtons.Start)) return "Start";
        return "动作中";
    }
}

/// <summary>
/// 远程串流同乐通道状态条：左侧来源标签 + 中部路径说明 + 右侧实时脉冲胶囊。
/// </summary>
internal sealed class RemoteChannelBanner : Control
{
    private string _tagLabel = "本地物理";
    private string _title = "物理键鼠 → 虚拟手柄 #1";
    private string _subtitle = "按 F12 接管后全拦截映射";
    private string _badgeText = "待命";
    private bool _isLive;
    private Color _accentColor = UiTheme.CodyBlue;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string TagLabel
    {
        get => _tagLabel;
        set { if (_tagLabel != value) { _tagLabel = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title;
        set { if (_title != value) { _title = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor
    {
        get => _accentColor;
        set { if (_accentColor != value) { _accentColor = value; Invalidate(); } }
    }

    public RemoteChannelBanner()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;
    }

    public void UpdateChannel(string subtitle, string badgeText, bool isLive)
    {
        if (_subtitle == subtitle && _badgeText == badgeText && _isLive == isLive)
            return;

        _subtitle = subtitle;
        _badgeText = badgeText;
        _isLive = isLive;
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CardBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 1.5f * s, Width - 1.5f, Height - 3f * s);
        Color fill = _isLive ? UiTheme.Blend(UiTheme.InputBg, _accentColor, 0.12f) : UiTheme.InputBg;
        Color border = _isLive ? UiTheme.WithAlpha(_accentColor, 175) : UiTheme.BorderSubtle;

        using var path = UiTheme.CreateRoundedRect(rect, 9f * s);
        using var bg = new SolidBrush(fill);
        g.FillPath(bg, path);
        using var pen = new Pen(border, _isLive ? 1.3f * s : 1f);
        g.DrawPath(pen, path);

        float tagW = 60f * s;
        float tagH = 24f * s;
        float tagX = 10f * s;
        float tagY = (Height - tagH) / 2f;
        var tagRect = new RectangleF(tagX, tagY, tagW, tagH);
        using var tagPath = UiTheme.CreateRoundedRect(tagRect, 6f * s);
        using var tagBg = new SolidBrush(UiTheme.WithAlpha(_accentColor, 36));
        g.FillPath(tagBg, tagPath);

        using var tagFont = new Font(UiTheme.FontFamilyName, 7.9f, FontStyle.Bold);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var tagBrush = new SolidBrush(_accentColor);
        g.DrawString(_tagLabel, tagFont, tagBrush, tagRect, sfCenter);

        using var badgeFont = new Font(UiTheme.FontFamilyName, 7.9f, FontStyle.Bold);
        var badgeSize = g.MeasureString(_badgeText, badgeFont);
        float badgeW = Math.Max(54f * s, badgeSize.Width + 16f * s);
        float badgeH = 22f * s;
        var badgeRect = new RectangleF(Width - 10f * s - badgeW, (Height - badgeH) / 2f, badgeW, badgeH);
        using var badgePath = UiTheme.CreateRoundedRect(badgeRect, badgeH / 2f);
        using var badgeBg = new SolidBrush(_isLive ? UiTheme.WithAlpha(_accentColor, 42) : UiTheme.SurfaceBg);
        g.FillPath(badgeBg, badgePath);
        using var badgeBorder = new Pen(_isLive ? UiTheme.WithAlpha(_accentColor, 155) : UiTheme.BorderSubtle, 1f);
        g.DrawPath(badgeBorder, badgePath);
        using var badgeBrush = new SolidBrush(_isLive ? _accentColor : UiTheme.TextMuted);
        g.DrawString(_badgeText, badgeFont, badgeBrush, badgeRect, sfCenter);

        float textLeft = tagRect.Right + 10f * s;
        float textW = Math.Max(30f * s, badgeRect.Left - textLeft - 8f * s);
        float mid = Height / 2f;

        using var titleFont = new Font(UiTheme.FontFamilyName, 8.7f, FontStyle.Bold);
        using var subFont = new Font(UiTheme.FontFamilyName, 7.7f, FontStyle.Regular);
        using var sfNear = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
        using var subBrush = new SolidBrush(_isLive ? UiTheme.TextSecondary : UiTheme.TextMuted);
        g.DrawString(_title, titleFont, titleBrush, new RectangleF(textLeft, 4f * s, textW, mid - 3f * s), sfNear);
        g.DrawString(_subtitle, subFont, subBrush, new RectangleF(textLeft, mid, textW, Height - mid - 4f * s), sfNear);
    }
}

/// <summary>
/// 远程串流同乐卡片内的紧凑步骤行（圆徽章 + 短标题 + 1 行精简说明）。
/// </summary>
internal sealed class RemoteStepBadgeRow : Control
{
    private string _num = "1";
    private string _title = string.Empty;
    private string _desc = string.Empty;
    private Color _accentColor = UiTheme.SuccessGreen;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StepNum { get => _num; set { _num = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title { get => _title; set { _title = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Description { get => _desc; set { _desc = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get => _accentColor; set { _accentColor = value; Invalidate(); } }

    public RemoteStepBadgeRow()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CardBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 2f * s, Width - 1.5f, Height - 4f * s);
        using var path = UiTheme.CreateRoundedRect(rect, 8f * s);
        using var bg = new SolidBrush(UiTheme.SurfaceBg);
        g.FillPath(bg, path);
        using var border = new Pen(UiTheme.Divider, 1f);
        g.DrawPath(border, path);

        float badgeD = 22f * s;
        float badgeX = 11f * s;
        float badgeY = (Height - badgeD) / 2f;
        var badgeRect = new RectangleF(badgeX, badgeY, badgeD, badgeD);
        using var badgeBg = new SolidBrush(UiTheme.WithAlpha(_accentColor, 40));
        g.FillEllipse(badgeBg, badgeRect);
        using var numFont = new Font(UiTheme.FontFamilyName, 8.6f, FontStyle.Bold);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var numBrush = new SolidBrush(_accentColor);
        g.DrawString(_num, numFont, numBrush, badgeRect, sfCenter);

        float textLeft = badgeRect.Right + 10f * s;
        float textW = Math.Max(40f * s, Width - textLeft - 10f * s);
        float mid = Height / 2f;

        using var titleFont = new Font(UiTheme.FontFamilyName, 8.7f, FontStyle.Bold);
        using var descFont = new Font(UiTheme.FontFamilyName, 7.8f, FontStyle.Regular);
        using var sfNear = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
        using var descBrush = new SolidBrush(UiTheme.TextSecondary);
        g.DrawString(_title, titleFont, titleBrush, new RectangleF(textLeft, 4f * s, textW, mid - 3f * s), sfNear);
        g.DrawString(_desc, descFont, descBrush, new RectangleF(textLeft, mid, textW, Height - mid - 4f * s), sfNear);
    }
}
