using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ItTakesOneController.Config;

namespace ItTakesOneController.UI;

/// <summary>
/// 抗锯齿圆角暗色卡片容器，原生支持顶部色条标题与分割线。
/// </summary>
internal sealed class RoundedCard : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = UiTheme.CardBg;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = UiTheme.BorderSubtle;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius { get; set; } = 12f;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HeaderTitle { get; set; } = string.Empty;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HeaderAccent { get; set; } = UiTheme.CodyBlue;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowHeaderDivider { get; set; } = true;

    public RoundedCard()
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
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        float r = CornerRadius * s;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, r);
        using var fill = new SolidBrush(FillColor);
        g.FillPath(fill, path);

        using var border = new Pen(BorderColor, 1f);
        g.DrawPath(border, path);

        if (!string.IsNullOrEmpty(HeaderTitle))
        {
            float padX = 16f * s;
            float headerH = 38f * s;
            var barRect = new RectangleF(padX, 12f * s, 3.5f * s, 15f * s);
            using var barPath = UiTheme.CreateRoundedRect(barRect, 2f * s);
            using var barBrush = new SolidBrush(HeaderAccent);
            g.FillPath(barBrush, barPath);

            using var titleFont = new Font(UiTheme.FontFamilyName, 9.6f, FontStyle.Bold);
            using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(HeaderTitle, titleFont, titleBrush, new RectangleF(padX + 10f * s, 2f * s, Width - padX * 2f - 10f * s, headerH - 4f * s), sf);

            if (ShowHeaderDivider)
            {
                using var divPen = new Pen(UiTheme.Divider, 1f);
                g.DrawLine(divPen, padX, headerH, Width - padX, headerH);
            }
        }

        base.OnPaint(e);
    }
}

/// <summary>
/// 现代圆角动作按钮，支持 Primary（醒目主操作）与 Secondary（克制暗色描边），右侧可选带快捷键键帽。
/// </summary>
internal sealed class ModernButton : Control
{
    private bool _hovered;
    private bool _pressed;
    private string _hotkeyHint = string.Empty;
    private bool _isPrimary;
    private bool _isActive;
    private bool _showLeadingDot = true;
    private bool _useElevatedSurface;
    private Color _accentColor = UiTheme.CodyBlue;
    private Color _hoverAccentColor = UiTheme.CodyBlue;
    private float _cornerRadius = 10f;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HotkeyHint
    {
        get => _hotkeyHint;
        set { if (_hotkeyHint != value) { _hotkeyHint = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsPrimary
    {
        get => _isPrimary;
        set { if (_isPrimary != value) { _isPrimary = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActive
    {
        get => _isActive;
        set { if (_isActive != value) { _isActive = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowLeadingDot
    {
        get => _showLeadingDot;
        set { if (_showLeadingDot != value) { _showLeadingDot = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool UseElevatedSurface
    {
        get => _useElevatedSurface;
        set { if (_useElevatedSurface != value) { _useElevatedSurface = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor
    {
        get => _accentColor;
        set { if (_accentColor != value) { _accentColor = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color HoverAccentColor
    {
        get => _hoverAccentColor;
        set { if (_hoverAccentColor != value) { _hoverAccentColor = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float CornerRadius
    {
        get => _cornerRadius;
        set { _cornerRadius = value; Invalidate(); }
    }

    public ModernButton()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        Font = new Font(UiTheme.FontFamilyName, 9.2f, FontStyle.Bold);
        ForeColor = UiTheme.TextPrimary;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_pressed) { _pressed = false; Invalidate(); }
        base.OnMouseUp(e);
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
        float r = _cornerRadius * s;
        var rect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);

        Color fillColor;
        Color borderColor;
        Color textColor;

        if (_isPrimary)
        {
            fillColor = _pressed
                ? UiTheme.Blend(_hoverAccentColor, Color.Black, 0.14f)
                : (_hovered ? _hoverAccentColor : _accentColor);
            borderColor = UiTheme.Blend(fillColor, Color.White, 0.14f);
            textColor = Color.White;
        }
        else if (_isActive)
        {
            var activeBase = UiTheme.Blend(UiTheme.CardBg, _accentColor, 0.22f);
            fillColor = _pressed
                ? UiTheme.Blend(activeBase, _accentColor, 0.12f)
                : (_hovered ? UiTheme.Blend(activeBase, _accentColor, 0.08f) : activeBase);
            borderColor = _accentColor;
            textColor = UiTheme.TextPrimary;
        }
        else
        {
            var idleBg = _useElevatedSurface ? UiTheme.CardElevatedBg : UiTheme.CardBg;
            fillColor = _pressed ? UiTheme.PressedBg : (_hovered ? UiTheme.HoverBg : idleBg);
            borderColor = _hovered ? UiTheme.Blend(UiTheme.BorderStrong, _accentColor, 0.45f) : UiTheme.BorderSubtle;
            textColor = UiTheme.TextPrimary;
        }

        using var path = UiTheme.CreateRoundedRect(rect, r);
        using var bgBrush = new SolidBrush(fillColor);
        g.FillPath(bgBrush, path);

        using var borderPen = new Pen(borderColor, _isActive ? 1.4f * s : 1f);
        g.DrawPath(borderPen, path);

        bool compact = Width < 148f * s;
        float padX = (compact ? 9f : 13f) * s;
        float contentLeft = padX;
        float contentRight = Width - padX;

        // Secondary 按钮左侧小色点指示器
        if (!_isPrimary && _showLeadingDot)
        {
            float dotSize = 7f * s;
            float dotY = (Height - dotSize) / 2f;
            using var dotBrush = new SolidBrush(_isActive ? _accentColor : UiTheme.Blend(UiTheme.TextMuted, _accentColor, 0.55f));
            g.FillEllipse(dotBrush, contentLeft, dotY, dotSize, dotSize);
            contentLeft += dotSize + (compact ? 6f : 8f) * s;
        }

        // 右侧快捷键小键帽
        if (!string.IsNullOrEmpty(_hotkeyHint))
        {
            using var keyFont = new Font(UiTheme.MonoFontFamilyName, compact ? 7.9f : 8.2f, FontStyle.Bold);
            var keySize = g.MeasureString(_hotkeyHint, keyFont);
            float pillPadX = (compact ? 5.5f : 7f) * s;
            float pillW = keySize.Width + pillPadX * 2f;
            float pillH = Math.Min(Height - 12f * s, Math.Max(20f * s, keySize.Height + 3f * s));
            var pillRect = new RectangleF(contentRight - pillW, (Height - pillH) / 2f, pillW, pillH);

            Color pillFill = _isPrimary
                ? UiTheme.WithAlpha(Color.Black, 65)
                : (_isActive ? UiTheme.WithAlpha(_accentColor, 46) : UiTheme.SurfaceBg);
            Color pillBorder = _isPrimary
                ? UiTheme.WithAlpha(Color.White, 45)
                : (_isActive ? UiTheme.WithAlpha(_accentColor, 145) : UiTheme.BorderStrong);
            Color pillText = _isPrimary
                ? Color.FromArgb(240, 248, 255)
                : (_isActive ? _accentColor : UiTheme.TextSecondary);

            using var pillPath = UiTheme.CreateRoundedRect(pillRect, 6f * s);
            using var pillBg = new SolidBrush(pillFill);
            g.FillPath(pillBg, pillPath);
            using var pillPen = new Pen(pillBorder, 1f);
            g.DrawPath(pillPen, pillPath);

            using var sfKey = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var keyBrush = new SolidBrush(pillText);
            g.DrawString(_hotkeyHint, keyFont, keyBrush, pillRect, sfKey);

            contentRight = pillRect.Left - (compact ? 5f : 7f) * s;
        }

        var textRect = new RectangleF(contentLeft, 0, Math.Max(10f, contentRight - contentLeft), Height);
        bool centerText = string.IsNullOrEmpty(_hotkeyHint) && (_isPrimary || !_showLeadingDot);
        using var sf = new StringFormat
        {
            Alignment = centerText ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var textBrush = new SolidBrush(textColor);
        g.DrawString(Text, Font, textBrush, textRect, sf);
    }
}

/// <summary>
/// 现代分段式导航切换栏（Segmented Tabs）。
/// </summary>
internal sealed class SegmentedTabBar : Control
{
    private string[] _tabs = ["实时监控", "手感与选项", "键位与指引"];
    private int _selectedIndex;
    private int _hoverIndex = -1;

    public event EventHandler? SelectedIndexChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string[] Tabs
    {
        get => _tabs;
        set { _tabs = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = Math.Clamp(value, 0, Math.Max(0, _tabs.Length - 1));
            if (_selectedIndex == clamped) return;
            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public SegmentedTabBar()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        Font = new Font(UiTheme.FontFamilyName, 9.2f, FontStyle.Bold);
    }

    private int HitTestTab(int x)
    {
        if (_tabs.Length == 0 || Width <= 0) return -1;
        float s = UiTheme.GetScale(this);
        float pad = 4f * s;
        float innerW = Width - pad * 2f;
        float tabW = innerW / _tabs.Length;
        int idx = (int)((x - pad) / tabW);
        return idx >= 0 && idx < _tabs.Length ? idx : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = HitTestTab(e.X);
        if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int idx = HitTestTab(e.X);
            if (idx >= 0) SelectedIndex = idx;
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var outerPath = UiTheme.CreateRoundedRect(outer, 10f * s);
        using var outerBg = new SolidBrush(UiTheme.CardBg);
        g.FillPath(outerBg, outerPath);
        using var outerBorder = new Pen(UiTheme.BorderSubtle, 1f);
        g.DrawPath(outerBorder, outerPath);

        if (_tabs.Length == 0) return;

        float pad = 4f * s;
        float tabW = (Width - pad * 2f) / _tabs.Length;
        float tabH = Height - pad * 2f;

        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var regularFont = new Font(UiTheme.FontFamilyName, 9.2f, FontStyle.Regular);

        for (int i = 0; i < _tabs.Length; i++)
        {
            var tabRect = new RectangleF(pad + i * tabW + 1f * s, pad, tabW - 2f * s, tabH);
            bool selected = i == _selectedIndex;
            bool hovered = i == _hoverIndex;

            if (selected)
            {
                using var selPath = UiTheme.CreateRoundedRect(tabRect, 7f * s);
                using var selBg = new SolidBrush(UiTheme.SurfaceBg);
                g.FillPath(selBg, selPath);
                using var selBorder = new Pen(UiTheme.BorderStrong, 1f);
                g.DrawPath(selBorder, selPath);

                // 底部精致主题色短光条
                float barW = Math.Min(28f * s, tabRect.Width * 0.35f);
                float barH = 2.4f * s;
                var barRect = new RectangleF(tabRect.X + (tabRect.Width - barW) / 2f, tabRect.Bottom - barH - 1.5f * s, barW, barH);
                using var barPath = UiTheme.CreateRoundedRect(barRect, barH / 2f);
                using var barBrush = new SolidBrush(UiTheme.CodyBlue);
                g.FillPath(barBrush, barPath);
            }
            else if (hovered)
            {
                using var hovPath = UiTheme.CreateRoundedRect(tabRect, 7f * s);
                using var hovBg = new SolidBrush(UiTheme.WithAlpha(UiTheme.HoverBg, 140));
                g.FillPath(hovBg, hovPath);
            }

            using var textBrush = new SolidBrush(selected ? UiTheme.TextPrimary : (hovered ? UiTheme.TextPrimary : UiTheme.TextSecondary));
            g.DrawString(_tabs[i], selected ? Font : regularFont, textBrush, tabRect, sf);
        }
    }
}

/// <summary>
/// 现代化一体化自绘滑块行（标题 + 简短说明 + 高亮数值 + 细圆角滑轨与圆形滑钮）。
/// </summary>
internal sealed class ModernSliderRow : Control
{
    private int _minimum;
    private int _maximum = 100;
    private int _value = 50;
    private bool _dragging;
    private bool _hovered;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private Func<int, string> _formatter = v => v.ToString();

    public event EventHandler? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title;
        set { _title = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum
    {
        get => _minimum;
        set { _minimum = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set { _maximum = Math.Max(_minimum + 1, value); Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<int, string> ValueFormatter
    {
        get => _formatter;
        set { _formatter = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get; set; } = UiTheme.CodyBlue;

    public ModernSliderRow()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
    }

    private (float Left, float Right, float TrackY) GetTrackGeometry()
    {
        float s = UiTheme.GetScale(this);
        float pad = 10f * s;
        float left = pad;
        float right = Math.Max(left + 20f, Width - pad);
        float trackY = Height - 17f * s;
        return (left, right, trackY);
    }

    private void UpdateValueFromX(int mouseX)
    {
        var (left, right, _) = GetTrackGeometry();
        float ratio = Math.Clamp((mouseX - left) / Math.Max(1f, right - left), 0f, 1f);
        Value = _minimum + (int)Math.Round(ratio * (_maximum - _minimum));
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            _dragging = true;
            Capture = true;
            UpdateValueFromX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging)
        {
            UpdateValueFromX(e.X);
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Invalidate();
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int step = Math.Max(1, (_maximum - _minimum) / 40);
        Value += e.Delta > 0 ? step : -step;
        base.OnMouseWheel(e);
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
        var (left, right, trackY) = GetTrackGeometry();

        using var titleFont = new Font(UiTheme.FontFamilyName, 9.2f, FontStyle.Bold);
        using var subFont = new Font(UiTheme.FontFamilyName, 8.0f, FontStyle.Regular);
        using var valFont = new Font(UiTheme.MonoFontFamilyName, 9.6f, FontStyle.Bold);

        // 顶部左侧：标题 + 简短说明
        float topY = 5f * s;
        using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
        g.DrawString(_title, titleFont, titleBrush, left - 2f * s, topY);

        if (!string.IsNullOrEmpty(_subtitle))
        {
            var titleSize = g.MeasureString(_title, titleFont);
            using var subBrush = new SolidBrush(UiTheme.TextMuted);
            g.DrawString(_subtitle, subFont, subBrush, left + titleSize.Width + 4f * s, topY + 2f * s);
        }

        // 顶部右侧：数值胶囊
        string valText = _formatter(_value);
        using var sfVal = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near };
        using var valBrush = new SolidBrush(AccentColor);
        g.DrawString(valText, valFont, valBrush, new RectangleF(left, topY, right - left + 2f * s, 22f * s), sfVal);

        // 轨道底槽
        float trackH = 5f * s;
        var trackRect = new RectangleF(left, trackY - trackH / 2f, right - left, trackH);
        using var trackPath = UiTheme.CreateRoundedRect(trackRect, trackH / 2f);
        using var trackBg = new SolidBrush(UiTheme.SurfaceBg);
        g.FillPath(trackBg, trackPath);

        // 填充进度
        float ratio = (_value - _minimum) / (float)Math.Max(1, _maximum - _minimum);
        float fillW = Math.Max(trackH, (right - left) * ratio);
        var fillRect = new RectangleF(left, trackY - trackH / 2f, fillW, trackH);
        using var fillPath = UiTheme.CreateRoundedRect(fillRect, trackH / 2f);
        using var fillBrush = new SolidBrush(AccentColor);
        g.FillPath(fillBrush, fillPath);

        // 圆形滑钮
        float thumbX = left + (right - left) * ratio;
        float thumbRadius = (_dragging ? 8.5f : (_hovered ? 8f : 7f)) * s;

        if (_hovered || _dragging)
        {
            float glowR = thumbRadius + 4.5f * s;
            using var glowBrush = new SolidBrush(UiTheme.WithAlpha(AccentColor, _dragging ? 65 : 40));
            g.FillEllipse(glowBrush, thumbX - glowR, trackY - glowR, glowR * 2f, glowR * 2f);
        }

        using var thumbBrush = new SolidBrush(Color.White);
        g.FillEllipse(thumbBrush, thumbX - thumbRadius, trackY - thumbRadius, thumbRadius * 2f, thumbRadius * 2f);

        using var thumbBorder = new Pen(AccentColor, 2f * s);
        g.DrawEllipse(thumbBorder, thumbX - thumbRadius, trackY - thumbRadius, thumbRadius * 2f, thumbRadius * 2f);
    }
}

/// <summary>
/// 现代化拨动开关设置行（整行点击切换，支持主标题 + 极简浅灰说明 + 圆角 Toggle Switch）。
/// </summary>
internal sealed class ModernToggleRow : Control
{
    private bool _checked;
    private bool _hovered;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;

    public event EventHandler? CheckedChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title;
        set { _title = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Subtitle
    {
        get => _subtitle;
        set { _subtitle = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color OnColor { get; set; } = UiTheme.CodyBlue;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowTopDivider { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float ExtraRightReservedLogical { get; set; }

    public ModernToggleRow()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) Checked = !Checked;
        base.OnMouseDown(e);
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
        if (ShowTopDivider)
        {
            using var divPen = new Pen(UiTheme.Divider, 1f);
            g.DrawLine(divPen, 8f * s, 0.5f, Width - 8f * s, 0.5f);
        }

        if (_hovered)
        {
            float topOff = ShowTopDivider ? 3f * s : 1f * s;
            var hovRect = new RectangleF(0, topOff, Width - 1f, Height - topOff - 1f * s);
            using var hovPath = UiTheme.CreateRoundedRect(hovRect, 8f * s);
            using var hovBrush = new SolidBrush(UiTheme.WithAlpha(UiTheme.HoverBg, 130));
            g.FillPath(hovBrush, hovPath);
        }

        // 右侧拨动开关
        float swW = 38f * s;
        float swH = 20f * s;
        float swX = Width - swW - 8f * s;
        float swY = (Height - swH) / 2f;
        var swRect = new RectangleF(swX, swY, swW, swH);

        using var swPath = UiTheme.CreateRoundedRect(swRect, swH / 2f);
        using var swBg = new SolidBrush(_checked ? OnColor : UiTheme.SurfaceBg);
        g.FillPath(swBg, swPath);

        if (!_checked)
        {
            using var swBorder = new Pen(UiTheme.BorderStrong, 1f);
            g.DrawPath(swBorder, swPath);
        }

        float knobD = swH - 6f * s;
        float knobX = _checked ? swRect.Right - knobD - 3f * s : swRect.Left + 3f * s;
        float knobY = swRect.Top + 3f * s;
        using var knobBrush = new SolidBrush(_checked ? Color.White : UiTheme.TextSecondary);
        g.FillEllipse(knobBrush, knobX, knobY, knobD, knobD);

        // 左侧文字
        float textLeft = 8f * s;
        float textWidth = Math.Max(40f, swX - ExtraRightReservedLogical * s - textLeft - 10f * s);
        using var titleFont = new Font(UiTheme.FontFamilyName, 9.0f, FontStyle.Regular);
        using var subFont = new Font(UiTheme.FontFamilyName, 7.8f, FontStyle.Regular);
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        if (string.IsNullOrEmpty(_subtitle))
        {
            using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
            g.DrawString(_title, titleFont, titleBrush, new RectangleF(textLeft, 0, textWidth, Height), sf);
        }
        else
        {
            float mid = Height / 2f;
            using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
            using var subBrush = new SolidBrush(UiTheme.TextMuted);
            g.DrawString(_title, titleFont, titleBrush, new RectangleF(textLeft, 2f * s, textWidth, mid - 1f * s), sf);
            g.DrawString(_subtitle, subFont, subBrush, new RectangleF(textLeft, mid - 1f * s, textWidth, Height - mid - 1f * s), sf);
        }
    }
}

/// <summary>
/// 简洁的圆角状态胶囊徽章（如驱动状态）。
/// </summary>
internal sealed class StatusPill : Control
{
    private Color _dotColor = UiTheme.TextMuted;
    private Color _pillBg = UiTheme.CardBg;
    private Color _pillBorder = UiTheme.BorderSubtle;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color DotColor { get => _dotColor; set { _dotColor = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color PillBg { get => _pillBg; set { _pillBg = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color PillBorder { get => _pillBorder; set { _pillBorder = value; Invalidate(); } }

    public StatusPill()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        Font = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Bold);
        ForeColor = UiTheme.TextSecondary;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, rect.Height / 2f);
        using var bg = new SolidBrush(_pillBg);
        g.FillPath(bg, path);
        using var pen = new Pen(_pillBorder, 1f);
        g.DrawPath(pen, path);

        float dotD = 7.5f * s;
        float dotX = 11f * s;
        float dotY = (Height - dotD) / 2f;
        using var dotBrush = new SolidBrush(_dotColor);
        g.FillEllipse(dotBrush, dotX, dotY, dotD, dotD);

        float textX = dotX + dotD + 7f * s;
        var textRect = new RectangleF(textX, 0, Math.Max(10f, Width - textX - 10f * s), Height);
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var textBrush = new SolidBrush(ForeColor);
        g.DrawString(Text, Font, textBrush, textRect, sf);
    }
}

/// <summary>
/// 3 步防踩坑选人流程横向卡片。
/// </summary>
internal sealed class StepGuideCard : Control
{
    private (string Num, string Title, string Desc, Color Accent)[] _steps =
    [
        ("1", "先进选人界面", "保持自由鼠标，进「本地游玩 → 选择角色」", UiTheme.SuccessGreen),
        ("2", "按 F12 开启接管", "A/D 移左侧按空格选 P1，再按 Tab 选 P2", UiTheme.CodyBlue),
        ("3", "确认双柄图标", "确保两人均显示手柄图标，按 Esc 可释放鼠标", UiTheme.MayOrange)
    ];

    public void Configure((string Num, string Title, string Desc, Color Accent)[] steps)
    {
        _steps = steps;
        Invalidate();
    }

    public StepGuideCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, 12f * s);
        using var bg = new SolidBrush(UiTheme.CardBg);
        g.FillPath(bg, path);
        using var border = new Pen(UiTheme.BorderSubtle, 1f);
        g.DrawPath(border, path);

        float padX = 16f * s;
        float padY = 12f * s;
        float gap = 14f * s;
        float colW = (Width - padX * 2f - gap * 2f) / 3f;
        float colH = Height - padY * 2f;

        using var numFont = new Font(UiTheme.FontFamilyName, 9f, FontStyle.Bold);
        using var titleFont = new Font(UiTheme.FontFamilyName, 9.4f, FontStyle.Bold);
        using var descFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Regular);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        for (int i = 0; i < _steps.Length; i++)
        {
            var (num, title, desc, accent) = _steps[i];
            float x = padX + i * (colW + gap);
            var cellRect = new RectangleF(x, padY, colW, colH);

            using var cellPath = UiTheme.CreateRoundedRect(cellRect, 9f * s);
            using var cellBg = new SolidBrush(UiTheme.CardElevatedBg);
            g.FillPath(cellBg, cellPath);
            using var cellPen = new Pen(UiTheme.WithAlpha(accent, 70), 1f);
            g.DrawPath(cellPen, cellPath);

            float badgeD = 22f * s;
            var badgeRect = new RectangleF(x + 11f * s, padY + 10f * s, badgeD, badgeD);
            using var badgeBg = new SolidBrush(UiTheme.WithAlpha(accent, 42));
            g.FillEllipse(badgeBg, badgeRect);
            using var numBrush = new SolidBrush(accent);
            g.DrawString(num, numFont, numBrush, badgeRect, sfCenter);

            using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
            g.DrawString(title, titleFont, titleBrush, x + 11f * s + badgeD + 8f * s, padY + 11f * s);

            var descRect = new RectangleF(x + 12f * s, padY + 38f * s, colW - 24f * s, colH - 44f * s);
            using var descBrush = new SolidBrush(UiTheme.TextSecondary);
            g.DrawString(desc, descFont, descBrush, descRect);
        }
    }
}

internal readonly record struct KeyBindRowItem(
    BindableAction? Action,
    string Label,
    string KeyText,
    bool IsCustomized,
    bool IsReadOnly);

/// <summary>
/// 交互式键位映射分组卡片：支持悬停高亮、点击录入新键、闪烁等待态与可选右上角微型子页切换。
/// </summary>
internal sealed class InteractiveKeyMapCard : Control
{
    private string _title = string.Empty;
    private Color _accent = UiTheme.CodyBlue;
    private KeyBindRowItem[] _items = [];
    private BindableAction? _recordingAction;
    private string[] _headerTabs = [];
    private int _selectedHeaderTab;
    private int _hoverRowIndex = -1;
    private int _hoverHeaderTab = -1;
    private RectangleF[] _rowRects = [];
    private RectangleF[] _capRects = [];
    private RectangleF[] _headerTabRects = [];

    public event Action<BindableAction>? ActionClicked;
    public event Action<int>? HeaderTabChanged;
    public event Action? BlankAreaClicked;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedHeaderTab
    {
        get => _selectedHeaderTab;
        set
        {
            if (_selectedHeaderTab != value)
            {
                _selectedHeaderTab = value;
                Invalidate();
            }
        }
    }

    public void Configure(
        string title,
        Color accent,
        KeyBindRowItem[] items,
        BindableAction? recordingAction,
        string[]? headerTabs = null,
        int selectedHeaderTab = 0)
    {
        _title = title;
        _accent = accent;
        _items = items;
        _recordingAction = recordingAction;
        _headerTabs = headerTabs ?? [];
        _selectedHeaderTab = selectedHeaderTab;
        Invalidate();
    }

    public bool IsScreenPointOverRecordingKeycap(Point screenPt)
    {
        if (_recordingAction is null || !Visible || IsDisposed) return false;
        Point client = PointToClient(screenPt);
        for (int i = 0; i < _items.Length && i < _capRects.Length; i++)
        {
            if (_items[i].Action == _recordingAction)
                return _capRects[i].Contains(client);
        }
        return false;
    }

    public InteractiveKeyMapCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int nextTab = -1;
        for (int i = 0; i < _headerTabRects.Length; i++)
        {
            if (_headerTabRects[i].Contains(e.Location))
            {
                nextTab = i;
                break;
            }
        }

        int nextRow = -1;
        if (nextTab < 0)
        {
            for (int i = 0; i < _rowRects.Length && i < _items.Length; i++)
            {
                if (!_items[i].IsReadOnly && _items[i].Action.HasValue && _rowRects[i].Contains(e.Location))
                {
                    nextRow = i;
                    break;
                }
            }
        }

        Cursor = (nextTab >= 0 || nextRow >= 0) ? Cursors.Hand : Cursors.Default;
        if (nextTab != _hoverHeaderTab || nextRow != _hoverRowIndex)
        {
            _hoverHeaderTab = nextTab;
            _hoverRowIndex = nextRow;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = Cursors.Default;
        if (_hoverRowIndex != -1 || _hoverHeaderTab != -1)
        {
            _hoverRowIndex = -1;
            _hoverHeaderTab = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        for (int i = 0; i < _headerTabRects.Length; i++)
        {
            if (_headerTabRects[i].Contains(e.Location))
            {
                if (_selectedHeaderTab != i)
                {
                    _selectedHeaderTab = i;
                    HeaderTabChanged?.Invoke(i);
                    Invalidate();
                }
                return;
            }
        }

        for (int i = 0; i < _rowRects.Length && i < _items.Length; i++)
        {
            if (!_items[i].IsReadOnly && _items[i].Action is BindableAction act && _rowRects[i].Contains(e.Location))
            {
                ActionClicked?.Invoke(act);
                return;
            }
        }

        BlankAreaClicked?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, 12f * s);
        using var bg = new SolidBrush(UiTheme.CardBg);
        g.FillPath(bg, path);
        using var border = new Pen(UiTheme.BorderSubtle, 1f);
        g.DrawPath(border, path);

        float padX = 14f * s;
        float headerH = 38f * s;

        // 标题左侧彩色细条
        var barRect = new RectangleF(padX, 12f * s, 3.5f * s, 15f * s);
        using var barPath = UiTheme.CreateRoundedRect(barRect, 2f * s);
        using var barBrush = new SolidBrush(_accent);
        g.FillPath(barBrush, barPath);

        using var titleFont = new Font(UiTheme.FontFamilyName, 9.3f, FontStyle.Bold);
        using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
        g.DrawString(_title, titleFont, titleBrush, padX + 10f * s, 10f * s);

        // 右上角可选微型切换胶囊（例如「热键 | 副手」）
        if (_headerTabs.Length > 0)
        {
            _headerTabRects = new RectangleF[_headerTabs.Length];
            float tabW = 42f * s;
            float tabH = 22f * s;
            float totalW = tabW * _headerTabs.Length + 4f * s;
            var groupRect = new RectangleF(Width - padX - totalW, (headerH - tabH) / 2f - 1f * s, totalW, tabH);
            using var gPath = UiTheme.CreateRoundedRect(groupRect, 7f * s);
            using var gBg = new SolidBrush(UiTheme.InputBg);
            g.FillPath(gBg, gPath);
            using var gPen = new Pen(UiTheme.BorderSubtle, 1f);
            g.DrawPath(gPen, gPath);

            using var tabFont = new Font(UiTheme.FontFamilyName, 7.8f, FontStyle.Bold);
            using var sfTab = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

            for (int i = 0; i < _headerTabs.Length; i++)
            {
                var tr = new RectangleF(groupRect.X + 2f * s + i * tabW, groupRect.Y + 2f * s, tabW, tabH - 4f * s);
                _headerTabRects[i] = tr;
                bool active = i == _selectedHeaderTab;
                bool hov = i == _hoverHeaderTab;
                if (active || hov)
                {
                    using var tp = UiTheme.CreateRoundedRect(tr, 5f * s);
                    using var tbg = new SolidBrush(active ? UiTheme.WithAlpha(_accent, 48) : UiTheme.HoverBg);
                    g.FillPath(tbg, tp);
                    if (active)
                    {
                        using var tpen = new Pen(UiTheme.WithAlpha(_accent, 155), 1f);
                        g.DrawPath(tpen, tp);
                    }
                }
                using var tb = new SolidBrush(active ? UiTheme.TextPrimary : UiTheme.TextMuted);
                g.DrawString(_headerTabs[i], tabFont, tb, tr, sfTab);
            }
        }
        else
        {
            _headerTabRects = [];
        }

        using var sepPen = new Pen(UiTheme.Divider, 1f);
        g.DrawLine(sepPen, padX, headerH, Width - padX, headerH);

        if (_items.Length == 0)
        {
            _rowRects = [];
            _capRects = [];
            return;
        }

        _rowRects = new RectangleF[_items.Length];
        _capRects = new RectangleF[_items.Length];

        float bodyTop = headerH + 6f * s;
        float bodyH = Height - bodyTop - 8f * s;
        float rowH = bodyH / _items.Length;
        bool compact = _items.Length >= 10;

        using var labelFont = new Font(UiTheme.FontFamilyName, compact ? 8.1f : 8.5f, FontStyle.Regular);
        using var keyFont = new Font(UiTheme.FontFamilyName, compact ? 7.7f : 8.0f, FontStyle.Bold);
        using var sfLabel = new StringFormat
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var sfKey = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        for (int i = 0; i < _items.Length; i++)
        {
            var item = _items[i];
            float y = bodyTop + i * rowH;
            var rowRect = new RectangleF(padX - 4f * s, y + 1f * s, Width - (padX - 4f * s) * 2f, rowH - 2f * s);
            _rowRects[i] = rowRect;

            bool isRecording = !item.IsReadOnly && item.Action.HasValue && _recordingAction == item.Action;
            bool isHover = !item.IsReadOnly && i == _hoverRowIndex;

            if (isRecording || isHover)
            {
                using var rPath = UiTheme.CreateRoundedRect(rowRect, 7f * s);
                Color rFill = isRecording
                    ? UiTheme.WithAlpha(UiTheme.AmberWarn, 24)
                    : UiTheme.WithAlpha(UiTheme.SurfaceBg, 150);
                using var rBg = new SolidBrush(rFill);
                g.FillPath(rBg, rPath);
            }

            string capText = isRecording ? "请按键..." : item.KeyText;
            var keySize = g.MeasureString(capText, keyFont);
            float capW = Math.Min(Width * 0.44f, Math.Max(compact ? 58f * s : 64f * s, keySize.Width + 16f * s));
            float capH = Math.Min(rowH - 4f * s, compact ? 21f * s : 24f * s);
            var capRect = new RectangleF(Width - padX - capW, y + (rowH - capH) / 2f, capW, capH);
            _capRects[i] = capRect;

            Color capFill;
            Color capBorder;
            Color capTextColor;
            if (isRecording)
            {
                capFill = UiTheme.WithAlpha(UiTheme.AmberWarn, 48);
                capBorder = UiTheme.AmberWarn;
                capTextColor = UiTheme.AmberText;
            }
            else if (item.IsReadOnly)
            {
                capFill = UiTheme.InputBg;
                capBorder = UiTheme.Divider;
                capTextColor = UiTheme.TextMuted;
            }
            else if (item.IsCustomized)
            {
                capFill = UiTheme.WithAlpha(_accent, isHover ? 54 : 36);
                capBorder = UiTheme.WithAlpha(_accent, 185);
                capTextColor = UiTheme.TextPrimary;
            }
            else
            {
                capFill = isHover ? UiTheme.HoverBg : UiTheme.SurfaceBg;
                capBorder = isHover ? UiTheme.WithAlpha(_accent, 155) : UiTheme.BorderStrong;
                capTextColor = UiTheme.TextPrimary;
            }

            using (var capPath = UiTheme.CreateRoundedRect(capRect, 6f * s))
            using (var cBg = new SolidBrush(capFill))
            using (var cPen = new Pen(capBorder, isRecording ? 1.3f * s : 1f))
            {
                g.FillPath(cBg, capPath);
                g.DrawPath(cPen, capPath);
            }

            using var kBrush = new SolidBrush(capTextColor);
            g.DrawString(capText, keyFont, kBrush, capRect, sfKey);

            var lblRect = new RectangleF(padX, y, Math.Max(30f * s, capRect.Left - padX - 8f * s), rowH);
            Color lblColor = isRecording
                ? UiTheme.TextPrimary
                : (item.IsReadOnly ? UiTheme.TextMuted : (item.IsCustomized ? UiTheme.TextPrimary : UiTheme.TextSecondary));
            using var lBrush = new SolidBrush(lblColor);
            g.DrawString(item.Label, labelFont, lBrush, lblRect, sfLabel);
        }
    }
}

/// <summary>
/// 带键帽胶囊的键位速查分组卡片。
/// </summary>
internal sealed class KeyMapCard : Control
{
    private string _title = string.Empty;
    private Color _accent = UiTheme.CodyBlue;
    private (string Key, string Action)[] _items = [];

    public void Configure(string title, Color accent, (string Key, string Action)[] items)
    {
        _title = title;
        _accent = accent;
        _items = items;
        Invalidate();
    }

    public KeyMapCard()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using var parentBg = new SolidBrush(Parent?.BackColor ?? UiTheme.CanvasBg);
        e.Graphics.FillRectangle(parentBg, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, 12f * s);
        using var bg = new SolidBrush(UiTheme.CardBg);
        g.FillPath(bg, path);
        using var border = new Pen(UiTheme.BorderSubtle, 1f);
        g.DrawPath(border, path);

        float padX = 14f * s;
        float headerH = 38f * s;

        // 标题左侧彩色细条
        var barRect = new RectangleF(padX, 12f * s, 3.5f * s, 15f * s);
        using var barPath = UiTheme.CreateRoundedRect(barRect, 2f * s);
        using var barBrush = new SolidBrush(_accent);
        g.FillPath(barBrush, barPath);

        using var titleFont = new Font(UiTheme.FontFamilyName, 9.4f, FontStyle.Bold);
        using var titleBrush = new SolidBrush(UiTheme.TextPrimary);
        g.DrawString(_title, titleFont, titleBrush, padX + 10f * s, 10f * s);

        using var sepPen = new Pen(UiTheme.Divider, 1f);
        g.DrawLine(sepPen, padX, headerH, Width - padX, headerH);

        if (_items.Length == 0) return;

        float bodyTop = headerH + 8f * s;
        float bodyH = Height - bodyTop - 10f * s;
        float rowH = bodyH / _items.Length;

        using var keyFont = new Font(UiTheme.FontFamilyName, 8.0f, FontStyle.Bold);
        using var actionFont = new Font(UiTheme.FontFamilyName, 8.5f, FontStyle.Regular);
        using var sfKey = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var sfAct = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

        for (int i = 0; i < _items.Length; i++)
        {
            float y = bodyTop + i * rowH;
            var (keyText, actionText) = _items[i];

            var keySize = g.MeasureString(keyText, keyFont);
            float capW = Math.Min(Width * 0.50f, Math.Max(34f * s, keySize.Width + 14f * s));
            float capH = Math.Min(rowH - 4f * s, 23f * s);
            var capRect = new RectangleF(padX, y + (rowH - capH) / 2f, capW, capH);

            using var capPath = UiTheme.CreateRoundedRect(capRect, 6f * s);
            using var capBg = new SolidBrush(UiTheme.SurfaceBg);
            g.FillPath(capBg, capPath);
            using var capPen = new Pen(UiTheme.BorderStrong, 1f);
            g.DrawPath(capPen, capPath);

            using var keyBrush = new SolidBrush(UiTheme.TextPrimary);
            g.DrawString(keyText, keyFont, keyBrush, capRect, sfKey);

            var actRect = new RectangleF(capRect.Right + 6f * s, y, Width - padX - capRect.Right - 6f * s, rowH);
            using var actBrush = new SolidBrush(UiTheme.TextSecondary);
            g.DrawString(actionText, actionFont, actBrush, actRect, sfAct);
        }
    }
}

/// <summary>
/// 带圆角暗色外框与聚焦高亮的现代单行输入框。
/// </summary>
internal sealed class ModernTextBox : Control
{
    private readonly TextBox _inner;
    private bool _focused;

    public event EventHandler? InputTextChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string InputText
    {
        get => _inner.Text;
        set
        {
            if (_inner.Text != value)
                _inner.Text = value;
        }
    }

    public ModernTextBox()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CardBg;

        _inner = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.InputBg,
            ForeColor = UiTheme.TextPrimary,
            Font = new Font(UiTheme.MonoFontFamilyName, 9.0f, FontStyle.Regular)
        };
        _inner.GotFocus += (_, _) => { _focused = true; Invalidate(); };
        _inner.LostFocus += (_, _) => { _focused = false; Invalidate(); };
        _inner.TextChanged += (_, _) => InputTextChanged?.Invoke(this, EventArgs.Empty);
        Controls.Add(_inner);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int padX = UiTheme.Scale(this, 8);
        int innerH = _inner.PreferredHeight;
        _inner.SetBounds(
            padX,
            Math.Max(2, (Height - innerH) / 2),
            Math.Max(20, Width - padX * 2),
            innerH);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _inner.Focus();
        base.OnMouseDown(e);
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

        float s = UiTheme.GetScale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = UiTheme.CreateRoundedRect(rect, 7f * s);
        using var bg = new SolidBrush(UiTheme.InputBg);
        g.FillPath(bg, path);
        using var border = new Pen(_focused ? UiTheme.CodyBlue : UiTheme.BorderStrong, _focused ? 1.4f : 1f);
        g.DrawPath(border, path);
    }
}
