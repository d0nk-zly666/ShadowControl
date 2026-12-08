using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using ShadowControl.App.Interop;

namespace ShadowControl.App.Forms;

internal enum OsdIconKind
{
    PowerPerformance,
    PowerEntertainment,
    PowerQuiet,
    Fan,
    Keyboard,
    Refresh,
    Lock,
    Touchpad,
    Camera,
    Airplane,
    Battery,
}

internal sealed record OsdPayload(
    string Eyebrow,
    string Title,
    string Badge,
    OsdIconKind Icon,
    string AccentKey = "entertainment",
    int StepCount = 0,
    int StepValue = 0,
    Color? CustomAccent = null);

/// <summary>
/// Frameless, zero-focus, click-through desktop OSD overlay rendered via Win32 UpdateLayeredWindow
/// (32-bit premultiplied ARGB bitmap) matching ShadowControl v4's crisp architectural styling.
/// Supports dark/light themes, PerMonitorV2 DPI scaling, 60 FPS fade-in/countdown/fade-out,
/// and offscreen bitmap rendering for zero-side-effect --self-test verification.
/// </summary>
internal sealed class OsdOverlayForm : Form
{
    private const float LogicalCardWidth = 312f;
    private const float LogicalCardHeight = 80f;
    private const float ShadowPadLeft = 18f;
    private const float ShadowPadTop = 12f;
    private const float ShadowPadRight = 18f;
    private const float ShadowPadBottom = 22f;
    private const float LogicalCanvasWidth = LogicalCardWidth + ShadowPadLeft + ShadowPadRight;
    private const float LogicalCanvasHeight = LogicalCardHeight + ShadowPadTop + ShadowPadBottom;
    private const float BottomOffsetLogical = 84f;

    private const double FadeInMs = 110.0;
    private const double HoldMs = 1600.0;
    private const double FadeOutMs = 220.0;
    private const double TotalMs = FadeInMs + HoldMs + FadeOutMs;

    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly Stopwatch _stopwatch = new();
    private double _animOffsetMs;
    private OsdPayload? _currentPayload;
    private string _theme = "dark";
    private bool _isShowing;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= Win32Native.WsExLayered
                        | Win32Native.WsExToolWindow
                        | Win32Native.WsExTopMost
                        | Win32Native.WsExTransparent
                        | Win32Native.WsExNoActivate;
            return cp;
        }
    }

    public OsdOverlayForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(1, 1);

        _animTimer = new System.Windows.Forms.Timer
        {
            Interval = 16, // ~60 FPS
        };
        _animTimer.Tick += OnAnimationTick;
    }

    /// <summary>
    /// Pre-creates the native Win32 handle silently offscreen so first OSD popup has zero latency.
    /// Does not display anything on screen.
    /// </summary>
    public void WarmUpHandle()
    {
        if (!IsDisposed && !IsHandleCreated)
        {
            CreateHandle();
        }
    }

    public void ShowOsd(OsdPayload payload, string theme)
    {
        if (IsDisposed || payload is null)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => ShowOsd(payload, theme));
            }
            catch
            {
                // Ignore during app shutdown.
            }
            return;
        }

        WarmUpHandle();

        double currentElapsed = _animOffsetMs + _stopwatch.Elapsed.TotalMilliseconds;
        bool wasAlreadyVisible = _isShowing && _stopwatch.IsRunning && currentElapsed < (FadeInMs + HoldMs);
        _currentPayload = payload;
        _theme = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

        if (wasAlreadyVisible)
        {
            // Seamless in-place refresh on rapid hotkey presses: jump straight to start of Hold phase (zero flicker).
            _animOffsetMs = FadeInMs;
            _stopwatch.Restart();
            RenderToLayeredWindow(opacity: 1.0f, slideY: 0f, countdownProgress: 1.0f);
        }
        else
        {
            _isShowing = true;
            _animOffsetMs = 0.0;
            _stopwatch.Restart();
            RenderToLayeredWindow(opacity: 0.05f, slideY: 6f, countdownProgress: 1.0f);
            PositionAndShowNoActivate();
        }

        if (!_animTimer.Enabled)
        {
            _animTimer.Start();
        }
    }

    public void HideImmediate()
    {
        if (IsDisposed)
        {
            return;
        }

        _animTimer.Stop();
        _stopwatch.Stop();
        _isShowing = false;

        if (IsHandleCreated)
        {
            _ = Win32Native.ShowWindow(Handle, Win32Native.SwHide);
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (IsDisposed || !_isShowing || _currentPayload is null)
        {
            _animTimer.Stop();
            return;
        }

        double elapsed = _animOffsetMs + _stopwatch.Elapsed.TotalMilliseconds;
        if (elapsed >= TotalMs)
        {
            HideImmediate();
            return;
        }

        float opacity;
        float slideY;
        float progress;

        if (elapsed < FadeInMs)
        {
            float t = (float)(elapsed / FadeInMs);
            float eased = 1f - MathF.Pow(1f - t, 3f); // cubic ease-out
            opacity = Math.Clamp(eased, 0.01f, 1f);
            slideY = (1f - eased) * 6f;
            progress = 1f;
        }
        else if (elapsed < FadeInMs + HoldMs)
        {
            double holdElapsed = elapsed - FadeInMs;
            opacity = 1f;
            slideY = 0f;
            progress = (float)Math.Clamp(1.0 - (holdElapsed / HoldMs), 0.0, 1.0);
        }
        else
        {
            float t = (float)((elapsed - FadeInMs - HoldMs) / FadeOutMs);
            float eased = t * t; // quadratic ease-in fade out
            opacity = Math.Clamp(1f - eased, 0f, 1f);
            slideY = eased * 3f;
            progress = 0f;
        }

        RenderToLayeredWindow(opacity, slideY, progress);
    }

    private void PositionAndShowNoActivate()
    {
        float dpiScale = GetDpiScale();
        int pxW = (int)Math.Round(LogicalCanvasWidth * dpiScale);
        int pxH = (int)Math.Round(LogicalCanvasHeight * dpiScale);

        Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int cardPxH = (int)Math.Round(LogicalCardHeight * dpiScale);
        int bottomGapPx = (int)Math.Round(BottomOffsetLogical * dpiScale);
        int shadowTopPx = (int)Math.Round(ShadowPadTop * dpiScale);

        int x = wa.Left + (wa.Width - pxW) / 2;
        int y = wa.Bottom - bottomGapPx - cardPxH - shadowTopPx;

        _ = Win32Native.SetWindowPos(
            Handle,
            Win32Native.HwndTopMost,
            x,
            y,
            pxW,
            pxH,
            Win32Native.SwpNoActivate | Win32Native.SwpShowWindow);
    }

    private void RenderToLayeredWindow(float opacity, float slideY, float countdownProgress)
    {
        if (IsDisposed || !IsHandleCreated || _currentPayload is null)
        {
            return;
        }

        float dpiScale = GetDpiScale();
        using Bitmap bmp = RenderOsdBitmap(_currentPayload, _theme, dpiScale, countdownProgress, slideY);

        Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int cardPxH = (int)Math.Round(LogicalCardHeight * dpiScale);
        int bottomGapPx = (int)Math.Round(BottomOffsetLogical * dpiScale);
        int shadowTopPx = (int)Math.Round(ShadowPadTop * dpiScale);

        var ptDst = new Win32Native.Point
        {
            X = wa.Left + (wa.Width - bmp.Width) / 2,
            Y = wa.Bottom - bottomGapPx - cardPxH - shadowTopPx,
        };
        var sz = new Win32Native.SizeStruct { Cx = bmp.Width, Cy = bmp.Height };
        var ptSrc = new Win32Native.Point { X = 0, Y = 0 };
        var blend = new Win32Native.BlendFunction
        {
            BlendOp = Win32Native.AcSrcOver,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255),
            AlphaFormat = Win32Native.AcSrcAlpha,
        };

        nint screenDc = Win32Native.GetDC(nint.Zero);
        if (screenDc == nint.Zero)
        {
            return;
        }

        nint memDc = nint.Zero;
        nint hBitmap = nint.Zero;
        nint oldBitmap = nint.Zero;
        try
        {
            memDc = Win32Native.CreateCompatibleDC(screenDc);
            if (memDc == nint.Zero)
            {
                return;
            }

            hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            oldBitmap = Win32Native.SelectObject(memDc, hBitmap);

            _ = Win32Native.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref ptDst,
                ref sz,
                memDc,
                ref ptSrc,
                0,
                ref blend,
                Win32Native.UlwAlpha);
        }
        finally
        {
            if (oldBitmap != nint.Zero && memDc != nint.Zero)
            {
                _ = Win32Native.SelectObject(memDc, oldBitmap);
            }
            if (hBitmap != nint.Zero)
            {
                _ = Win32Native.DeleteObject(hBitmap);
            }
            if (memDc != nint.Zero)
            {
                _ = Win32Native.DeleteDC(memDc);
            }
            _ = Win32Native.ReleaseDC(nint.Zero, screenDc);
        }
    }

    private float GetDpiScale()
    {
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        return Math.Clamp(dpi / 96f, 1f, 3f);
    }

    /// <summary>
    /// Pure offscreen 32-bit premultiplied ARGB renderer (usable both live and in --self-test without showing UI).
    /// </summary>
    public static Bitmap RenderOsdBitmap(
        OsdPayload payload,
        string theme,
        float dpiScale = 1.5f,
        float countdownProgress = 1.0f,
        float slideYLogical = 0f)
    {
        bool isLight = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        float scale = Math.Clamp(dpiScale, 1f, 3f);
        int pxW = Math.Max(1, (int)Math.Round(LogicalCanvasWidth * scale));
        int pxH = Math.Max(1, (int)Math.Round(LogicalCanvasHeight * scale));

        var bmp = new Bitmap(pxW, pxH, PixelFormat.Format32bppPArgb);
        bmp.SetResolution(96f, 96f);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);
        g.ScaleTransform(scale, scale);

        Color accent = ResolveAccent(payload, isLight);
        Color bgTop = isLight ? Color.FromArgb(248, 252, 249, 244) : Color.FromArgb(245, 20, 23, 30);
        Color bgBot = isLight ? Color.FromArgb(246, 245, 240, 232) : Color.FromArgb(245, 13, 15, 20);
        Color borderColor = isLight ? Color.FromArgb(240, 218, 211, 198) : Color.FromArgb(235, 38, 43, 54);
        Color fgPrimary = isLight ? Color.FromArgb(255, 28, 27, 25) : Color.FromArgb(255, 236, 238, 242);
        Color fgMuted = isLight ? Color.FromArgb(255, 110, 104, 94) : Color.FromArgb(255, 134, 142, 158);
        Color wellFill = isLight ? Color.FromArgb(255, 239, 234, 224) : Color.FromArgb(255, 22, 25, 34);
        Color wellBorder = isLight ? Color.FromArgb(230, 214, 206, 192) : Color.FromArgb(220, 44, 50, 63);
        Color badgeFill = isLight ? Color.FromArgb(255, 236, 230, 219) : Color.FromArgb(255, 24, 28, 38);
        Color badgeBorder = isLight ? Color.FromArgb(220, 209, 200, 185) : Color.FromArgb(220, 48, 55, 70);
        Color trackColor = isLight ? Color.FromArgb(255, 222, 216, 204) : Color.FromArgb(255, 34, 39, 50);

        float cx = ShadowPadLeft;
        float cy = ShadowPadTop + slideYLogical;
        var cardRect = new RectangleF(cx, cy, LogicalCardWidth, LogicalCardHeight);

        // 1. Soft architectural outer drop shadow (smooth quadratic falloff, zero harsh rings)
        int shadowLayers = 10;
        for (int i = shadowLayers; i >= 1; i--)
        {
            float t = (float)i / shadowLayers;
            float falloff = (1f - t) * (1f - t);
            float spread = i * 1.45f;
            float dy = i * 0.72f + 1.5f;
            int maxAlpha = isLight ? 11 : 22;
            int alpha = Math.Max(1, (int)Math.Round(maxAlpha * falloff + 1.5f));
            Color shColor = isLight ? Color.FromArgb(alpha, 34, 29, 22) : Color.FromArgb(alpha, 0, 0, 0);
            using var shPath = CreateRoundedRectPath(
                new RectangleF(cx - spread, cy - spread * 0.38f + dy, LogicalCardWidth + spread * 2f, LogicalCardHeight + spread * 1.38f),
                3f + spread * 0.35f);
            using var shBrush = new SolidBrush(shColor);
            g.FillPath(shBrush, shPath);
        }

        // 2. Card base fill & clip
        using GraphicsPath cardPath = CreateRoundedRectPath(cardRect, 2.5f);
        using (var bgBrush = new LinearGradientBrush(cardRect, bgTop, bgBot, LinearGradientMode.Vertical))
        {
            g.FillPath(bgBrush, cardPath);
        }

        GraphicsState savedState = g.Save();
        g.SetClip(cardPath);

        // 3. Subtle left accent ambient wash
        var glowRect = new RectangleF(cx + 3f, cy, 86f, LogicalCardHeight);
        using (var glowBrush = new LinearGradientBrush(
            glowRect,
            Color.FromArgb(isLight ? 24 : 34, accent),
            Color.FromArgb(0, accent),
            LinearGradientMode.Horizontal))
        {
            g.FillRectangle(glowBrush, glowRect);
        }

        // 4. Left 3px solid accent architectural bar
        using (var barBrush = new SolidBrush(accent))
        {
            g.FillRectangle(barBrush, cx, cy, 3f, LogicalCardHeight);
        }

        // 5. Bottom 2px countdown progress bar
        float clampedProg = Math.Clamp(countdownProgress, 0f, 1f);
        using (var progTrack = new SolidBrush(Color.FromArgb(isLight ? 120 : 140, trackColor)))
        {
            g.FillRectangle(progTrack, cx + 3f, cy + LogicalCardHeight - 2f, LogicalCardWidth - 3f, 2f);
        }
        if (clampedProg > 0.005f)
        {
            float progW = (LogicalCardWidth - 3f) * clampedProg;
            using var progBrush = new SolidBrush(accent);
            g.FillRectangle(progBrush, cx + 3f, cy + LogicalCardHeight - 2f, progW, 2f);
        }

        g.Restore(savedState);

        // 6. Crisp 1px hairline border + subtle architectural right corner ticks
        using (var borderPen = new Pen(borderColor, 1f))
        {
            g.DrawPath(borderPen, cardPath);
        }
        using (var tickPen = new Pen(Color.FromArgb(145, accent), 1.2f))
        {
            float rx = cx + LogicalCardWidth - 1f;
            float by = cy + LogicalCardHeight - 1f;
            g.DrawLine(tickPen, rx - 7f, cy + 1f, rx - 1f, cy + 1f);
            g.DrawLine(tickPen, rx - 1f, cy + 1f, rx - 1f, cy + 7f);
            g.DrawLine(tickPen, rx - 7f, by - 2f, rx - 1f, by - 2f);
        }

        // 7. Left vector icon well (38x38, centered above the 2px bottom bar)
        bool hasSteps = payload.StepCount > 0;
        var iconWell = new RectangleF(cx + 15f, cy + 20f, 38f, 38f);
        using (var wellPath = CreateRoundedRectPath(iconWell, 2f))
        using (var wellBrush = new SolidBrush(wellFill))
        using (var wellPen = new Pen(wellBorder, 1f))
        {
            g.FillPath(wellBrush, wellPath);
            g.DrawPath(wellPen, wellPath);
        }
        DrawVectorIcon(g, payload.Icon, iconWell, accent, fgPrimary);

        // 8. Typography (GraphicsUnit.Pixel in logical CSS px — immune to host DPI double-scaling)
        float textX = cx + 65f;
        float rightEdge = cx + LogicalCardWidth - 15f;
        float eyebrowY = hasSteps ? cy + 11f : cy + 16f;
        float titleY = hasSteps ? cy + 27f : cy + 36f;

        using var eyebrowFont = CreateFont(["Cascadia Mono", "Consolas", "Courier New"], 10.0f, FontStyle.Regular);
        using var titleFont = CreateFont(["Microsoft YaHei UI", "Segoe UI"], 15.5f, FontStyle.Bold);
        using var badgeFont = CreateFont(["Cascadia Mono", "Consolas", "Microsoft YaHei UI"], 10.5f, FontStyle.Regular);
        using var eyebrowBrush = new SolidBrush(fgMuted);
        using var titleBrush = new SolidBrush(fgPrimary);

        string eyebrowText = (payload.Eyebrow ?? string.Empty).ToUpperInvariant();
        g.DrawString(eyebrowText, eyebrowFont, eyebrowBrush, textX, eyebrowY, StringFormat.GenericTypographic);

        // Right-aligned monospace badge capsule
        float badgeLeft = rightEdge;
        if (!string.IsNullOrWhiteSpace(payload.Badge))
        {
            SizeF badgeTextSz = g.MeasureString(payload.Badge, badgeFont, new PointF(0, 0), StringFormat.GenericTypographic);
            float padX = 8f;
            float pillW = Math.Min(152f, (float)Math.Ceiling(badgeTextSz.Width) + padX * 2f + 2f);
            float pillH = 22f;
            float pillX = rightEdge - pillW;
            float pillY = titleY + 0.5f;
            badgeLeft = pillX - 8f;

            var pillRect = new RectangleF(pillX, pillY, pillW, pillH);
            using var pillPath = CreateRoundedRectPath(pillRect, 2f);
            using var pillBrush = new SolidBrush(badgeFill);
            using var pillPen = new Pen(badgeBorder, 1f);
            using var badgeBrush = new SolidBrush(accent);
            g.FillPath(pillBrush, pillPath);
            g.DrawPath(pillPen, pillPath);

            using var sfCenter = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap,
            };
            g.DrawString(payload.Badge, badgeFont, badgeBrush, pillRect, sfCenter);
        }

        // Main title (aligned vertically with badge, clipped cleanly before badge)
        var titleRect = new RectangleF(textX, titleY - 1f, Math.Max(48f, badgeLeft - textX), 24f);
        using (var sfTitle = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
        })
        {
            g.DrawString(payload.Title ?? string.Empty, titleFont, titleBrush, titleRect, sfTitle);
        }

        // 9. Optional segmented level bar (e.g. 4-level keyboard backlight)
        if (hasSteps)
        {
            int count = Math.Clamp(payload.StepCount, 2, 10);
            int filled = Math.Clamp(payload.StepValue, 0, count);
            float barX = textX;
            float barY = cy + 59f;
            float totalW = rightEdge - barX;
            float gap = 5f;
            float segW = (totalW - gap * (count - 1)) / count;
            float segH = 5f;

            for (int i = 0; i < count; i++)
            {
                float sx = barX + i * (segW + gap);
                bool on = i < filled;
                using var segBrush = new SolidBrush(on ? accent : trackColor);
                g.FillRectangle(segBrush, sx, barY, segW, segH);
            }
        }

        return bmp;
    }

    private static Color ResolveAccent(OsdPayload payload, bool isLight)
    {
        if (payload.CustomAccent.HasValue)
        {
            Color c = payload.CustomAccent.Value;
            if (isLight)
            {
                // Preserve readability when custom keyboard RGB is near-white on light card background.
                double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
                if (luma > 0.74)
                {
                    return Color.FromArgb(255, (int)(c.R * 0.62), (int)(c.G * 0.62), (int)(c.B * 0.62));
                }
            }
            return c;
        }

        return payload.AccentKey?.ToLowerInvariant() switch
        {
            "performance" => isLight ? Color.FromArgb(199, 122, 16) : Color.FromArgb(242, 169, 59),   // #c77a10 / #f2a93b
            "quiet" => isLight ? Color.FromArgb(18, 154, 114) : Color.FromArgb(79, 209, 165),          // #129a72 / #4fd1a5
            "neutral" => isLight ? Color.FromArgb(95, 101, 112) : Color.FromArgb(154, 163, 178),
            _ => isLight ? Color.FromArgb(27, 134, 198) : Color.FromArgb(108, 196, 245),               // #1b86c6 / #6cc4f5
        };
    }

    private static void DrawVectorIcon(Graphics g, OsdIconKind icon, RectangleF well, Color accent, Color fg)
    {
        float cx = well.Left + well.Width / 2f;
        float cy = well.Top + well.Height / 2f;

        using var accentPen = new Pen(accent, 1.7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fgPen = new Pen(fg, 1.5f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var accentBrush = new SolidBrush(accent);

        switch (icon)
        {
            case OsdIconKind.PowerPerformance:
            {
                // Crisp geometric lightning bolt
                PointF[] bolt =
                [
                    new(cx + 1.5f, cy - 9.5f),
                    new(cx - 6.5f, cy + 1.0f),
                    new(cx - 0.5f, cy + 1.0f),
                    new(cx - 2.0f, cy + 9.5f),
                    new(cx + 6.5f, cy - 1.5f),
                    new(cx + 0.5f, cy - 1.5f),
                ];
                g.FillPolygon(accentBrush, bolt);
                break;
            }

            case OsdIconKind.PowerEntertainment:
            {
                // Balanced precision wave + center dot
                g.DrawArc(accentPen, cx - 9f, cy - 9f, 18f, 18f, 205, 130);
                g.DrawArc(accentPen, cx - 5.5f, cy - 5.5f, 11f, 11f, 205, 130);
                g.DrawLine(fgPen, cx - 6f, cy + 6f, cx + 6f, cy + 6f);
                g.FillEllipse(accentBrush, cx - 2.2f, cy + 0.5f, 4.4f, 4.4f);
                break;
            }

            case OsdIconKind.PowerQuiet:
            {
                // Minimalist leaf contour + midrib
                using var leaf = new GraphicsPath();
                leaf.AddBezier(
                    new PointF(cx - 7f, cy + 7f),
                    new PointF(cx - 8f, cy - 5f),
                    new PointF(cx + 1f, cy - 9f),
                    new PointF(cx + 8f, cy - 7f));
                leaf.AddBezier(
                    new PointF(cx + 8f, cy - 7f),
                    new PointF(cx + 8f, cy + 2f),
                    new PointF(cx + 1f, cy + 8f),
                    new PointF(cx - 7f, cy + 7f));
                g.DrawPath(accentPen, leaf);
                g.DrawLine(accentPen, cx - 7f, cy + 7f, cx + 2.5f, cy - 2.0f);
                break;
            }

            case OsdIconKind.Fan:
            {
                // Precision 3-blade impeller
                g.DrawEllipse(fgPen, cx - 9.5f, cy - 9.5f, 19f, 19f);
                for (int i = 0; i < 3; i++)
                {
                    float angle = i * 120f - 30f;
                    GraphicsState st = g.Save();
                    g.TranslateTransform(cx, cy);
                    g.RotateTransform(angle);
                    using var blade = new GraphicsPath();
                    blade.AddBezier(
                        new PointF(0f, -2.5f),
                        new PointF(4.5f, -5.0f),
                        new PointF(5.5f, -8.0f),
                        new PointF(0.5f, -8.5f));
                    blade.AddBezier(
                        new PointF(0.5f, -8.5f),
                        new PointF(-3.0f, -7.5f),
                        new PointF(-2.5f, -4.0f),
                        new PointF(0f, -2.5f));
                    g.FillPath(accentBrush, blade);
                    g.Restore(st);
                }
                using var fgBrush = new SolidBrush(fg);
                g.FillEllipse(fgBrush, cx - 2.3f, cy - 2.3f, 4.6f, 4.6f);
                break;
            }

            case OsdIconKind.Keyboard:
            {
                g.DrawRectangle(fgPen, cx - 9.5f, cy - 4.5f, 19f, 11f);
                // Backlight rays above
                g.DrawLine(accentPen, cx, cy - 9.5f, cx, cy - 7.0f);
                g.DrawLine(accentPen, cx - 5.5f, cy - 8.5f, cx - 4.0f, cy - 6.8f);
                g.DrawLine(accentPen, cx + 5.5f, cy - 8.5f, cx + 4.0f, cy - 6.8f);
                // Key dots
                g.FillRectangle(accentBrush, cx - 6.5f, cy - 1.5f, 2.5f, 2f);
                g.FillRectangle(accentBrush, cx - 1.5f, cy - 1.5f, 3.0f, 2f);
                g.FillRectangle(accentBrush, cx + 4.0f, cy - 1.5f, 2.5f, 2f);
                g.FillRectangle(accentBrush, cx - 5.0f, cy + 2.5f, 10.0f, 1.8f);
                break;
            }

            case OsdIconKind.Refresh:
            {
                g.DrawRectangle(fgPen, cx - 9.5f, cy - 7.5f, 19f, 13f);
                g.DrawLine(fgPen, cx - 4f, cy + 8.5f, cx + 4f, cy + 8.5f);
                g.DrawLine(accentPen, cx - 5f, cy - 1f, cx - 1.5f, cy - 1f);
                g.DrawLine(accentPen, cx - 1.5f, cy - 1f, cx + 0.5f, cy - 4.5f);
                g.DrawLine(accentPen, cx + 0.5f, cy - 4.5f, cx + 2.5f, cy + 2.5f);
                g.DrawLine(accentPen, cx + 2.5f, cy + 2.5f, cx + 5f, cy - 1f);
                break;
            }

            case OsdIconKind.Touchpad:
            {
                g.DrawRectangle(accentPen, cx - 9f, cy - 7f, 18f, 14f);
                g.DrawLine(fgPen, cx - 9f, cy + 2.5f, cx + 9f, cy + 2.5f);
                g.DrawLine(fgPen, cx, cy + 2.5f, cx, cy + 7f);
                break;
            }

            case OsdIconKind.Camera:
            {
                g.DrawRectangle(fgPen, cx - 9.5f, cy - 5.5f, 19f, 12f);
                g.DrawLine(fgPen, cx - 4f, cy - 5.5f, cx - 2.5f, cy - 8f);
                g.DrawLine(fgPen, cx - 2.5f, cy - 8f, cx + 2.5f, cy - 8f);
                g.DrawLine(fgPen, cx + 2.5f, cy - 8f, cx + 4f, cy - 5.5f);
                g.DrawEllipse(accentPen, cx - 3.5f, cy - 3.0f, 7f, 7f);
                break;
            }

            case OsdIconKind.Airplane:
            {
                g.DrawLine(accentPen, cx, cy - 9f, cx, cy + 8.5f);
                g.DrawLine(accentPen, cx - 8.5f, cy + 1f, cx, cy - 3f);
                g.DrawLine(accentPen, cx + 8.5f, cy + 1f, cx, cy - 3f);
                g.DrawLine(fgPen, cx - 3.5f, cy + 7.5f, cx + 3.5f, cy + 7.5f);
                break;
            }

            case OsdIconKind.Battery:
            {
                g.DrawRectangle(fgPen, cx - 9.5f, cy - 5.5f, 17f, 11f);
                g.FillRectangle(accentBrush, cx + 7.5f, cy - 2.5f, 2.5f, 5f);
                g.FillRectangle(accentBrush, cx - 7.5f, cy - 3.5f, 13f, 7f);
                break;
            }

            default: // Lock
            {
                g.DrawArc(accentPen, cx - 4.5f, cy - 9f, 9f, 9f, 180, 180);
                g.DrawRectangle(fgPen, cx - 7f, cy - 2f, 14f, 10f);
                g.FillEllipse(accentBrush, cx - 1.8f, cy + 1.5f, 3.6f, 3.6f);
                break;
            }
        }
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        float d = Math.Max(0.5f, radius * 2f);
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Font CreateFont(string[] candidates, float pixelSize, FontStyle style)
    {
        foreach (string family in candidates)
        {
            try
            {
                using var f = new FontFamily(family);
                return new Font(f, pixelSize, style, GraphicsUnit.Pixel);
            }
            catch
            {
                // Try next fallback font family.
            }
        }
        return new Font(SystemFonts.MessageBoxFont?.FontFamily ?? FontFamily.GenericSansSerif, pixelSize, style, GraphicsUnit.Pixel);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Stop();
            _animTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
