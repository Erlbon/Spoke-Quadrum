// Adapted from onekb/OpenUU (MIT License, Copyright (c) 2026 onekb; see THIRD-PARTY-NOTICES.md).
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Quadrum.Core;
using Quadrum.Core.Protocol;

namespace Quadrum.Host;

/// <summary>
/// Enumerates visible, non-cloaked top-level Windows HWNDs for single-app seamless remote streaming (card 2914A).
/// </summary>
public static class HostWindowCatalog
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_APPWINDOW = 0x00040000;
    private const int DWMWA_CLOAKED = 14;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "MultitaskingViewFrame", "ForegroundStaging",
        "tooltips_class32", "SysShadow", "IME", "MSCTFIME UI",
    };

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int idx);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int maxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT rect, int size);

    public static bool TryGetVisibleBounds(IntPtr hwnd, out RECT bounds)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out bounds, Marshal.SizeOf<RECT>()) == 0 &&
            bounds.Width > 0 && bounds.Height > 0)
            return true;
        return GetWindowRect(hwnd, out bounds) && bounds.Width > 0 && bounds.Height > 0;
    }

    /// <summary>What a viewer sees: a window, or else a screen. The main screen takes the place of one that is gone.</summary>
    internal static RECT PictureArea(IntPtr hwnd, int screen, IReadOnlyList<MonitorRect> screens)
    {
        if (hwnd != IntPtr.Zero && TryGetVisibleBounds(hwnd, out var bounds)) return bounds;
        var seen = screens.Where(s => s.Number == screen || s.IsPrimary).DefaultIfEmpty().MinBy(s => s.Number == screen ? 0 : 1);
        return new RECT { Left = seen.Left, Top = seen.Top, Right = seen.Right, Bottom = seen.Bottom };
    }

    public static List<RemoteWindowSummary> ListShareableWindows()
    {
        int myPid = Environment.ProcessId;
        var list = new List<RemoteWindowSummary>();
        var titleBuf = new StringBuilder(256);
        var classBuf = new StringBuilder(128);

        EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0 || pid == (uint)myPid) return true;

                uint style = unchecked((uint)GetWindowLong(hwnd, GWL_STYLE));
                uint exStyle = unchecked((uint)GetWindowLong(hwnd, GWL_EXSTYLE));
                if ((style & WS_CHILD) != 0) return true;
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return true;

                classBuf.Clear();
                GetClassName(hwnd, classBuf, classBuf.Capacity);
                if (IgnoredClasses.Contains(classBuf.ToString())) return true;

                titleBuf.Clear();
                GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
                string title = titleBuf.ToString().Trim();
                if (title.Length == 0) return true;

                if (!TryGetVisibleBounds(hwnd, out var rect) || rect.Width < 120 || rect.Height < 80)
                    return true;

                string procName = "";
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                catch { }

                list.Add(new RemoteWindowSummary
                {
                    WindowId = unchecked((uint)hwnd.ToInt64()),
                    Title = title,
                    ProcessName = procName,
                    Width = rect.Width,
                    Height = rect.Height,
                });
            }
            catch
            {
            }
            return true;
        }, IntPtr.Zero);

        return list;
    }
}
