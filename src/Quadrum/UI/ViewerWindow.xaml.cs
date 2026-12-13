using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MarcusW.VncClient;
using Quadrum.Core;
using Quadrum.Media;
using Quadrum.Vnc;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>
/// Roda-styled remote session window implementing cards 2913A (thin 28 px top chrome, auto-tucked in full screen),
/// 2914A (single-app accent double rule + machine badge + AppUserModelID), 2915A / 2565A (dimmed last frame + top
/// reconnect strip), and 2564A (Ctrl+Alt+Home or top borderline reveals chrome in full screen).
/// </summary>
public partial class ViewerWindow : Window
{
    private readonly SessionLaunchOptions _options;
    private ViewerScaleMode _scaleMode;
    private bool _isFullScreen;
    private Rect _restoreBounds;
    private WindowState _restoreState;
    private int _remoteWidth;
    private int _remoteHeight;

    private VncRenderTarget? _vncTarget;
    private VncSessionDriver? _vncDriver;
    private VideoDisplayRenderer? _videoRenderer;
    private LoopbackCaptureDriver? _loopbackDriver;

    public int ExitCode { get; private set; } = QuadrumExitCodes.NormalClose;

    public ViewerWindow(SessionLaunchOptions options)
    {
        _options = options;
        _scaleMode = options.ParsedScale;
        InitializeComponent();

        Title = options.SingleApp && !string.IsNullOrWhiteSpace(options.MachineBadge)
            ? $"{options.DisplayTitle} ({options.MachineBadge})"
            : options.DisplayTitle;
        TitleText.Text = options.DisplayTitle;
        ProtocolTagText.Text = options.ParsedProtocol == SessionProtocol.Loopback ? "Loopback" : "VNC";

        // 2914A: Single-app seamless remote window identity
        if (options.SingleApp)
        {
            SingleAppTopRule.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(options.MachineBadge))
            {
                MachineBadgeText.Text = options.MachineBadge.Trim();
                MachineBadgeBorder.Visibility = Visibility.Visible;
            }
        }

        ApplyScaleMode();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        WindowIdentity.DisableWindowsRounding(hwnd);
        WindowIdentity.SetAppUserModelId(hwnd, _options.EffectiveAppUserModelId);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewportGrid.Focus();
        if (_options.FullScreen)
            SetFullScreen(true);

        if (_options.ParsedProtocol == SessionProtocol.Loopback)
            StartLoopbackSession();
        else
            StartVncSession();
    }

    private void StartVncSession()
    {
        _vncTarget = new VncRenderTarget(Dispatcher)
        {
            OnBitmapReplaced = bmp =>
            {
                RemoteImage.Source = bmp;
                PlaceholderText.Visibility = Visibility.Collapsed;
            },
            OnFrameSizeChanged = (w, h) =>
            {
                _remoteWidth = w;
                _remoteHeight = h;
            },
        };

        _vncDriver = new VncSessionDriver(_options, _vncTarget, Dispatcher, PromptVncPassword);
        _vncDriver.Connected += name => Dispatcher.BeginInvoke(() =>
        {
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
            RemoteImage.Opacity = 1.0;
            ReconnectStrip.Visibility = Visibility.Collapsed;
            PlaceholderText.Visibility = RemoteImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
            PlaceholderText.Text = "Waiting for screen…";
            if (!string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(_options.Title))
                TitleText.Text = name;
        });

        _vncDriver.Reconnecting += (banner, canStop) => Dispatcher.BeginInvoke(() =>
        {
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            RemoteImage.Opacity = 0.45;
            ReconnectText.Text = banner;
            StopReconnectButton.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Collapsed;
            ReconnectStrip.Visibility = Visibility.Visible;
            ChromeHost.Visibility = Visibility.Visible;
        });

        _vncDriver.Ended += (message, exitCode) => Dispatcher.BeginInvoke(() =>
        {
            ExitCode = exitCode;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            RemoteImage.Opacity = 0.45;
            ReconnectText.Text = message;
            StopReconnectButton.Visibility = Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Visible;
            ReconnectStrip.Visibility = Visibility.Visible;
            ChromeHost.Visibility = Visibility.Visible;

            if (exitCode == QuadrumExitCodes.ConnectionLost)
            {
                // Keep exit code so closing after timeout notifies Roda to alert (2565A / 2560A)
            }
        });

        _vncDriver.Start();
    }

    private void StartLoopbackSession()
    {
        SendKeysButton.Visibility = Visibility.Collapsed;
        _videoRenderer = new VideoDisplayRenderer(Dispatcher)
        {
            OnBitmapReplaced = bmp =>
            {
                RemoteImage.Source = bmp;
                PlaceholderText.Visibility = Visibility.Collapsed;
                StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
            },
            OnFrameDecoded = (w, h) =>
            {
                _remoteWidth = w;
                _remoteHeight = h;
            },
            OnTelemetryUpdated = t => Dispatcher.BeginInvoke(() =>
            {
                ProtocolTagText.Text = $"Loopback · {t.Fps:0} fps · {t.DecodedWidth}×{t.DecodedHeight}";
            }),
        };

        _loopbackDriver = new LoopbackCaptureDriver(new IntPtr(_options.LoopbackHwnd), _videoRenderer);
        _loopbackDriver.OnStatusChanged = status => Dispatcher.BeginInvoke(() =>
        {
            ProtocolTagText.Text = status;
        });
        _loopbackDriver.Start();
    }

    private string? PromptVncPassword()
    {
        var dlg = new PasswordDialog(_options.DisplayTitle) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.EnteredPassword : null;
    }

    private void ApplyScaleMode()
    {
        bool fit = _scaleMode == ViewerScaleMode.Fit;
        RemoteImage.Stretch = fit ? Stretch.Uniform : Stretch.None;
        ScaleButton.Content = fit ? "Scale: Fit" : "Scale: 1:1";
    }

    private void SetFullScreen(bool enable)
    {
        if (_isFullScreen == enable) return;
        _isFullScreen = enable;

        if (enable)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            _restoreState = WindowState;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            ChromeHost.Visibility = Visibility.Collapsed;
            TopBorderlineTrigger.Visibility = Visibility.Visible;
            FullScreenButton.Content = "Windowed";
        }
        else
        {
            ResizeMode = ResizeMode.CanResize;
            WindowState = _restoreState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            if (_restoreBounds.Width >= MinWidth && _restoreBounds.Height >= MinHeight)
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
            ChromeHost.Visibility = Visibility.Visible;
            TopBorderlineTrigger.Visibility = Visibility.Collapsed;
            FullScreenButton.Content = "Full screen";
        }
    }

    private void TopChromeBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (!_isFullScreen)
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (!_isFullScreen && e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void TopBorderlineTrigger_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isFullScreen)
            ChromeHost.Visibility = Visibility.Visible;
    }

    private void SendKeysButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SendKeysButton };
        void Add(string label, RemoteShortcut sc)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => _vncDriver?.SendShortcut(sc);
            menu.Items.Add(item);
        }

        Add("Ctrl + Alt + Del", RemoteShortcut.CtrlAltDel);
        Add("Ctrl + Shift + Esc", RemoteShortcut.CtrlShiftEsc);
        menu.Items.Add(new Separator());
        Add("Alt + Tab", RemoteShortcut.AltTab);
        Add("Alt + F4", RemoteShortcut.AltF4);
        Add("Win + D", RemoteShortcut.WinD);
        Add("Win + R", RemoteShortcut.WinR);
        menu.IsOpen = true;
    }

    private void ScaleButton_Click(object sender, RoutedEventArgs e)
    {
        _scaleMode = _scaleMode == ViewerScaleMode.Fit ? ViewerScaleMode.Actual : ViewerScaleMode.Fit;
        ApplyScaleMode();
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e) => SetFullScreen(!_isFullScreen);

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        ExitCode = QuadrumExitCodes.NormalClose;
        _vncDriver?.DisconnectByUser();
        Close();
    }

    private void StopReconnectButton_Click(object sender, RoutedEventArgs e) => _vncDriver?.StopReconnect();

    private void ReconnectNowButton_Click(object sender, RoutedEventArgs e)
    {
        ExitCode = QuadrumExitCodes.NormalClose;
        _vncDriver?.ReconnectNow();
    }

    private (int X, int Y) MapPointer(MouseEventArgs e)
    {
        var pos = e.GetPosition(ViewportGrid);
        var rect = DisplayMath.ComputeImageRect(
            ViewportGrid.ActualWidth,
            ViewportGrid.ActualHeight,
            _remoteWidth,
            _remoteHeight,
            _scaleMode);
        return DisplayMath.MapToRemotePixel(pos.X, pos.Y, rect, _remoteWidth, _remoteHeight);
    }

    private static MouseButtons CurrentMouseButtons()
    {
        MouseButtons b = MouseButtons.None;
        if (Mouse.LeftButton == MouseButtonState.Pressed) b |= MouseButtons.Left;
        if (Mouse.MiddleButton == MouseButtonState.Pressed) b |= MouseButtons.Middle;
        if (Mouse.RightButton == MouseButtonState.Pressed) b |= MouseButtons.Right;
        return b;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isFullScreen && ChromeHost.Visibility == Visibility.Visible && ReconnectStrip.Visibility != Visibility.Visible)
        {
            if (e.GetPosition(ViewportGrid).Y > 40)
                ChromeHost.Visibility = Visibility.Collapsed;
        }

        if (_vncDriver == null || _remoteWidth <= 0 || _remoteHeight <= 0) return;
        var (rx, ry) = MapPointer(e);
        _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
    }

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ViewportGrid.Focus();
        if (_vncDriver == null || _remoteWidth <= 0 || _remoteHeight <= 0) return;
        var (rx, ry) = MapPointer(e);
        _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
        e.Handled = true;
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vncDriver == null || _remoteWidth <= 0 || _remoteHeight <= 0) return;
        var (rx, ry) = MapPointer(e);
        _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
        e.Handled = true;
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vncDriver == null || _remoteWidth <= 0 || _remoteHeight <= 0) return;
        var (rx, ry) = MapPointer(e);
        MouseButtons wheel = e.Delta > 0 ? MouseButtons.WheelUp : MouseButtons.WheelDown;
        MouseButtons held = CurrentMouseButtons();
        _vncDriver.SendPointer(rx, ry, held | wheel);
        _vncDriver.SendPointer(rx, ry, held);
        e.Handled = true;
    }

    private void Viewport_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        // 2564A: Ctrl+Alt+Home releases full screen / reveals Roda's bars and keys
        if (key == Key.Home &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            if (_isFullScreen)
                ChromeHost.Visibility = ChromeHost.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            e.Handled = true;
            return;
        }

        // 2564A: Windows keys go to the remote computer only while full screen
        if (!_isFullScreen && key is Key.LWin or Key.RWin)
            return;

        if (_vncDriver == null) return;
        var sym = VncKeyMapper.FromWpfKey(key, Keyboard.Modifiers);
        if (sym.HasValue)
        {
            _vncDriver.SendKey(sym.Value, true);
            e.Handled = true;
        }
    }

    private void Viewport_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!_isFullScreen && key is Key.LWin or Key.RWin)
            return;

        if (_vncDriver == null) return;
        var sym = VncKeyMapper.FromWpfKey(key, Keyboard.Modifiers);
        if (sym.HasValue)
        {
            _vncDriver.SendKey(sym.Value, false);
            e.Handled = true;
        }
    }

    private void Viewport_TextInput(object sender, TextCompositionEventArgs e)
    {
        // Printable keys already handled via PreviewKeyDown for ASCII; send composed non-ASCII characters (IME/accented)
        if (_vncDriver == null || string.IsNullOrEmpty(e.Text)) return;
        foreach (char ch in e.Text)
        {
            if (ch >= 0x80)
            {
                var sym = VncKeyMapper.FromChar(ch);
                _vncDriver.SendKey(sym, true);
                _vncDriver.SendKey(sym, false);
            }
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _loopbackDriver?.Dispose();
        _videoRenderer?.Dispose();
        _vncDriver?.Dispose();
        _vncTarget?.Dispose();
    }
}
