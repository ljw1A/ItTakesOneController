using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ItTakesOneController.Core;

namespace ItTakesOneController.UI;

/// <summary>
/// 全 DPI 自适应双缓冲虚拟手柄实时状态监控卡片（左/右摇杆 + LT/RT 圆角扳机条 + 活跃按键胶囊 + 底部锁键提示条）。
/// </summary>
public sealed class StickPreviewControl : Control
{
    private string _title = "P1 科迪";
    private string _subTitle = "手柄 #1";
    private string _idleHintText = "点击卡片切换至此角色 · 按 C 可锁键切人";
    private Color _accentColor = UiTheme.CodyBlue;
    private bool _isActive;
    private bool _isFollowing;
    private bool _hovered;
    private GamepadState _state = GamepadState.Neutral;
    private PlayerLockSnapshot _locks = new(GamepadButtons.None, MoveDirections.None);

    public StickPreviewControl()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw, true);
        BackColor = UiTheme.CanvasBg;
        Cursor = Cursors.Hand;
    }

    public void Configure(string title, Color accentColor, string subTitle = "", string? idleHintText = null)
    {
        string nextHint = idleHintText ?? "点击卡片切换至此角色 · 按 C 可锁键切人";
        if (_title == title && _accentColor == accentColor && _subTitle == subTitle && _idleHintText == nextHint)
            return;

        _title = title;
        _accentColor = accentColor;
        _subTitle = subTitle;
        _idleHintText = nextHint;
        Invalidate();
    }

    public void UpdateTelemetry(bool isActive, bool isFollowing, GamepadState state, PlayerLockSnapshot locks)
    {
        if (_isActive == isActive && _isFollowing == isFollowing && _state == state && _locks == locks)
            return;

        _isActive = isActive;
        _isFollowing = isFollowing;
        _state = state;
        _locks = locks;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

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
        float r = 13f * s;
        var cardRect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);

        Color followCyan = Color.FromArgb(6, 182, 212);
        Color effectiveAccent = _isActive ? _accentColor : (_isFollowing ? followCyan : _accentColor);
        bool highlighted = _isActive || _isFollowing;

        Color cardFill = highlighted
            ? UiTheme.Blend(UiTheme.CardBg, effectiveAccent, _isActive ? 0.08f : 0.05f)
            : (_hovered ? UiTheme.CardElevatedBg : UiTheme.CardBg);
        Color borderColor = highlighted
            ? (_isActive ? _accentColor : UiTheme.WithAlpha(followCyan, 160))
            : (_hovered ? UiTheme.Blend(UiTheme.BorderStrong, _accentColor, 0.35f) : UiTheme.BorderSubtle);

        using var cardPath = UiTheme.CreateRoundedRect(cardRect, r);
        using var cardBg = new SolidBrush(cardFill);
        g.FillPath(cardBg, cardPath);

        // 激活态或跟随态顶部微光强调条
        if (highlighted)
        {
            g.SetClip(cardPath);
            using var topGlow = new SolidBrush(UiTheme.WithAlpha(effectiveAccent, _isActive ? 200 : 150));
            g.FillRectangle(topGlow, cardRect.X, cardRect.Y, cardRect.Width, 3f * s);
            g.ResetClip();
        }

        using var borderPen = new Pen(borderColor, highlighted ? 1.5f * s : 1f);
        g.DrawPath(borderPen, cardPath);

        float padX = 16f * s;
        float topY = 14f * s;

        // 1. 头部：状态圆点 + 角色名 + 副标 + 右上角状态胶囊
        using var titleFont = new Font(UiTheme.FontFamilyName, 11f, FontStyle.Bold);
        using var subTitleFont = new Font(UiTheme.FontFamilyName, 8.4f, FontStyle.Regular);
        using var badgeFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Bold);
        using var labelFont = new Font(UiTheme.FontFamilyName, 8.2f, FontStyle.Regular);

        float dotD = 9f * s;
        float headerH = 26f * s;
        float dotY = topY + (headerH - dotD) / 2f;
        if (_isActive)
        {
            using var halo = new SolidBrush(UiTheme.WithAlpha(_accentColor, 55));
            g.FillEllipse(halo, padX - 3f * s, dotY - 3f * s, dotD + 6f * s, dotD + 6f * s);
        }
        using var dotBrush = new SolidBrush(_isActive ? _accentColor : UiTheme.TextMuted);
        g.FillEllipse(dotBrush, padX, dotY, dotD, dotD);

        float nameX = padX + dotD + 9f * s;
        using var sfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var titleBrush = new SolidBrush(_isActive ? UiTheme.TextPrimary : UiTheme.TextSecondary);
        g.DrawString(_title, titleFont, titleBrush, new RectangleF(nameX, topY, 180f * s, headerH), sfNear);

        if (!string.IsNullOrEmpty(_subTitle))
        {
            var titleSize = g.MeasureString(_title, titleFont);
            using var subBrush = new SolidBrush(UiTheme.TextMuted);
            g.DrawString(_subTitle, subTitleFont, subBrush, new RectangleF(nameX + titleSize.Width + 4f * s, topY + 1f * s, 100f * s, headerH), sfNear);
        }

        string activeTag = _isActive ? "操控中" : (_isFollowing ? "跟随中" : "待命");
        Color tagAccent = _isActive ? _accentColor : (_isFollowing ? followCyan : UiTheme.TextMuted);
        var tagSize = g.MeasureString(activeTag, badgeFont);
        float tagW = tagSize.Width + 16f * s;
        float tagH = 22f * s;
        var tagRect = new RectangleF(Width - padX - tagW, topY + (headerH - tagH) / 2f, tagW, tagH);
        using var tagPath = UiTheme.CreateRoundedRect(tagRect, tagH / 2f);
        using var tagBg = new SolidBrush(highlighted ? UiTheme.WithAlpha(tagAccent, 38) : UiTheme.SurfaceBg);
        g.FillPath(tagBg, tagPath);
        using var tagBorder = new Pen(highlighted ? UiTheme.WithAlpha(tagAccent, 140) : UiTheme.BorderSubtle, 1f);
        g.DrawPath(tagBorder, tagPath);
        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var tagTextBrush = new SolidBrush(tagAccent);
        g.DrawString(activeTag, badgeFont, tagTextBrush, tagRect, sfCenter);

        // 头部下淡分割线
        float dividerY = topY + headerH + 10f * s;
        using var sepPen = new Pen(UiTheme.Divider, 1f);
        g.DrawLine(sepPen, padX, dividerY, Width - padX, dividerY);

        // 2. 底部锁键条预留高度，计算中部摇杆与扳机监控区
        float lockBarH = 30f * s;
        float bottomPad = 14f * s;
        float lockBarY = Height - bottomPad - lockBarH;

        float bodyTop = dividerY + 14f * s;
        float bodyBottom = lockBarY - 12f * s;
        float bodyH = Math.Max(60f * s, bodyBottom - bodyTop);

        float stickLabelH = 20f * s;
        float maxStickByH = bodyH - stickLabelH - 4f * s;
        float maxStickByW = (Width - padX * 2f - 140f * s) / 2f;
        float stickSize = Math.Clamp(Math.Min(maxStickByH, maxStickByW), 56f * s, 96f * s);
        float stickGap = 16f * s;
        float stickY = bodyTop + Math.Max(0f, (bodyH - stickSize - stickLabelH) / 2f);

        var lsRect = new RectangleF(padX + 2f * s, stickY, stickSize, stickSize);
        var rsRect = new RectangleF(lsRect.Right + stickGap, stickY, stickSize, stickSize);

        DrawStick(g, lsRect, _state.LeftThumbX, _state.LeftThumbY, "LS 移动", labelFont, s);
        DrawStick(g, rsRect, _state.RightThumbX, _state.RightThumbY, "RS 视角", labelFont, s);

        // 右侧扳机条与活跃按键胶囊
        float infoX = rsRect.Right + 18f * s;
        float infoW = Math.Max(80f * s, Width - padX - infoX);
        float barH = 22f * s;

        DrawTriggerBar(g, infoX, stickY + 2f * s, infoW, barH, "LT 瞄准", _state.LeftTrigger, UiTheme.AmberWarn, labelFont, s);
        DrawTriggerBar(g, infoX, stickY + barH + 11f * s, infoW, barH, "RT 主技", _state.RightTrigger, _accentColor, labelFont, s);

        // 活跃按键胶囊展示
        float keysTop = stickY + (barH + 11f * s) * 2f + 4f * s;
        float keysAvailH = Math.Max(22f * s, bodyBottom - keysTop);
        DrawPressedButtonPills(g, new RectangleF(infoX, keysTop, infoW, keysAvailH), _state.Buttons, badgeFont, labelFont, s);

        // 3. 底部锁键栏
        var lockRect = new RectangleF(padX, lockBarY, Width - padX * 2f, lockBarH);
        using var lockPath = UiTheme.CreateRoundedRect(lockRect, 8f * s);
        if (_locks.HasAnyLock)
        {
            using var lockBg = new SolidBrush(UiTheme.WithAlpha(UiTheme.AmberWarn, 36));
            g.FillPath(lockBg, lockPath);
            using var lockBorder = new Pen(UiTheme.WithAlpha(UiTheme.AmberWarn, 140), 1f);
            g.DrawPath(lockBorder, lockPath);

            using var lockBrush = new SolidBrush(UiTheme.AmberText);
            var textRect = new RectangleF(lockRect.X + 10f * s, lockRect.Y, lockRect.Width - 20f * s, lockRect.Height);
            g.DrawString($"已锁键：{_locks.ToDisplayString()}", badgeFont, lockBrush, textRect, sfNear);
        }
        else
        {
            using var idleBg = new SolidBrush(UiTheme.InputBg);
            g.FillPath(idleBg, lockPath);
            using var idleBorder = new Pen(UiTheme.Divider, 1f);
            g.DrawPath(idleBorder, lockPath);

            using var idleBrush = new SolidBrush(UiTheme.TextMuted);
            var textRect = new RectangleF(lockRect.X + 10f * s, lockRect.Y, lockRect.Width - 20f * s, lockRect.Height);
            g.DrawString(_idleHintText, labelFont, idleBrush, textRect, sfNear);
        }
    }

    private void DrawStick(Graphics g, RectangleF rect, short rawX, short rawY, string label, Font font, float s)
    {
        using var fill = new SolidBrush(UiTheme.InputBg);
        using var ring = new Pen(_isActive ? UiTheme.BorderStrong : UiTheme.BorderSubtle, 1.4f);
        using var innerRing = new Pen(UiTheme.WithAlpha(UiTheme.BorderSubtle, 110), 1f);
        using var cross = new Pen(UiTheme.Divider, 1f);

        g.FillEllipse(fill, rect);
        g.DrawEllipse(ring, rect);

        float inset = rect.Width * 0.24f;
        g.DrawEllipse(innerRing, rect.X + inset, rect.Y + inset, rect.Width - inset * 2f, rect.Height - inset * 2f);

        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        g.DrawLine(cross, cx, rect.Y + 5f * s, cx, rect.Bottom - 5f * s);
        g.DrawLine(cross, rect.X + 5f * s, cy, rect.Right - 5f * s, cy);

        float nx = Math.Clamp(rawX / 32767f, -1f, 1f);
        float ny = Math.Clamp(rawY / 32767f, -1f, 1f);
        float radius = rect.Width / 2f - 8f * s;
        float px = cx + nx * radius;
        float py = cy - ny * radius;

        bool moved = Math.Abs(rawX) > 300 || Math.Abs(rawY) > 300;
        if (moved)
        {
            using var linePen = new Pen(_accentColor, 2.2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(linePen, cx, cy, px, py);

            float glowR = 9f * s;
            using var glow = new SolidBrush(UiTheme.WithAlpha(_accentColor, 55));
            g.FillEllipse(glow, px - glowR, py - glowR, glowR * 2f, glowR * 2f);
        }

        float knobR = (moved ? 5.5f : 4.5f) * s;
        using var knobBrush = new SolidBrush(moved ? _accentColor : UiTheme.TextMuted);
        g.FillEllipse(knobBrush, px - knobR, py - knobR, knobR * 2f, knobR * 2f);
        if (moved)
        {
            float coreR = 2.2f * s;
            using var coreBrush = new SolidBrush(Color.White);
            g.FillEllipse(coreBrush, px - coreR, py - coreR, coreR * 2f, coreR * 2f);
        }

        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        using var labelBrush = new SolidBrush(UiTheme.TextSecondary);
        g.DrawString(label, font, labelBrush, new RectangleF(rect.X - 6f * s, rect.Bottom + 5f * s, rect.Width + 12f * s, 20f * s), sfCenter);
    }

    private static void DrawTriggerBar(Graphics g, float x, float y, float w, float h, string label, byte value, Color color, Font font, float s)
    {
        var rect = new RectangleF(x, y, w, h);
        using var path = UiTheme.CreateRoundedRect(rect, 6f * s);
        using var bg = new SolidBrush(UiTheme.InputBg);
        g.FillPath(bg, path);

        float ratio = value / 255f;
        if (ratio > 0.01f)
        {
            g.SetClip(path);
            using var fill = new SolidBrush(UiTheme.WithAlpha(color, 195));
            g.FillRectangle(fill, x, y, w * ratio, h);
            g.ResetClip();
        }

        using var border = new Pen(value > 0 ? UiTheme.WithAlpha(color, 170) : UiTheme.BorderSubtle, 1f);
        g.DrawPath(border, path);

        using var sfNear = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var sfFar = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        using var textBrush = new SolidBrush(value > 120 ? Color.White : UiTheme.TextSecondary);
        g.DrawString(label, font, textBrush, new RectangleF(x + 8f * s, y, w - 42f * s, h), sfNear);

        if (value > 0)
        {
            using var pctBrush = new SolidBrush(Color.White);
            g.DrawString($"{(int)Math.Round(ratio * 100)}%", font, pctBrush, new RectangleF(x, y, w - 7f * s, h), sfFar);
        }
    }

    private void DrawPressedButtonPills(Graphics g, RectangleF area, GamepadButtons buttons, Font badgeFont, Font labelFont, float s)
    {
        var pressed = GetPressedButtons(buttons);
        if (pressed.Count == 0)
        {
            using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
            using var mutedBrush = new SolidBrush(UiTheme.TextMuted);
            g.DrawString("按键：无", labelFont, mutedBrush, new RectangleF(area.X, area.Y + 3f * s, area.Width, area.Height), sf);
            return;
        }

        float curX = area.X;
        float curY = area.Y + 2f * s;
        float pillH = 21f * s;
        float gap = 5f * s;

        using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        foreach (string btn in pressed)
        {
            var sz = g.MeasureString(btn, badgeFont);
            float pillW = Math.Max(24f * s, sz.Width + 11f * s);
            if (curX + pillW > area.Right && curX > area.X)
            {
                curX = area.X;
                curY += pillH + 4f * s;
                if (curY + pillH > area.Bottom + 4f * s) break;
            }

            var pRect = new RectangleF(curX, curY, pillW, pillH);
            using var pPath = UiTheme.CreateRoundedRect(pRect, 6f * s);
            using var pBg = new SolidBrush(UiTheme.WithAlpha(_accentColor, 48));
            g.FillPath(pBg, pPath);
            using var pPen = new Pen(UiTheme.WithAlpha(_accentColor, 165), 1f);
            g.DrawPath(pPen, pPath);
            using var pBrush = new SolidBrush(UiTheme.TextPrimary);
            g.DrawString(btn, badgeFont, pBrush, pRect, sfCenter);

            curX += pillW + gap;
        }
    }

    private static List<string> GetPressedButtons(GamepadButtons b)
    {
        var list = new List<string>(6);
        if (b.HasFlag(GamepadButtons.A)) list.Add("A");
        if (b.HasFlag(GamepadButtons.B)) list.Add("B");
        if (b.HasFlag(GamepadButtons.X)) list.Add("X");
        if (b.HasFlag(GamepadButtons.Y)) list.Add("Y");
        if (b.HasFlag(GamepadButtons.LeftShoulder)) list.Add("LB");
        if (b.HasFlag(GamepadButtons.RightShoulder)) list.Add("RB");
        if (b.HasFlag(GamepadButtons.LeftThumb)) list.Add("L3");
        if (b.HasFlag(GamepadButtons.RightThumb)) list.Add("R3");
        if (b.HasFlag(GamepadButtons.Start)) list.Add("Start");
        return list;
    }
}
