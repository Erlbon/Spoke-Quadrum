using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Quadrum.Win32;

/// <param name="Shape">Zero when Windows shows none, such as on a PC without a mouse.</param>
internal readonly record struct PointerState(int X, int Y, IntPtr Shape);

/// <summary>The mouse pointer of this PC, which is not in the picture that Windows gives of the screen.</summary>
internal static class WindowsPointer
{
    private const int MaxSize = 256;
    private const uint DrawNormal = 3;
    private const int CursorHeaderBytes = 22, BitmapHeaderBytes = 40;

    public static PointerState? Read()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        return GetCursorInfo(ref info) ? new PointerState(info.x, info.y, info.hCursor) : null;
    }

    /// <summary>The pointer as PNG, with its hot spot. Null when its program has just taken it away.</summary>
    public static (byte[] Png, int HotX, int HotY)? Picture(IntPtr shape)
    {
        if (!GetIconInfo(shape, out var icon)) return null;
        IntPtr screen = CreateCompatibleDC(IntPtr.Zero);
        try
        {
            if (GetObjectW(icon.hbmMask, Marshal.SizeOf<BITMAP>(), out var size) == 0) return null;
            int width = size.bmWidth, height = icon.hbmColor == IntPtr.Zero ? size.bmHeight / 2 : size.bmHeight; // without colours it has two masks in one
            if (width is < 1 or > MaxSize || height is < 1 or > MaxSize) return null;
            byte[] onBlack = Draw(screen, shape, width, height, 0), onWhite = Draw(screen, shape, width, height, 255);
            var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, WithAlpha(onBlack, onWhite, width, height), width * 4);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
            using var file = new MemoryStream();
            png.Save(file);
            return (file.ToArray(), icon.xHotspot, icon.yHotspot);
        }
        finally
        {
            DeleteDC(screen);
            DeleteObject(icon.hbmMask);
            DeleteObject(icon.hbmColor);
        }
    }

    private static byte[] Draw(IntPtr screen, IntPtr shape, int width, int height, byte ground)
    {
        var header = new BITMAPINFOHEADER { biSize = BitmapHeaderBytes, biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        IntPtr bitmap = CreateDIBSection(screen, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
        IntPtr before = SelectObject(screen, bitmap);
        try
        {
            byte[] pixels = new byte[width * height * 4];
            Array.Fill(pixels, ground);
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            DrawIconEx(screen, 0, 0, shape, width, height, 0, IntPtr.Zero, DrawNormal);
            GdiFlush();
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            SelectObject(screen, before);
            DeleteObject(bitmap);
        }
    }

    /// <summary>What shows through is transparent. What turns the screen's colours around, such as the text bar, becomes black with a white edge.</summary>
    internal static byte[] WithAlpha(byte[] onBlack, byte[] onWhite, int width, int height)
    {
        byte[] result = new byte[onBlack.Length];
        bool Inverts(int x, int y) =>
            x >= 0 && y >= 0 && x < width && y < height && onBlack[(y * width + x) * 4 + 1] - onWhite[(y * width + x) * 4 + 1] > 127;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 4;
                byte alpha = (byte)(255 - Math.Clamp(onWhite[at + 1] - onBlack[at + 1], 0, 255));
                if (Inverts(x, y))
                {
                    result[at + 3] = 255;
                }
                else if (alpha == 0)
                {
                    for (int near = 0; near < 9; near++)
                        if (Inverts(x - 1 + near % 3, y - 1 + near / 3)) result.AsSpan(at, 4).Fill(255);
                }
                else
                {
                    for (int i = 0; i < 3; i++) result[at + i] = Math.Min(onBlack[at + i], alpha);
                    result[at + 3] = alpha;
                }
            }
        }
        return result;
    }

    /// <summary>The pointer of the other PC as one that this PC can show, and as a picture.</summary>
    public static (Cursor Cursor, BitmapSource Picture) FromPng(byte[] png, int hotX, int hotY)
    {
        var picture = new FormatConvertedBitmap(
            BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        int width = picture.PixelWidth, height = picture.PixelHeight, stride = width * 4;
        if (width > MaxSize || height > MaxSize) throw new InvalidDataException("The pointer is too large.");
        byte[] pixels = new byte[stride * height];
        picture.CopyPixels(pixels, stride, 0);
        byte[] mask = new byte[(width + 31) / 32 * 4 * height];

        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        foreach (short part in (short[])[0, 2, 1]) writer.Write(part); // one pointer
        writer.Write((byte)width);
        writer.Write((byte)height);
        writer.Write((short)0);
        writer.Write((short)hotX);
        writer.Write((short)hotY);
        writer.Write(BitmapHeaderBytes + pixels.Length + mask.Length);
        writer.Write(CursorHeaderBytes);
        writer.Write(BitmapHeaderBytes);
        writer.Write(width);
        writer.Write(height * 2);
        writer.Write((short)1);
        writer.Write((short)32);
        writer.Write(new byte[24]);
        for (int y = height - 1; y >= 0; y--) writer.Write(pixels, y * stride, stride);
        writer.Write(mask);
        file.Position = 0;
        return (new Cursor(file), picture);
    }

    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { public int fIcon, xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern int GetObjectW(IntPtr obj, int size, out BITMAP bitmap);
}
