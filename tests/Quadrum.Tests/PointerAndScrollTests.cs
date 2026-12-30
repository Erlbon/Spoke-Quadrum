using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Media;
using Quadrum.Peer;
using Quadrum.UI;
using Quadrum.Win32;
using Xunit;

namespace Quadrum.Tests;

/// <summary>The screens to choose from, scroll bars at actual size, and the pointer of the shared PC (cards 4443A, 4444A, 4445A).</summary>
public class PointerAndScrollTests
{
    private static readonly HostWindowCatalog.RECT Screen = new() { Left = 100, Top = 50, Right = 1100, Bottom = 550 };

    [Fact]
    public void Only_what_others_do_with_the_pointer_shows_it()
    {
        var own = (X: 0, Y: 0);
        var reporter = new PointerReporter((x, y) => (x, y) == own, _ => (new byte[] { 1 }, 3, 4));
        ControlMessage? At(int x, int y, int shape = 1) => reporter.Next(new PointerState(x, y, shape), Screen);

        var start = At(500, 300)!;
        Assert.Equal((false, "AQ==", 3, 4), (start.OthersMove, start.Shape, start.HotX, start.HotY));
        Assert.Null(At(500, 300));

        var others = At(600, 300)!;
        Assert.Equal((true, 500, 250, 1000, 500, null), (others.OthersMove, others.X, others.Y, others.Width, others.Height, others.Shape));
        Assert.Null(At(600, 300));

        own = (610, 300);
        Assert.False(At(610, 300)!.OthersMove);
        own = (620, 300);
        Assert.Null(At(620, 300));
        Assert.Null(At(20, 300)); // moved by others, but outside what the viewer sees
        Assert.Equal("", At(20, 300, shape: 0)!.Shape);
    }

    [Fact]
    public async Task The_pointer_of_the_shared_PC_reaches_the_viewer()
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-pointer-");
        using var renderer = new VideoDisplayRenderer(dispatcher: null);
        var now = new PointerState(10, 10, LoadCursorW(IntPtr.Zero, 32513)); // the text bar
        using (var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: dir.FullName, syntheticFrameGenerator: (_, _, _, _) => false) { ReadPointer = () => now })
        using (var viewer = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(dir.FullName, "viewer")), renderer))
        {
            host.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Look);
            host.Start();
            var told = new BlockingCollection<ControlMessage>();
            viewer.PointerChanged += told.Add;
            Assert.True((await viewer.ConnectAsync("127.0.0.1", host.BoundPort, _ => true, () => null)).Ok);
            while (told.TryTake(out _)) { }
            await viewer.StartStreamAsync(windowId: 0, audioEnabled: false);

            Assert.True(told.TryTake(out var shape, 5000));
            FullScreenTopEdgeTests.OnWindowThread(() =>
            {
                var (cursor, picture) = WindowsPointer.FromPng(Convert.FromBase64String(shape.Shape!), shape.HotX, shape.HotY);
                byte[] pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
                picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
                int visible = pixels.Where((_, i) => i % 4 == 3).Count(alpha => alpha > 0);
                Assert.InRange(visible, 20, pixels.Length / 4 / 2); // a bar, not nothing and not a square
                cursor.Dispose();
            });
            now = now with { X = 60 };
            Assert.True(told.TryTake(out var moved, 5000));
            Assert.Equal((true, 60, null), (moved.OthersMove, moved.X, moved.Shape));
        }
        dir.Delete(recursive: true);
    }

    private static readonly MonitorRect[] TwoScreens =
    [
        new(0, Left: 0, Top: 0, Width: 2560, Height: 1440, IsPrimary: true, Number: 1),
        new(1, Left: -1920, Top: 200, Width: 1920, Height: 1080, IsPrimary: false, Number: 5),
    ];

    [Fact]
    public async Task The_viewer_chooses_a_screen_and_everything_after_that_belongs_to_it()
    {
        var click = new ControlMessage { Type = "mouse", X = 0, Y = 539, Width = 960, Height = 540 }; // a smaller picture, its lower left corner
        Assert.Equal((-1920, 1279), HostInputInjector.PlaceIn(HostWindowCatalog.PictureArea(IntPtr.Zero, 5, TwoScreens), click));
        Assert.Equal((0, 1439), HostInputInjector.PlaceIn(HostWindowCatalog.PictureArea(IntPtr.Zero, 0, TwoScreens), click));
        Assert.Equal((0, 1439), HostInputInjector.PlaceIn(HostWindowCatalog.PictureArea(IntPtr.Zero, 9, TwoScreens), click)); // it was unplugged

        var dir = Directory.CreateTempSubdirectory("quadrum-test-screens-");
        using var renderer = new VideoDisplayRenderer(dispatcher: null);
        var now = new PointerState(-1000, 300, IntPtr.Zero);
        using (var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: dir.FullName, syntheticFrameGenerator: (_, _, _, _) => false) { ReadPointer = () => now, ReadScreens = () => TwoScreens })
        using (var viewer = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(dir.FullName, "viewer")), renderer))
        {
            host.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Look);
            host.Start();
            var told = new BlockingCollection<ControlMessage>();
            viewer.PointerChanged += told.Add;
            Assert.True((await viewer.ConnectAsync("127.0.0.1", host.BoundPort, _ => true, () => null)).Ok);
            Assert.Equal([new(5, 1920, 1080, false), new(1, 2560, 1440, true)], (await viewer.ListWindowsAsync()).Screens!);

            while (told.TryTake(out _)) { }
            await viewer.StartStreamAsync(windowId: 0, audioEnabled: false, screen: 5);
            Assert.True(told.TryTake(out _, 5000));
            now = now with { X = -900 };
            Assert.True(told.TryTake(out var moved, 5000));
            Assert.Equal((true, 1020, 100, 1920), (moved.OthersMove, moved.X, moved.Y, moved.Width));
        }
        dir.Delete(recursive: true);
    }

    [Fact]
    public void The_list_shows_the_screens_only_when_there_are_more_than_one() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "quadrum", Host = "test.invalid" });
        using var renderer = new VideoDisplayRenderer(dispatcher: null);
        using var client = new QuadrumPeerClient(new TrustedHostStore(Path.GetTempPath()), renderer);
        RemoteScreenSummary left = new(5, 1920, 1080, Main: false), main = new(1, 2560, 1440, Main: true);
        List<MenuItem> Items(params RemoteScreenSummary[] screens) => window.AppsMenu(client, [], [.. screens]).Items.OfType<MenuItem>().ToList();
        string Shown(List<MenuItem> items) => (string)items.Single(i => i.IsChecked).Header;

        Assert.Equal("Full desktop", Assert.Single(Items(main)).Header);
        Assert.Equal("Full desktop", Assert.Single(Items()).Header); // an older Quadrum there

        var items = Items(left, main);
        Assert.Equal(["Screen 1, 1920 × 1080", "Screen 2 (main), 2560 × 1440"], items.Select(i => i.Header));
        Assert.Equal("Screen 2 (main), 2560 × 1440", Shown(items));
        items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("Screen 1, 1920 × 1080", Shown(Items(left, main)));
        Assert.Equal("Screen 1 (main), 2560 × 1440", Shown(Items(main, new(7, 1280, 720, Main: false)))); // the chosen one was unplugged
        window.Close();
    });

    // The window gets a handle but is never shown, so nothing appears on the screen.
    [Fact]
    public void A_picture_larger_than_the_window_gets_scroll_bars_at_actual_size() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        var window = new ViewerWindow(new SessionLaunchOptions { Protocol = "quadrum", Host = "test.invalid" });
        foreach (string theme in new[] { "Dark", "Controls" })
            window.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri($"/Quadrum;component/Themes/{theme}.xaml", UriKind.Relative)));
        new WindowInteropHelper(window).EnsureHandle();
        var content = (FrameworkElement)window.Content;
        var picture = (Image)window.FindName("RemoteImage");
        var scroller = (ScrollViewer)window.FindName("PictureScroller");
        picture.Source = new WriteableBitmap(1600, 900, 96, 96, PixelFormats.Bgr32, null);
        void Layout()
        {
            content.Measure(new Size(800, 600));
            content.Arrange(new Rect(0, 0, 800, 600));
            content.UpdateLayout();
        }
        bool OnScrollBar(double x, double y)
        {
            for (var hit = VisualTreeHelper.HitTest(content, new Point(x, y))?.VisualHit; hit != null; hit = VisualTreeHelper.GetParent(hit))
                if (hit is ScrollBar) return true;
            return false;
        }

        Layout();
        Assert.True(picture.ActualWidth <= 800);
        Assert.Equal(0, scroller.ScrollableWidth);

        ((Button)window.FindName("ScaleButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout();
        Assert.Equal((1600, 900), (picture.ActualWidth, picture.ActualHeight));
        Assert.True(scroller.ScrollableWidth > 800 && scroller.ScrollableHeight > 300);
        Assert.True(OnScrollBar(790, 300) && OnScrollBar(300, 590));
        Assert.False(OnScrollBar(400, 300)); // the picture takes its clicks and its wheel itself

        scroller.ScrollToRightEnd();
        scroller.ScrollToBottom();
        window.ShowPointer(new ControlMessage { Type = "pointer", OthersMove = true, X = 1000, Y = 500, Width = 1600, Height = 900 });
        Layout();
        Assert.Equal(scroller.ViewportWidth, picture.TranslatePoint(new Point(1600, 900), scroller).X, 1); // its last corner is in view
        var pointer = (Image)window.FindName("OthersPointer");
        Assert.Equal((Visibility.Visible, 1000d, 500d), (pointer.Visibility, Canvas.GetLeft(pointer), Canvas.GetTop(pointer)));

        if (Environment.GetEnvironmentVariable("LOOK_OUT") is { } look) Picture(window, content, picture, scroller, Layout, look);
        window.Close();
    });

    private static void Picture(ViewerWindow window, FrameworkElement content, Image picture, ScrollViewer scroller, Action layout, string look)
    {
        picture.Source = new BitmapImage(new Uri(look + "/desktop.png"));
        ((UIElement)window.FindName("PlaceholderText")).Visibility = Visibility.Collapsed;
        scroller.ScrollToHorizontalOffset(150);
        scroller.ScrollToVerticalOffset(80);
        var arrow = WindowsPointer.Picture(LoadCursorW(IntPtr.Zero, 32512))!.Value;
        window.ShowPointer(new ControlMessage { Type = "pointer", OthersMove = true, X = 620, Y = 330, Width = 1600, Height = 900, Shape = Convert.ToBase64String(arrow.Png), HotX = arrow.HotX, HotY = arrow.HotY });
        layout();
        var shot = new RenderTargetBitmap(1600, 1200, 192, 192, PixelFormats.Pbgra32);
        shot.Render(content);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(shot) } };
        using var file = File.Create(look + "/scroll.png");
        png.Save(file);
        foreach (int id in new[] { 32512, 32513, 32649, 32644, 32514 })
            File.WriteAllBytes($"{look}/pointer-{id}.png", WindowsPointer.Picture(LoadCursorW(IntPtr.Zero, id))!.Value.Png);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursorW(IntPtr module, IntPtr name);
}
