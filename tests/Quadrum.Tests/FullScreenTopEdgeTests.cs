using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Media;
using Quadrum.Core;
using Quadrum.Rdp;
using Quadrum.UI;
using Xunit;
using Forms = System.Windows.Forms;

namespace Quadrum.Tests;

public class FullScreenTopEdgeTests
{
    private const uint WM_NCHITTEST = 0x0084;
    private const int HTCLIENT = 1, HTTOP = 12;

    [Fact]
    public void FullScreen_PointerAtTheTopEdgeReachesTheBarTrigger() => OnWindowThread(CheckTopEdge);

    [Fact]
    public void RemoteWindowButton_MinimizesFullScreen_AndFillsTheScreenFromAWindow() => OnWindowThread(() =>
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "rdp", Host = "test.invalid" });
        new WindowInteropHelper(window).EnsureHandle();

        window.ToggleWindowFromRemote(inUse: false);
        Assert.NotEqual(ResizeMode.NoResize, window.ResizeMode);   // the user is elsewhere: nothing moves
        window.ToggleWindowFromRemote(inUse: true);
        Assert.Equal((WindowState.Normal, ResizeMode.NoResize), (window.WindowState, window.ResizeMode));   // full screen
        window.ToggleWindowFromRemote(inUse: true);
        Assert.Equal(WindowState.Minimized, window.WindowState);
        window.Close();
    });

    [Fact]
    public void MinimizeAndMaximizeButtons_WorkInAWindowAndInFullScreen() => OnWindowThread(() =>
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "rdp", Host = "test.invalid" });
        new WindowInteropHelper(window).EnsureHandle();
        var bar = (FrameworkElement)window.FindName("ChromeHost");
        void Press(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Press("MaximizeButton");
        Assert.Equal((WindowState.Maximized, ResizeMode.CanResize), (window.WindowState, window.ResizeMode));
        Press("MaximizeButton");
        Assert.Equal(WindowState.Normal, window.WindowState);

        window.SetFullScreen(true);
        window.RevealFullScreenChrome();
        Press("MinimizeButton");
        Assert.Equal((WindowState.Minimized, Visibility.Collapsed), (window.WindowState, bar.Visibility));

        window.WindowState = WindowState.Normal;
        Press("MaximizeButton");   // from full screen straight to a maximised window
        Assert.Equal((WindowState.Maximized, ResizeMode.CanResize), (window.WindowState, window.ResizeMode));
        window.Close();
    });

    // The remote computer is told a new screen size whenever the picture's area changes, and rearranges its windows
    [Fact]
    public void FullScreen_TheBarComesAndGoesWithoutResizingThePicture() => OnWindowThread(() =>
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "rdp", Host = "test.invalid" });
        new WindowInteropHelper(window).EnsureHandle();
        window.SetFullScreen(true);
        var content = (FrameworkElement)window.Content;
        var picture = (FrameworkElement)window.FindName("ViewportGrid");
        var bar = (FrameworkElement)window.FindName("ChromeHost");
        double Height()
        {
            content.Measure(new Size(1200, 800));
            content.Arrange(new Rect(0, 0, 1200, 800));
            content.UpdateLayout();
            return picture.ActualHeight;
        }

        double tucked = Height();
        window.RevealFullScreenChrome();
        Assert.Equal(Visibility.Visible, bar.Visibility);
        Assert.Equal(tucked, Height());

        window.SetFullScreen(false);   // a window again: the bar is back in its own row, above the picture
        Assert.True(Height() < tucked - 20);
        window.Close();
    });

    // Seen on a live window: the control answers our own key-capture switch with "leave full screen"
    [Fact]
    public void KeyCaptureSwitch_DoesNotAskTheWindowToLeaveFullScreen() => OnWindowThread(() =>
    {
        var host = new RdpSessionHost(new SessionLaunchOptions { Protocol = "rdp", Host = "10.255.255.1", Username = "nobody" });
        var window = new Window { Content = host.Element, Width = 640, Height = 480, ShowInTaskbar = false, Left = -20000 };
        window.Show();
        host.Prepare(640, 480);
        var asked = new List<bool>();
        host.FullScreenRequested += asked.Add;

        host.SetFullScreenKeyboardCapture(true);
        host.SetFullScreenKeyboardCapture(false);

        Assert.Empty(asked);
        window.Close();
        host.Dispose();
    });

    // A key that is not claimed for the session goes to WPF, which kept Tab and the arrow keys to move the focus
    [Fact]
    public void RemoteDesktop_KeysThatMoveTheFocusGoToTheSession() => OnWindowThread(() =>
    {
        var host = new RdpSessionHost(new SessionLaunchOptions { Protocol = "rdp", Host = "10.255.255.1", Username = "nobody" });
        host.Prepare(640, 480);
        var control = ((WindowsFormsHost)host.Element).Child!;

        var answers = new[] { 0x09 /* Tab */, 0x0D /* Enter */, 0x1B /* Esc */, 0x25 /* Left */, 0x28 /* Down */, 0x41 /* A */ }.Select(key =>
        {
            var press = Forms.Message.Create(control.Handle, 0x0100 /* WM_KEYDOWN */, key, 1);
            return (key, control.PreProcessControlMessage(ref press));
        });

        Assert.All(answers, a => Assert.Equal((a.key, Forms.PreProcessControlState.MessageNeeded), a));
        host.Dispose();
    });

    internal static void OnWindowThread(Action check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(failure == null, failure?.ToString());
    }

    // The window gets a handle but is never shown, so nothing appears on the screen.
    private static void CheckTopEdge()
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "rdp", Host = "test.invalid" });
        // the theme App.xaml.cs would add: without its brushes nothing can be hit
        window.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(
            new Uri("/Quadrum;component/Themes/MetalLight.xaml", UriKind.Relative)));
        IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
        window.SetFullScreen(true);

        GetWindowRect(hwnd, out RECT screen);
        var dpi = VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var size = new Size((screen.Right - screen.Left) / dpi.DpiScaleX, (screen.Bottom - screen.Top) / dpi.DpiScaleY);
        content.Measure(size);
        content.Arrange(new Rect(size));
        content.UpdateLayout();

        var trigger = (FrameworkElement)window.FindName("TopBorderlineTrigger");
        int x = (screen.Left + screen.Right) / 2;
        int AreaAt(int px, int py) => (int)SendMessage(hwnd, WM_NCHITTEST, IntPtr.Zero, (IntPtr)((py << 16) | (px & 0xFFFF)));
        foreach (int row in new[] { 0, 1, 2, 3 })   // screen pixel rows from the top edge
        {
            // Windows asks this before a mouse move: anything but "client area" never reaches WPF's mouse events
            int area = AreaAt(x, screen.Top + row);
            Assert.True(area == HTCLIENT, $"row {row}: Windows treats it as window frame (hit-test code {area})");

            var hit = VisualTreeHelper.HitTest(content, new Point(size.Width / 2, (row + 0.5) / dpi.DpiScaleY))?.VisualHit;
            Assert.True(ReferenceEquals(hit, trigger), $"row {row}: the pointer is over {hit?.GetType().Name}, not the trigger");
        }

        // back in a window, the top edge resizes again
        window.SetFullScreen(false);
        GetWindowRect(hwnd, out RECT windowed);
        Assert.Equal(HTTOP, AreaAt((windowed.Left + windowed.Right) / 2, windowed.Top + 1));
        window.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
