using System.Runtime.InteropServices;
using Quadrum.Core;

namespace Quadrum.Win32;

/// <summary>Enumerates attached display monitors in virtual-screen coordinates for card 2563A.</summary>
public static class DisplayMonitors
{
    private const uint MONITORINFOF_PRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public int ReservedX, ReservedY, MaxWidth, MaxHeight, MaxX, MaxY, MinTrackX, MinTrackY, MaxTrackX, MaxTrackY;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    private static MONITORINFO ScreenOf(IntPtr hwnd)
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref mi);
        return mi;
    }

    /// <summary>Moves and sizes a window, in screen pixels.</summary>
    public static void Place(IntPtr hwnd, int left, int top, int width, int height) =>
        SetWindowPos(hwnd, IntPtr.Zero, left, top, width, height, 0x0004 | 0x0010 /* no z-order, no activate */);

    /// <summary>The width in screen pixels of the screen the window is on.</summary>
    public static int ScreenWidth(IntPtr hwnd)
    {
        RECT m = ScreenOf(hwnd).rcMonitor;
        return m.Right - m.Left;
    }

    public static void CoverScreen(IntPtr hwnd)
    {
        RECT m = ScreenOf(hwnd).rcMonitor;
        Place(hwnd, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top);
    }

    /// <summary>Shrinks and moves a window that would hang outside the screen's work area (the part Roda's bars leave).</summary>
    public static void FitInWorkArea(IntPtr hwnd)
    {
        RECT work = ScreenOf(hwnd).rcWork;
        if (!GetWindowRect(hwnd, out RECT w)) return;
        int width = Math.Min(w.Right - w.Left, work.Right - work.Left);
        int height = Math.Min(w.Bottom - w.Top, work.Bottom - work.Top);
        Place(hwnd, Math.Clamp(w.Left, work.Left, work.Right - width), Math.Clamp(w.Top, work.Top, work.Bottom - height), width, height);
    }

    /// <summary>A window without Windows' title bar maximises over the whole screen, under Roda's bars. Window hook that
    /// keeps a maximised window inside the work area.</summary>
    public static IntPtr MaximizeToWorkArea(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0024 /* WM_GETMINMAXINFO */) return IntPtr.Zero;
        var screen = ScreenOf(hwnd);
        var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        info.MaxX = screen.rcWork.Left - screen.rcMonitor.Left;
        info.MaxY = screen.rcWork.Top - screen.rcMonitor.Top;
        info.MaxWidth = screen.rcWork.Right - screen.rcWork.Left;
        info.MaxHeight = screen.rcWork.Bottom - screen.rcWork.Top;
        Marshal.StructureToPtr(info, lParam, false);
        return IntPtr.Zero;   // not handled: WPF still adds the window's smallest size
    }

    /// <summary>
    /// From now on this thread sees the real pixels of every screen. The rest of Quadrum gets them as if all screens had the
    /// scaling of the main one, and a click on another screen would land beside its target.
    /// </summary>
    public static void UseRealPixels() => SetThreadDpiAwarenessContext(RealPixels);

    public static IReadOnlyList<MonitorRect> EnumerateInRealPixels()
    {
        IntPtr before = SetThreadDpiAwarenessContext(RealPixels);
        try { return Enumerate(); }
        finally { SetThreadDpiAwarenessContext(before); }
    }

    private const nint RealPixels = -4; // per monitor, version 2

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    public static IReadOnlyList<MonitorRect> Enumerate()
    {
        var list = new List<MonitorRect>();
        int idx = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                list.Add(new MonitorRect(
                    Index: idx++,
                    Left: mi.rcMonitor.Left,
                    Top: mi.rcMonitor.Top,
                    Width: mi.rcMonitor.Right - mi.rcMonitor.Left,
                    Height: mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                    IsPrimary: (mi.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    Number: int.TryParse(mi.szDevice.AsSpan(mi.szDevice.LastIndexOf('Y') + 1), out int number) ? number : 0)); // \\.\DISPLAY2
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
