namespace Quadrum.Core;

/// <summary>
/// Pure coordinate and sizing math for mapping viewer surface points to remote framebuffer pixels
/// and aligning video capture dimensions to even H.264/HEVC boundaries.
/// </summary>
public static class DisplayMath
{
    public readonly record struct RectD(double X, double Y, double Width, double Height);

    /// <summary>Computes the drawn video rectangle inside a viewport of size (viewW, viewH).</summary>
    public static RectD ComputeImageRect(
        double viewW,
        double viewH,
        int remoteW,
        int remoteH,
        ViewerScaleMode scaleMode)
    {
        if (viewW <= 0 || viewH <= 0 || remoteW <= 0 || remoteH <= 0)
            return new RectD(0, 0, Math.Max(0, viewW), Math.Max(0, viewH));

        if (scaleMode == ViewerScaleMode.Actual)
        {
            double x = Math.Max(0, (viewW - remoteW) * 0.5);
            double y = Math.Max(0, (viewH - remoteH) * 0.5);
            return new RectD(x, y, remoteW, remoteH);
        }

        double scale = Math.Min(viewW / remoteW, viewH / remoteH);
        double w = remoteW * scale;
        double h = remoteH * scale;
        return new RectD((viewW - w) * 0.5, (viewH - h) * 0.5, w, h);
    }

    /// <summary>Maps a local surface coordinate onto remote framebuffer coordinates (clamped to bounds).</summary>
    public static (int X, int Y) MapToRemotePixel(
        double localX,
        double localY,
        RectD imageRect,
        int remoteW,
        int remoteH)
    {
        if (remoteW <= 0 || remoteH <= 0 || imageRect.Width <= 0 || imageRect.Height <= 0)
            return (0, 0);

        double nx = Math.Clamp((localX - imageRect.X) / imageRect.Width, 0.0, 1.0);
        double ny = Math.Clamp((localY - imageRect.Y) / imageRect.Height, 0.0, 1.0);
        int rx = Math.Clamp((int)Math.Round(nx * (remoteW - 1)), 0, remoteW - 1);
        int ry = Math.Clamp((int)Math.Round(ny * (remoteH - 1)), 0, remoteH - 1);
        return (rx, ry);
    }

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
}
