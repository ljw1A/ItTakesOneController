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

internal enum RemoteNodeIcon
{
    LocalKbm,
    Gamepad,
    RemoteStream,
    NativeKbm
}

/// <summary>
/// 远程串流同乐图形化信号流卡片：矢量图标节点 + 连线箭头 + 底部精简状态胶囊（无文字墙）。
/// </summary>
internal sealed class RemoteFlowHeroCard : Control
{
    private RemoteNodeIcon _leftIcon = RemoteNodeIcon.LocalKbm;
    private RemoteNodeIcon _rightIcon = RemoteNodeIcon.Gamepad;
    private string _leftLabel = "本地键鼠";
    private string _rightLabel = "手柄 #1";
    private string _statusText = "未开启";
    private bool _isLive;
    private bool _isEnabled;
    private Color _accentColor = UiTheme.CodyBlue;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public RemoteNodeIcon LeftIcon { get => _leftIcon; set { if (_leftIcon != value) { _leftIcon = value; Invalidate(); } } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public RemoteNodeIcon RightIcon { get => _rightIcon; set { if (_rightIcon != value) { _rightIcon = value; Invalidate(); } } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string LeftLabel { get => _leftLabel; set { if (_leftLabel != value) { _leftLabel = value; Invalidate(); } } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string RightLabel { get => _rightLabel; set { if (_rightLabel != value) { _rightLabel = value; Invalidate(); } } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get => _accentColor; set { if (_accentColor != value) { _accentColor = value; Invalidate(); } } }

    public RemoteFlowHeroCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;
    }

    public void UpdateStatus(string statusText, bool isEnabled, bool isLive)
    {
        if (_statusText == statusText && _isEnabled == isEnabled && _isLive == isLive)
            return;

        _statusText = statusText;
        _isEnabled = isEnabled;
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
        var cardRect = new RectangleF(0.5f, 1f * s, Width - 1.5f, Height - 2.5f * s);
        Color cardFill = _isLive
            ? UiTheme.Blend(UiTheme.InputBg, _accentColor, 0.08f)
            : UiTheme.InputBg;
        Color cardBorder = _isLive
            ? UiTheme.WithAlpha(_accentColor, 150)
            : (_isEnabled ? UiTheme.WithAlpha(_accentColor, 65) : UiTheme.BorderSubtle);

        using (var path = UiTheme.CreateRoundedRect(cardRect, 11f * s))
        using (var bg = new SolidBrush(cardFill))
        using (var pen = new Pen(cardBorder, _isLive ? 1.25f * s : 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(pen, path);
        }

        // 上半区：对称信号流图示（左节点 → 箭头 → 右节点）
        float pillH = 24f * s;
        float bottomPad = 12f * s;
        float topAreaH = Math.Max(46f * s, cardRect.Height - pillH - bottomPad - 12f * s);

        float nodeW = Math.Min(108f * s, (cardRect.Width - 88f * s) / 2f);
        float nodeH = Math.Min(64f * s, topAreaH - 10f * s);
        float arrowSpan = Math.Min(64f * s, Math.Max(36f * s, cardRect.Width - nodeW * 2f - 40f * s));
        float totalW = nodeW * 2f + arrowSpan;
        float startX = cardRect.X + (cardRect.Width - totalW) / 2f;
        float nodeY = cardRect.Y + 8f * s + (topAreaH - nodeH) / 2f;

        var leftRect = new RectangleF(startX, nodeY, nodeW, nodeH);
        var rightRect = new RectangleF(startX + nodeW + arrowSpan, nodeY, nodeW, nodeH);

        DrawEndpointNode(g, leftRect, _leftIcon, _leftLabel, highlight: false, s);
        DrawEndpointNode(g, rightRect, _rightIcon, _rightLabel, highlight: _isLive || _isEnabled, s);
        DrawFlowArrow(g, leftRect.Right + 8f * s, rightRect.Left - 8f * s, nodeY + nodeH / 2f, s);

        // 下半区：居中极简状态胶囊
        using var pillFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Bold);
        var textSz = g.MeasureString(_statusText, pillFont);
        float dotD = 7f * s;
        float pillW = Math.Min(cardRect.Width - 24f * s, Math.Max(92f * s, textSz.Width + dotD + 26f * s));
        float pillX = cardRect.X + (cardRect.Width - pillW) / 2f;
        float pillY = cardRect.Bottom - bottomPad - pillH;
        var pillRect = new RectangleF(pillX, pillY, pillW, pillH);

        Color dotColor = _isLive ? _accentColor : (_isEnabled ? UiTheme.TextSecondary : UiTheme.TextMuted);
        Color pillFill = _isLive ? UiTheme.WithAlpha(_accentColor, 34) : UiTheme.SurfaceBg;
        Color pillBorder = _isLive ? UiTheme.WithAlpha(_accentColor, 130) : UiTheme.BorderSubtle;
        Color pillText = _isLive ? _accentColor : (_isEnabled ? UiTheme.TextPrimary : UiTheme.TextMuted);

        using (var pPath = UiTheme.CreateRoundedRect(pillRect, pillH / 2f))
        using (var pBg = new SolidBrush(pillFill))
        using (var pPen = new Pen(pillBorder, 1f))
        {
            g.FillPath(pBg, pPath);
            g.DrawPath(pPen, pPath);
        }

        float innerW = dotD + 6f * s + textSz.Width;
        float contentX = pillRect.X + (pillRect.Width - innerW) / 2f;
        if (_isLive)
        {
            using var halo = new SolidBrush(UiTheme.WithAlpha(_accentColor, 65));
            g.FillEllipse(halo, contentX - 2.5f * s, pillRect.Y + (pillH - dotD) / 2f - 2.5f * s, dotD + 5f * s, dotD + 5f * s);
        }
        using (var dotBrush = new SolidBrush(dotColor))
            g.FillEllipse(dotBrush, contentX, pillRect.Y + (pillH - dotD) / 2f, dotD, dotD);

        using var sfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var txtBrush = new SolidBrush(pillText);
        g.DrawString(_statusText, pillFont, txtBrush, new RectangleF(contentX + dotD + 6f * s, pillRect.Y, textSz.Width + 6f * s, pillH), sfNear);
    }

    private void DrawEndpointNode(Graphics g, RectangleF r, RemoteNodeIcon icon, string label, bool highlight, float s)
    {
        Color fill = highlight && _isLive
            ? UiTheme.Blend(UiTheme.SurfaceBg, _accentColor, 0.16f)
            : UiTheme.SurfaceBg;
        Color border = highlight
            ? UiTheme.WithAlpha(_accentColor, _isLive ? 170 : 95)
            : UiTheme.Divider;
        Color iconColor = highlight ? _accentColor : (_isEnabled ? UiTheme.TextSecondary : UiTheme.TextMuted);
        Color textColor = highlight ? UiTheme.TextPrimary : (_isEnabled ? UiTheme.TextSecondary : UiTheme.TextMuted);

        using (var path = UiTheme.CreateRoundedRect(r, 9f * s))
        using (var bg = new SolidBrush(fill))
        using (var pen = new Pen(border, 1f))
        {
            g.FillPath(bg, path);
            g.DrawPath(pen, path);
        }

        float iconCenterX = r.X + r.Width / 2f;
        float iconCenterY = r.Y + r.Height * 0.38f;
        DrawVectorIcon(g, icon, iconCenterX, iconCenterY, iconColor, s);

        using var lblFont = new Font(UiTheme.FontFamilyName, 8.1f, highlight ? FontStyle.Bold : FontStyle.Regular);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var brush = new SolidBrush(textColor);
        g.DrawString(label, lblFont, brush, new RectangleF(r.X + 4f * s, r.Y + r.Height * 0.62f, r.Width - 8f * s, r.Height * 0.34f), sf);
    }

    private void DrawFlowArrow(Graphics g, float x1, float x2, float cy, float s)
    {
        Color lineColor = _isLive
            ? _accentColor
            : (_isEnabled ? UiTheme.WithAlpha(_accentColor, 120) : UiTheme.WithAlpha(UiTheme.TextMuted, 130));

        using var pen = new Pen(lineColor, (_isLive ? 2.0f : 1.5f) * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        if (!_isLive)
            pen.DashStyle = DashStyle.Dash;

        g.DrawLine(pen, x1, cy, x2 - 4f * s, cy);

        // 箭头三角
        float ah = 4.5f * s;
        float aw = 6.5f * s;
        var pts = new[]
        {
            new PointF(x2, cy),
            new PointF(x2 - aw, cy - ah),
            new PointF(x2 - aw, cy + ah)
        };
        using var arrowBrush = new SolidBrush(lineColor);
        g.FillPolygon(arrowBrush, pts);

        // 活跃时中间加一颗微光脉冲点
        if (_isLive)
        {
            float mx = (x1 + x2 - aw) / 2f;
            float r = 3f * s;
            using var glow = new SolidBrush(UiTheme.WithAlpha(_accentColor, 85));
            g.FillEllipse(glow, mx - r * 1.9f, cy - r * 1.9f, r * 3.8f, r * 3.8f);
            using var dot = new SolidBrush(_accentColor);
            g.FillEllipse(dot, mx - r, cy - r, r * 2f, r * 2f);
        }
    }

    private static void DrawVectorIcon(Graphics g, RemoteNodeIcon icon, float cx, float cy, Color color, float s)
    {
        using var pen = new Pen(color, 1.5f * s) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new SolidBrush(color);

        switch (icon)
        {
            case RemoteNodeIcon.LocalKbm:
            case RemoteNodeIcon.NativeKbm:
            {
                // 简洁键盘轮廓 + 右侧小鼠标轮廓
                var kbd = new RectangleF(cx - 16f * s, cy - 6.5f * s, 21f * s, 13f * s);
                using (var kp = UiTheme.CreateRoundedRect(kbd, 2.5f * s))
                    g.DrawPath(pen, kp);
                // 键帽点阵
                for (int i = 0; i < 4; i++)
                    g.FillRectangle(fill, kbd.X + (3.2f + i * 4.2f) * s, kbd.Y + 3.4f * s, 2.2f * s, 2f * s);
                g.FillRectangle(fill, kbd.X + 5.5f * s, kbd.Y + 8.2f * s, 10f * s, 2f * s);

                var mouse = new RectangleF(cx + 8.5f * s, cy - 6.5f * s, 8.5f * s, 13f * s);
                using (var mp = UiTheme.CreateRoundedRect(mouse, 4.2f * s))
                    g.DrawPath(pen, mp);
                g.DrawLine(pen, mouse.X + mouse.Width / 2f, mouse.Y + 2.5f * s, mouse.X + mouse.Width / 2f, mouse.Y + 5.5f * s);
                break;
            }
            case RemoteNodeIcon.Gamepad:
            {
                // 简洁 Xbox 手柄轮廓
                var body = new RectangleF(cx - 14f * s, cy - 7.5f * s, 28f * s, 15f * s);
                using (var bp = UiTheme.CreateRoundedRect(body, 6.8f * s))
                    g.DrawPath(pen, bp);
                // 左侧十字键
                g.DrawLine(pen, cx - 8.5f * s, cy, cx - 3.5f * s, cy);
                g.DrawLine(pen, cx - 6f * s, cy - 2.5f * s, cx - 6f * s, cy + 2.5f * s);
                // 右侧两颗按键点
                g.FillEllipse(fill, cx + 4.5f * s, cy - 3.2f * s, 2.8f * s, 2.8f * s);
                g.FillEllipse(fill, cx + 7.5f * s, cy + 0.3f * s, 2.8f * s, 2.8f * s);
                break;
            }
            case RemoteNodeIcon.RemoteStream:
            {
                // 简洁信号波纹 + 中心节点（代表远程串流接入）
                g.FillEllipse(fill, cx - 2.8f * s, cy + 2.5f * s, 5.6f * s, 5.6f * s);
                g.DrawArc(pen, cx - 8f * s, cy - 3f * s, 16f * s, 16f * s, 225, 90);
                g.DrawArc(pen, cx - 13.5f * s, cy - 8.5f * s, 27f * s, 27f * s, 225, 90);
                break;
            }
        }
    }
}

/// <summary>
/// 远程串流右侧特性胶囊条（与左侧 DualSlotPreviewBar 像素级水平对齐，零长句）。
/// </summary>
internal sealed class RemoteTraitChipBar : Control
{
    private string _caption = "通道特性";
    private string[] _chips = ["SendInput", "不抢光标", "选键盘图标"];
    private bool _firstLit;
    private bool _enabled;
    private Color _accentColor = UiTheme.SuccessGreen;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Caption { get => _caption; set { if (_caption != value) { _caption = value; Invalidate(); } } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get => _accentColor; set { if (_accentColor != value) { _accentColor = value; Invalidate(); } } }

    public RemoteTraitChipBar()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;
    }

    public void UpdateState(bool enabled, bool sendInputLive, string chip1 = "SendInput", string chip2 = "不抢光标", string chip3 = "选键盘图标")
    {
        if (_enabled == enabled && _firstLit == sendInputLive
            && _chips[0] == chip1 && _chips[1] == chip2 && _chips[2] == chip3)
            return;

        _enabled = enabled;
        _firstLit = sendInputLive;
        _chips = [chip1, chip2, chip3];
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
        using var bgPath = UiTheme.CreateRoundedRect(rect, 8f * s);
        using var bg = new SolidBrush(UiTheme.SurfaceBg);
        g.FillPath(bg, bgPath);
        using var border = new Pen(UiTheme.Divider, 1f);
        g.DrawPath(border, bgPath);

        float padX = 10f * s;
        float labelW = 56f * s;
        using var lblFont = new Font(UiTheme.FontFamilyName, 7.9f, FontStyle.Regular);
        using var chipFont = new Font(UiTheme.FontFamilyName, 7.9f, FontStyle.Bold);
        using var sfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var lblBrush = new SolidBrush(UiTheme.TextMuted);
        g.DrawString(_caption, lblFont, lblBrush, new RectangleF(padX, rect.Y, labelW, rect.Height), sfNear);

        float areaLeft = padX + labelW + 4f * s;
        float areaW = Math.Max(60f * s, Width - padX - areaLeft);
        float gap = 6f * s;
        float chipW = (areaW - gap * 2f) / 3f;
        float chipH = Math.Min(rect.Height - 8f * s, 24f * s);
        float chipY = rect.Y + (rect.Height - chipH) / 2f;

        for (int i = 0; i < 3; i++)
        {
            bool lit = i == 0 ? _firstLit : false;
            var cr = new RectangleF(areaLeft + (chipW + gap) * i, chipY, chipW, chipH);
            using var path = UiTheme.CreateRoundedRect(cr, 6f * s);
            using var cbg = new SolidBrush(lit ? UiTheme.WithAlpha(_accentColor, 44) : UiTheme.InputBg);
            g.FillPath(cbg, path);
            using var cpen = new Pen(lit ? UiTheme.WithAlpha(_accentColor, 175) : UiTheme.BorderSubtle, 1f);
            g.DrawPath(cpen, path);
            Color txtColor = lit ? UiTheme.TextPrimary : (_enabled ? UiTheme.TextSecondary : UiTheme.TextMuted);
            using var ctxt = new SolidBrush(txtColor);
            g.DrawString(_chips[i], chipFont, ctxt, cr, sfCenter);
        }
    }
}
