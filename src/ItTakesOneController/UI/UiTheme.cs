using System.Drawing.Drawing2D;

namespace ItTakesOneController.UI;

/// <summary>
/// 统一暗色 Fluent 配色板与高 DPI 缩放/绘制辅助工具。
/// </summary>
internal static class UiTheme
{
    public static readonly Color CanvasBg = Color.FromArgb(14, 17, 23);
    public static readonly Color CardBg = Color.FromArgb(22, 27, 38);
    public static readonly Color CardElevatedBg = Color.FromArgb(27, 33, 47);
    public static readonly Color SurfaceBg = Color.FromArgb(30, 38, 54);
    public static readonly Color HoverBg = Color.FromArgb(39, 49, 70);
    public static readonly Color PressedBg = Color.FromArgb(48, 60, 84);
    public static readonly Color InputBg = Color.FromArgb(15, 19, 28);

    public static readonly Color BorderSubtle = Color.FromArgb(42, 51, 70);
    public static readonly Color BorderStrong = Color.FromArgb(62, 74, 100);
    public static readonly Color Divider = Color.FromArgb(34, 42, 58);

    public static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    public static readonly Color TextSecondary = Color.FromArgb(156, 168, 188);
    public static readonly Color TextMuted = Color.FromArgb(105, 118, 142);

    public static readonly Color CodyBlue = Color.FromArgb(56, 189, 248);
    public static readonly Color MayOrange = Color.FromArgb(251, 146, 60);
    public static readonly Color SyncPurple = Color.FromArgb(167, 139, 250);
    public static readonly Color SuccessGreen = Color.FromArgb(34, 197, 94);
    public static readonly Color SuccessBtn = Color.FromArgb(22, 163, 74);
    public static readonly Color SuccessBtnHover = Color.FromArgb(21, 128, 61);
    public static readonly Color DangerRed = Color.FromArgb(248, 113, 113);
    public static readonly Color DangerBtn = Color.FromArgb(220, 38, 38);
    public static readonly Color DangerBtnHover = Color.FromArgb(185, 28, 28);
    public static readonly Color AmberWarn = Color.FromArgb(245, 158, 11);
    public static readonly Color AmberText = Color.FromArgb(253, 224, 71);

    public const string FontFamilyName = "Microsoft YaHei UI";
    public const string MonoFontFamilyName = "Consolas";

    public static float GetScale(Control control)
    {
        int dpi = control.DeviceDpi;
        if (dpi <= 0) dpi = 96;
        return dpi / 96f;
    }

    public static int Scale(Control control, float logicalPx)
        => (int)Math.Round(logicalPx * GetScale(control));

    public static float ScaleF(Control control, float logicalPx)
        => logicalPx * GetScale(control);

    public static Padding ScalePadding(Control control, int left, int top, int right, int bottom)
        => new(
            Scale(control, left),
            Scale(control, top),
            Scale(control, right),
            Scale(control, bottom));

    public static Padding ScalePadding(Control control, int all)
    {
        int v = Scale(control, all);
        return new Padding(v);
    }

    public static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return path;

        float r = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f);
        if (r <= 0.5f)
        {
            path.AddRectangle(bounds);
            return path;
        }

        float d = r * 2f;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color Blend(Color baseColor, Color overlayColor, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        int r = (int)Math.Round(baseColor.R + (overlayColor.R - baseColor.R) * amount);
        int g = (int)Math.Round(baseColor.G + (overlayColor.G - baseColor.G) * amount);
        int b = (int)Math.Round(baseColor.B + (overlayColor.B - baseColor.B) * amount);
        return Color.FromArgb(255, r, g, b);
    }

    public static Color WithAlpha(Color color, int alpha)
        => Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);
}
