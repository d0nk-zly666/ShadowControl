using System.Drawing.Drawing2D;
using System.Drawing.Text;
using ShadowControl.App.Interop;

namespace ShadowControl.App.Tray;

internal static class TrayIconRenderer
{
    public static readonly Color AmberAccent = Color.FromArgb(242, 169, 59);       // #f2a93b (performance dark)
    public static readonly Color IceBlueAccent = Color.FromArgb(108, 196, 245);  // #6cc4f5 (entertainment dark)
    public static readonly Color MintAccent = Color.FromArgb(79, 209, 165);      // #4fd1a5 (quiet dark)
    public static readonly Color DarkSurface = Color.FromArgb(11, 12, 15);       // #0b0c0f

    public static readonly Color LightAmberAccent = Color.FromArgb(199, 122, 16); // #c77a10 (performance light)
    public static readonly Color LightBlueAccent = Color.FromArgb(27, 134, 198);  // #1b86c6 (entertainment light)
    public static readonly Color LightMintAccent = Color.FromArgb(18, 154, 114);  // #129a72 (quiet light)
    public static readonly Color LightSurface = Color.FromArgb(250, 247, 242);    // #faf7f2

    public static bool IsLightTheme(string? theme)
        => string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);

    public static Color GetModeAccent(string? mode, string? theme = null)
    {
        bool light = IsLightTheme(theme);
        return mode?.ToLowerInvariant() switch
        {
            "performance" => light ? LightAmberAccent : AmberAccent,
            "quiet" => light ? LightMintAccent : MintAccent,
            _ => light ? LightBlueAccent : IceBlueAccent,
        };
    }

    /// <summary>
    /// Dynamically renders a crisp 32x32 geometric 'Z' icon in the active mode's accent color and theme surface.
    /// Caller owns the returned Icon and must Dispose it when replaced.
    /// </summary>
    public static Icon CreateModeIcon(string? mode, string? theme = null)
    {
        bool light = IsLightTheme(theme);
        Color accent = GetModeAccent(mode, theme);
        Color surface = light ? LightSurface : DarkSurface;
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            g.Clear(surface);

            // Sharp 1px outer frame with subtle accent tint (slightly stronger in light mode for crisp silhouette on light taskbars)
            using (var borderPen = new Pen(Color.FromArgb(light ? 210 : 170, accent), 1f))
            {
                g.DrawRectangle(borderPen, 0.5f, 0.5f, 30.5f, 30.5f);
            }

            // Corner L-ticks for ShadowControl industrial aesthetic
            using (var cornerPen = new Pen(accent, 1.5f))
            {
                g.DrawLine(cornerPen, 1, 1, 6, 1);
                g.DrawLine(cornerPen, 1, 1, 1, 6);
                g.DrawLine(cornerPen, 30, 30, 25, 30);
                g.DrawLine(cornerPen, 30, 30, 30, 25);
            }

            // Geometric beveled 'Z' matching shell.html brand-svg
            // Original path in 14x16 box: M2.2 2 H14 V4.8 L4.0 15.2 H14 V15.8 L11.8 18 H0 V15.2 L10.0 4.8 H0 V4.2 Z
            PointF[] zPolygon =
            [
                MapZ(2.2f, 2.0f),
                MapZ(14.0f, 2.0f),
                MapZ(14.0f, 4.8f),
                MapZ(4.2f, 15.0f),
                MapZ(14.0f, 15.0f),
                MapZ(14.0f, 16.0f),
                MapZ(11.8f, 18.0f),
                MapZ(0.0f, 18.0f),
                MapZ(0.0f, 15.2f),
                MapZ(9.8f, 5.0f),
                MapZ(0.0f, 5.0f),
                MapZ(0.0f, 4.0f),
            ];

            using var brush = new SolidBrush(accent);
            g.FillPolygon(brush, zPolygon);
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            _ = Win32Native.DestroyIcon(hIcon);
        }
    }

    private static PointF MapZ(float x, float y)
    {
        const float scale = 1.22f;
        const float skew = -0.105f; // ~skewX(-6 deg)
        float sx = 8.2f + (x + (y - 10f) * skew) * scale;
        float sy = 3.8f + y * scale;
        return new PointF(sx, sy);
    }
}
