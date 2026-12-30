namespace Quadrum.Core;

/// <summary>
/// Pure coordinate and sizing math for mapping viewer surface points to remote framebuffer pixels
/// and aligning video capture dimensions to even H.264/HEVC boundaries.
/// </summary>
public static class DisplayMath
{
    /// <summary>Maps a place in the drawn picture onto remote framebuffer coordinates (clamped to bounds).</summary>
    public static (int X, int Y) MapToRemotePixel(
        double localX,
        double localY,
        double imageW,
        double imageH,
        int remoteW,
        int remoteH)
    {
        if (remoteW <= 0 || remoteH <= 0 || imageW <= 0 || imageH <= 0)
            return (0, 0);

        double nx = Math.Clamp(localX / imageW, 0.0, 1.0);
        double ny = Math.Clamp(localY / imageH, 0.0, 1.0);
        int rx = Math.Clamp((int)Math.Round(nx * (remoteW - 1)), 0, remoteW - 1);
        int ry = Math.Clamp((int)Math.Round(ny * (remoteH - 1)), 0, remoteH - 1);
        return (rx, ry);
    }

    /// <summary>Moves a pixel position from a picture <paramref name="fromSize"/> pixels long to one of <paramref name="toSize"/>.</summary>
    public static int ScalePixel(int value, int fromSize, int toSize) =>
        fromSize <= 1 ? value : (int)Math.Round((double)value * (toSize - 1) / (fromSize - 1));

    /// <summary>Aligns capture dimensions down to even pixel counts >= 64x64 for H.264/HEVC NV12 encoders.</summary>
    public static (int Width, int Height) AlignEvenVideoSize(int width, int height, int maxLongEdge = 1920)
    {
        int w = Math.Max(64, width);
        int h = Math.Max(64, height);
        int longEdge = Math.Max(w, h);
        if (maxLongEdge >= 64 && longEdge > maxLongEdge)
        {
            double ratio = (double)maxLongEdge / longEdge;
            w = Math.Max(64, (int)Math.Round(w * ratio));
            h = Math.Max(64, (int)Math.Round(h * ratio));
        }
        w &= ~1;
        h &= ~1;
        return (Math.Max(64, w), Math.Max(64, h));
    }

    public readonly record struct RdpDisplaySettings(
        uint WidthPx,
        uint HeightPx,
        uint PhysicalWidthMm,
        uint PhysicalHeightMm,
        uint DesktopScalePercent);

    /// <summary>
    /// Computes MS-RDPEDISP-compliant display settings for <c>UpdateSessionDisplaySettings</c> (card 2563A):
    /// clamps dimensions to 200..8192 (even width), desktop scale to 100..500, and physical size in millimeters
    /// to 200..10000.
    /// </summary>
    public static RdpDisplaySettings ComputeRdpDisplaySettings(
        uint widthPx,
        uint heightPx,
        uint desktopScalePercent)
    {
        uint clampedW = Math.Clamp(widthPx, 200u, 8192u) & ~1u;
        uint clampedH = Math.Clamp(heightPx, 200u, 8192u);
        uint desktopScale = Math.Clamp(desktopScalePercent == 0 ? 100u : desktopScalePercent, 100u, 500u);

        uint dpi = Math.Max(96u, 96u * desktopScale / 100u);
        uint physW = Math.Clamp((clampedW * 254u + dpi * 5u) / (dpi * 10u), 200u, 10000u);
        uint physH = Math.Clamp((clampedH * 254u + dpi * 5u) / (dpi * 10u), 200u, 10000u);

        return new RdpDisplaySettings(clampedW, clampedH, physW, physH, desktopScale);
    }
}
