using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using MarcusW.VncClient;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Media;
using Quadrum.Peer;
using Quadrum.Rdp;
using Quadrum.Terminal;
using Quadrum.Vnc;
using Quadrum.Win32;
using Roda.Common;
using Roda.TerminalCore;

namespace Quadrum.UI;

/// <summary>
/// Roda-styled remote session window implementing cards 2913A (thin 28 px top chrome, auto-tucked in full screen),
/// 2914A (single-app accent double rule + machine badge + AppUserModelID), 2915A / 2565A (dimmed last frame + top
/// reconnect strip), 2564A (Ctrl+Alt+Home or top borderline reveals chrome in full screen), and 2566A (cert trust).
/// Supports VNC, RDP (IronRDP), Quadrum LAN/Tailscale H.264/HEVC+AAC, and Media Foundation loopback.
/// </summary>
public partial class ViewerWindow : Window
{
    private readonly SessionLaunchOptions _options;
    private readonly DispatcherTimer _resizeDebounce;
    private readonly DispatcherTimer _chromeAutoHideTimer;
    private readonly DispatcherTimer _talkHintTimer;
    private readonly FullscreenKeyboardHook _keyboardHook = new();
    private ViewerScaleMode _scaleMode;
    private bool _isFullScreen;
    private int _openMenuCount;
    private Rect _restoreBounds;
    private WindowState _restoreState;
    private int _remoteWidth;
    private int _remoteHeight;

    private VncRenderTarget? _vncTarget;
    private VncSessionDriver? _vncDriver;
    private VncKeyboard? _vncKeyboard;
    private WindowsClipboard? _clipboard;
    private RdpSessionHost? _rdpHost;
    private OwnSound? _rdpSound;
    private OwnSound? _rdpMicrophone;
    private readonly ReconnectPolicy _rdpReconnect = new();
    private readonly DispatcherTimer _rdpRetryTimer;
    private TerminalEngineSession? _terminalSession;
    private WpfTerminalControl? _terminalControl;
    private VideoDisplayRenderer? _videoRenderer;
    private LoopbackCaptureDriver? _loopbackDriver;
    private QuadrumPeerClient? _quadrumClient;
    private CancellationTokenSource? _quadrumCts;
    private bool _quadrumUserDisconnected;
    private string? _quadrumSessionPin;
    private SignInChoice? _quadrumSignIn; // for connecting again; in memory only
    private string? _quadrumUser;
    private readonly DispatcherTimer _letInTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _letInSeconds;
    private bool _letInGivesControl;
    private uint _activeRemoteWindowId;
    private int _activeRemoteScreen;
    private Cursor? _remoteCursor;
    private Point _othersPointerAt; // as a part of the picture

    public int ExitCode { get; private set; } = QuadrumExitCodes.NormalClose;

    public ViewerWindow(SessionLaunchOptions options)
    {
        _options = options;
        _scaleMode = options.ParsedScale;
        _activeRemoteWindowId = options.RemoteWindowId;
        InitializeComponent();
        WindowIcon.Follow(this);

        // Single-shot timers (never run while idle)
        _resizeDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _resizeDebounce.Tick += OnResizeDebounceTick;

        _chromeAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _chromeAutoHideTimer.Tick += OnChromeAutoHideTick;

        _talkHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _talkHintTimer.Tick += (_, _) =>
        {
            _talkHintTimer.Stop();
            UpdateTalkSign();
        };

        _rdpRetryTimer = new DispatcherTimer();
        _rdpRetryTimer.Tick += (_, _) =>
        {
            _rdpRetryTimer.Stop();
            RetryRdp();
        };

        _keyboardHook.ReleaseToRodaRequested += () => Dispatcher.BeginInvoke(MoveKeyboardToOrFromBar);
        _keyboardHook.KeyIntercepted += args => Dispatcher.BeginInvoke(() => ForwardHookKey(args.VirtualKeyCode, args.IsUp));

        Title = options.SingleApp && !string.IsNullOrWhiteSpace(options.MachineBadge)
            ? $"{options.DisplayTitle} ({options.MachineBadge})"
            : options.DisplayTitle;
        TitleText.Text = options.DisplayTitle;
        ProtocolTagText.Text = options.ParsedProtocol switch
        {
            SessionProtocol.Rdp => "RDP",
            SessionProtocol.Quadrum => "Quadrum",
            SessionProtocol.Loopback => "Loopback",
            SessionProtocol.Ssh => "SSH",
            SessionProtocol.Wsl => "WSL",
            _ => "VNC",
        };

        if (options.ParsedProtocol is SessionProtocol.Ssh or SessionProtocol.Wsl)
        {
            AppsButton.Visibility = Visibility.Collapsed;
            AudioButton.Visibility = Visibility.Collapsed;
            SendKeysButton.Visibility = Visibility.Collapsed;
            ScaleButton.Visibility = Visibility.Collapsed;
            CopyButton.Visibility = Visibility.Visible;
            PasteButton.Visibility = Visibility.Visible;
        }

        ApplySingleAppChrome(options.SingleApp, options.MachineBadge);
        ApplyScaleMode();

        ViewportGrid.SizeChanged += (_, _) =>
        {
            if (_rdpHost != null || (_quadrumClient != null && _activeRemoteWindowId != 0))
            {
                _resizeDebounce.Stop();
                _resizeDebounce.Start();
            }
        };

        ViewportGrid.LostKeyboardFocus += (_, _) => // the key-up goes to another window
        {
            _vncKeyboard?.ReleaseAll();
            _quadrumClient?.ReleaseKeys();
            MicrophoneButton.HoldKey(false);
        };

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Activated += (_, _) =>
        {
            SyncChromePopup();
            UpdateFullScreenKeyCapture();
            Dispatcher.BeginInvoke(() => // after WPF has put its own focus back
            {
                if (!ChromeHost.IsKeyboardFocusWithin) _rdpHost?.TakeKeyboard();
            }, DispatcherPriority.Input);
        };
        Deactivated += (_, _) =>
        {
            ChromePopup.IsOpen = false;   // a popup lies above other programs too
            if (_rdpHost != null && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) _rdpHost.MaskHeldAlt();
            DisengageFullScreenKeyCapture();
        };
        StateChanged += (_, _) =>
        {
            bool maximized = WindowState == WindowState.Maximized;
            SetBarIcon(MaximizeButton, maximized ? "IconRestore" : "IconMaximize", maximized ? "Restore" : "Maximise");
        };
        Closing += OnClosing;
    }

    private void ApplySingleAppChrome(bool singleApp, string? badge)
    {
        SingleAppTopRule.Visibility = singleApp ? Visibility.Visible : Visibility.Collapsed;
        if (singleApp && !string.IsNullOrWhiteSpace(badge))
        {
            MachineBadgeText.Text = badge.Trim();
            MachineBadgeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            MachineBadgeBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        WindowIdentity.DisableWindowsRounding(hwnd);
        HwndSource.FromHwnd(hwnd)?.AddHook(DisplayMonitors.MaximizeToWorkArea);
        if (!_isFullScreen) DisplayMonitors.FitInWorkArea(hwnd);   // WPF can run Loaded, which starts full screen, before this
        WindowIdentity.SetAppUserModelId(hwnd, _options.EffectiveAppUserModelId);
        _keyboardHook.Attach(hwnd);
        UpdateFullScreenKeyCapture();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewportGrid.Focus();
        if (_options.FullScreen)
            SetFullScreen(true);

        switch (_options.ParsedProtocol)
        {
            case SessionProtocol.Loopback:
                StartLoopbackSession();
                break;
            case SessionProtocol.Rdp:
                // Asks for a desktop as large as the window, which gets its final size only after this event
                Dispatcher.BeginInvoke(StartRdpSession, DispatcherPriority.ContextIdle);
                break;
            case SessionProtocol.Quadrum:
                StartQuadrumSession();
                break;
            case SessionProtocol.Ssh:
            case SessionProtocol.Wsl:
                StartTerminalSession();
                break;
            default:
                StartVncSession();
                break;
        }
    }

    private (int WidthPx, int HeightPx, uint DpiPercent) GetViewportPixels()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = Math.Max(640, (int)Math.Round(Math.Max(640, ViewportGrid.ActualWidth) * dpi.DpiScaleX));
        int h = Math.Max(480, (int)Math.Round(Math.Max(480, ViewportGrid.ActualHeight) * dpi.DpiScaleY));
        uint scalePct = (uint)Math.Clamp(Math.Round(dpi.DpiScaleX * 100.0), 100, 500);
        return (w, h, scalePct);
    }

    private void OnResizeDebounceTick(object? sender, EventArgs e)
    {
        _resizeDebounce.Stop();
        var (wPx, hPx, dpiPct) = GetViewportPixels();
        _rdpHost?.TryUpdateDisplay((uint)wPx, (uint)hPx, dpiPct);

        if (_quadrumClient != null && _activeRemoteWindowId != 0)
            _quadrumClient.SendResize(wPx, hPx);
    }

    // 2563A: follow the screen's scaling immediately after moving the window to another monitor
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_rdpHost != null)
        {
            var (wPx, hPx, dpiPct) = GetViewportPixels();
            _rdpHost.TryUpdateDisplay((uint)wPx, (uint)hPx, dpiPct);
        }
    }

    private void StartRdpSession()
    {
        if (_rdpHost != null)
        {
            RdpSurfaceHost.Content = null;
            _rdpHost.Dispose();
            _rdpHost = null;
        }

        RemoteImage.Visibility = Visibility.Collapsed;
        RdpSurfaceHost.Visibility = Visibility.Visible;
        ReconnectStrip.Visibility = Visibility.Collapsed;
        PlaceholderText.Text = $"Connecting to {_options.DisplayTitle} via RDP…";
        PlaceholderText.Visibility = Visibility.Visible;

        if (_options.Devices.AudioPlayback)
        {
            _rdpSound ??= new OwnSound(OwnSound.Flow.Playback);
            AudioButton.Visibility = Visibility.Visible;
        }
        MicrophoneButton.ToolTip = "Microphone. Click to turn it on or off, or hold to talk.";
        if (_options.Devices.Microphone) UseRdpMicrophone();

        var host = new RdpSessionHost(_options);
        _rdpHost = host;
        RdpSurfaceHost.Content = host.Element;

        host.Connected += () => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_rdpHost, host)) return;
            _rdpRetryTimer.Stop();
            _rdpReconnect.MarkConnected();
            MicrophoneButton.Visibility = Visibility.Visible;
            ExitCode = QuadrumExitCodes.NormalClose;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
            PlaceholderText.Visibility = Visibility.Collapsed;
            ReconnectStrip.Visibility = Visibility.Collapsed;
            if (IsActive) host.TakeKeyboard();
            // The window may have changed size while the session was signing in
            _resizeDebounce.Stop();
            _resizeDebounce.Start();
            if (_isFullScreen && !ChromeHost.IsMouseOver && _openMenuCount == 0)
                TuckFullScreenChrome();
            else
                UpdateFullScreenKeyCapture();
        });

        host.AutoReconnecting += attempt => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_rdpHost, host)) return;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            ReconnectText.Text = $"Reconnecting to {_options.DisplayTitle}… try {attempt}";
            StopReconnectButton.Visibility = Visibility.Visible;
            ReconnectNowButton.Visibility = Visibility.Collapsed;
            ShowReconnectBanner();
        });

        host.FullScreenRequested += fs => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_rdpHost, host)) return;
            SetFullScreen(fs);
        });

        host.WindowToggleRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(_rdpHost, host)) ToggleWindowFromRemote(IsActive);
        });

        // Signing out over there ends the session and the window, as in Windows' own client
        host.SignedOut += () => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_rdpHost, host)) return;
            ExitCode = QuadrumExitCodes.NormalClose;
            Close();
        });

        host.Disconnected += (message, exitCode, reason) => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_rdpHost, host)) return;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");

            // 2565A: a dropped network is retried quietly for two minutes before the session is given up
            bool retrying = _rdpReconnect.Phase != ReconnectPhase.Connected;
            if ((retrying || exitCode == QuadrumExitCodes.ConnectionLost) && RdpDisconnect.IsNetworkDrop(reason))
            {
                ExitCode = QuadrumExitCodes.ConnectionLost;
                TimeSpan? delay = _rdpReconnect.NextDelay(DateTimeOffset.UtcNow);
                ReconnectText.Text = _rdpReconnect.BannerText(_options.DisplayTitle);
                StopReconnectButton.Visibility = delay.HasValue ? Visibility.Visible : Visibility.Collapsed;
                ReconnectNowButton.Visibility = Visibility.Visible;
                ShowReconnectBanner();
                if (delay is { } wait)
                {
                    _rdpRetryTimer.Interval = wait;
                    _rdpRetryTimer.Start();
                }
                return;
            }

            // A retry that ends for another reason (sign-in cancelled or refused) is still a lost session
            ExitCode = retrying ? QuadrumExitCodes.ConnectionLost : exitCode;
            ReconnectText.Text = message;
            StopReconnectButton.Visibility = Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Visible;
            ShowReconnectBanner();
        });

        try
        {
            UpdateLayout(); // puts the control into this window, so the password box belongs to it
            var (wPx, hPx, dpiPct) = GetViewportPixels();
            host.Connect(wPx, hPx, dpiPct);
            UpdateFullScreenKeyCapture();
        }
        catch (Exception ex)
        {
            ExitCode = QuadrumExitCodes.ConnectFailed;
            PlaceholderText.Text = $"Could not start Remote Desktop: {ex.Message}";
            PlaceholderText.Visibility = Visibility.Visible;
        }
    }

    private void UseRdpMicrophone()
    {
        _rdpMicrophone ??= new OwnSound(OwnSound.Flow.Microphone);
        MicrophoneButton.TurnOn();
    }

    private void RdpTalkingChanged(bool talking)
    {
        if (_rdpMicrophone != null)
        {
            _rdpMicrophone.Muted = !talking;
            return;
        }
        if (!talking) return;
        MicrophoneButton.TurnOff();
        Dispatcher.BeginInvoke(AskForRdpMicrophone); // the mouse button is still down
    }

    private void AskForRdpMicrophone()
    {
        if (RodaQuestion.Ask(this, $"{_options.DisplayTitle} does not get your microphone now. Quadrum has to connect again to share it. "
                + "Your programs there stay open, and can then hear you until you turn the microphone off here.",
                "Quadrum", "Connect with microphone") != true) return;
        if (_rdpHost == null) return; // closed while the question was open
        bool connectsNow = _rdpHost.ConnectAgainWithMicrophone();
        UseRdpMicrophone();
        if (!connectsNow) return;
        ReconnectText.Text = $"Connecting to {_options.DisplayTitle} with your microphone…";
        StopReconnectButton.Visibility = ReconnectNowButton.Visibility = Visibility.Collapsed;
        ShowReconnectBanner();
        if (_rdpMicrophone!.MutedInWindows() == null) TalkButton.ShowMicrophoneFailed(this);
    }

    // The same control keeps what was typed at sign-in; a new one would ask for it again
    private void RetryRdp()
    {
        if (_rdpHost == null) return;
        _rdpRetryTimer.Stop();
        var (wPx, hPx, _) = GetViewportPixels();
        // The line about reconnecting goes away once connected, and the picture gets its height back
        if (!_isFullScreen && ReconnectStrip.IsVisible)
            hPx += (int)Math.Round(ReconnectStrip.ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY);
        try
        {
            _rdpHost.Reconnect(wPx, hPx);
        }
        catch (Exception ex)
        {
            ReconnectText.Text = $"Could not reconnect: {ex.Message}";
            ReconnectNowButton.Visibility = Visibility.Visible;
            ShowReconnectBanner();
        }
    }

    private void StartQuadrumSession()
    {
        AppsButton.Visibility = Visibility.Visible;
        AudioButton.Visibility = Visibility.Visible;
        PlaceholderText.Text = $"Connecting to {_options.DisplayTitle}…";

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
                ProtocolTagText.Text = $"Quadrum · {t.Fps:0} fps · {t.DecodedWidth}×{t.DecodedHeight}";
            }),
            OnRequestKeyframe = () => _quadrumClient?.RequestKeyframe(),
        };

        var trustStore = new TrustedHostStore(_options.ResolveConfigDir());
        var client = _quadrumClient = new QuadrumPeerClient(trustStore, _videoRenderer) { SharesClipboard = _options.Devices.Clipboard };
        if (client.SharesClipboard)
        {
            _clipboard = new WindowsClipboard(() => client.ClipboardOpen, client.SendClipboard);
            client.ClipboardOpened += _clipboard.ReadNow;
            client.ClipboardReceived += _clipboard.Put;
        }
        _quadrumClient.ShortcutRefused += reason => Dispatcher.BeginInvoke(() =>
            RodaQuestion.Tell(this, reason, "Quadrum"));
        _quadrumClient.AccessChanged += () => Dispatcher.BeginInvoke(ShowAccess);
        _quadrumClient.PointerChanged += pointer => Dispatcher.BeginInvoke(() => ShowPointer(pointer));
        _quadrumUser = _options.Username;
        _quadrumClient.AskSignIn = AskQuadrumSignIn;
        _letInTimer.Tick += (_, _) =>
        {
            _letInSeconds = Math.Max(0, _letInSeconds - 1);
            ShowLetInCountdown();
        };
        _quadrumClient.WaitingToBeLetIn += (seconds, givesControl) => Dispatcher.BeginInvoke(() =>
        {
            _letInSeconds = seconds;
            _letInGivesControl = givesControl;
            _letInTimer.Start();
            ShowLetInCountdown();
        });
        _quadrumClient.EndedByHost += reason =>
        {
            _quadrumSignIn = null;
            ShowQuadrumFailed(reason);
        };
        _quadrumClient.VoiceChanged += () => Dispatcher.BeginInvoke(OnVoiceChanged);
        _quadrumClient.MicrophoneFailed += () => Dispatcher.BeginInvoke(() =>
        {
            MicrophoneButton.TurnOff();
            TalkButton.ShowMicrophoneFailed(this);
        });
        _quadrumClient.Disconnected += reason => Dispatcher.BeginInvoke(() =>
        {
            if (!_quadrumUserDisconnected)
                _ = ReconnectQuadrumLoopAsync(reason);
        });

        _quadrumCts = new CancellationTokenSource();
        _ = ConnectQuadrumOnceAsync(isReconnect: false, _quadrumCts.Token);
    }

    private SignInChoice? AskQuadrumSignIn(bool canAsk) => _quadrumSignIn ??= Dispatcher.Invoke(() =>
    {
        var dialog = new SignInDialog(_options.DisplayTitle, _quadrumUser, canAsk) { Owner = this };
        if (dialog.ShowDialog() != true) return null;
        _quadrumUser = dialog.Choice!.Account is { } account
            ? account.Domain.Length > 0 ? $"{account.Domain}\\{account.UserName}" : account.UserName
            : _quadrumUser;
        return dialog.Choice;
    });

    /// <summary>The own pointer gets the shape of the one at the other computer. That one shows only while somebody else moves it.</summary>
    internal void ShowPointer(ControlMessage pointer)
    {
        if (pointer.Shape != null)
        {
            _remoteCursor = null;
            OthersPointer.Source = null;
            if (pointer.Shape.Length > 0)
            {
                try
                {
                    (_remoteCursor, var picture) = WindowsPointer.FromPng(Convert.FromBase64String(pointer.Shape), pointer.HotX, pointer.HotY);
                    var dpi = VisualTreeHelper.GetDpi(this);
                    OthersPointer.Source = picture;
                    OthersPointer.Width = picture.PixelWidth / dpi.DpiScaleX;
                    OthersPointer.Height = picture.PixelHeight / dpi.DpiScaleY;
                    OthersPointer.Margin = new Thickness(-pointer.HotX / dpi.DpiScaleX, -pointer.HotY / dpi.DpiScaleY, 0, 0);
                }
                catch (Exception) // the other computer made it: the arrow stays
                {
                }
            }
            UseRemoteCursor();
        }
        OthersPointer.Visibility = pointer.OthersMove ? Visibility.Visible : Visibility.Collapsed;
        _othersPointerAt = pointer.OthersMove
            ? new Point((double)pointer.X / pointer.Width, (double)pointer.Y / pointer.Height)
            : default;
        PlaceOthersPointer();
    }

    private void UseRemoteCursor() => ViewportGrid.Cursor = _quadrumClient?.ViewOnly == true ? null : _remoteCursor;

    private void PlaceOthersPointer()
    {
        Canvas.SetLeft(OthersPointer, _othersPointerAt.X * RemoteImage.ActualWidth);
        Canvas.SetTop(OthersPointer, _othersPointerAt.Y * RemoteImage.ActualHeight);
    }

    private void RemoteImage_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceOthersPointer();

    private void ShowLetInCountdown()
    {
        string what = _letInGivesControl
            ? $"{_options.DisplayTitle} is asked first. You get control in"
            : $"Waiting for someone at {_options.DisplayTitle} to let you in";
        PlaceholderText.Text = what;
        CountdownText.Text = $"{_letInSeconds}";
        CountdownText.Visibility = PlaceholderText.Visibility;
        if (PlaceholderText.Visibility == Visibility.Visible) return;

        // connecting again: the last picture covers the middle, so the strip shows it
        ReconnectText.Text = $"{what}{(_letInGivesControl ? "" : ":")} {_letInSeconds} s";
        ReconnectNowButton.Visibility = Visibility.Collapsed;
        StopReconnectButton.Visibility = Visibility.Visible;
        ShowReconnectBanner();
    }

    private void EndLetInCountdown()
    {
        _letInTimer.Stop();
        CountdownText.Visibility = Visibility.Collapsed;
    }

    private void ShowAccess()
    {
        UseRemoteCursor();
        ViewOnlyBadge.Visibility = _quadrumClient!.ViewOnly ? Visibility.Visible : Visibility.Collapsed;
        SendKeysButton.IsEnabled = !_quadrumClient.ViewOnly;
    }

    private void OnVoiceChanged()
    {
        bool canTalk = _quadrumClient!.CanTalk;
        bool isNew = canTalk && MicrophoneButton.Visibility != Visibility.Visible;
        MicrophoneButton.Visibility = canTalk ? Visibility.Visible : Visibility.Collapsed;
        if (!canTalk) MicrophoneButton.TurnOff();
        if (isNew) ShowTalkHint();
        UpdateTalkSign();
    }

    private void MicrophoneButton_TalkingChanged(bool talking)
    {
        if (_rdpHost != null)
        {
            RdpTalkingChanged(talking);
            return;
        }
        _quadrumClient?.SetTalking(talking);
        UpdateTalkSign();
    }

    private void ShowTalkHint()
    {
        _talkHintTimer.Stop();
        _talkHintTimer.Start();
        UpdateTalkSign();
    }

    // The hint goes away by itself: the sign lies over the top of the other screen
    private void UpdateTalkSign()
    {
        var (text, colour) = (MicrophoneButton.IsTalking, _quadrumClient?.OtherTalks == true) switch
        {
            (true, true) => ($"You and {_options.DisplayTitle} are talking", "QuadrumOkDot"),
            (true, false) => ("You are talking", "QuadrumOkDot"),
            (false, true) => ($"{_options.DisplayTitle} is talking", "RodaAccent"),
            _ => (_talkHintTimer.IsEnabled ? "Hold right Ctrl to talk" : "", "RodaBarMuted"),
        };
        TalkSignText.Text = text;
        TalkSignText.SetResourceReference(TextBlock.ForegroundProperty, colour);
        TalkSign.Visibility = _isFullScreen && _quadrumClient?.CanTalk == true && text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private enum ReconnectResult { Connected, Retry, GiveUp }

    private async Task<ReconnectResult> ConnectQuadrumOnceAsync(bool isReconnect, CancellationToken ct)
    {
        if (_quadrumClient == null) return ReconnectResult.GiveUp;

        try
        {
            var (ok, err, canRetry) = await _quadrumClient.ConnectAsync(
                _options.Host,
                _options.Port,
                approveCertificate: check => Dispatcher.Invoke(() =>
                {
                    var dlg = new CertTrustDialog(_options.DisplayTitle, check) { Owner = this };
                    return dlg.ShowDialog() == true && dlg.Approved;
                }),
                promptPin: () =>
                {
                    if (!string.IsNullOrWhiteSpace(_quadrumSessionPin))
                        return _quadrumSessionPin;

                    string? entered = Dispatcher.Invoke(() =>
                    {
                        var dlg = new PasswordDialog(_options.DisplayTitle, $"Access PIN for {_options.DisplayTitle} (never saved):")
                        {
                            Owner = this,
                        };
                        return dlg.ShowDialog() == true ? dlg.EnteredPassword : null;
                    });
                    if (!string.IsNullOrWhiteSpace(entered))
                        _quadrumSessionPin = entered;
                    return entered;
                },
                ct).ConfigureAwait(false);

            if (!ok)
            {
                if (isReconnect && canRetry) return ReconnectResult.Retry;
                _quadrumSessionPin = null; // it may be wrong, so ask again next time
                _quadrumSignIn = null;
                ShowQuadrumFailed(err ?? $"Could not connect to {_options.DisplayTitle}.");
                return ReconnectResult.GiveUp;
            }

            await _quadrumClient.StartStreamAsync(
                _activeRemoteWindowId,
                fps: 30,
                audioEnabled: _options.Devices?.AudioPlayback ?? true,
                ct,
                _activeRemoteScreen).ConfigureAwait(false);
            if (_quadrumUser != null)
                new UsedComputers(_options.ResolveConfigDir()).RememberUser(_options.Protocol, _options.Host, _options.Port, _quadrumUser);

            _ = Dispatcher.BeginInvoke(() =>
            {
                PlaceholderText.Text = "Waiting for screen…";
                StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
                RemoteImage.Opacity = 1.0;
                ReconnectStrip.Visibility = Visibility.Collapsed;
                if (string.IsNullOrWhiteSpace(_options.Title) && !string.IsNullOrWhiteSpace(_quadrumClient.RemoteHostName))
                    TitleText.Text = _quadrumClient.RemoteHostName;
                if (_isFullScreen && !ChromeHost.IsMouseOver && _openMenuCount == 0)
                    TuckFullScreenChrome();
                else
                    UpdateFullScreenKeyCapture();
            });
            return ReconnectResult.Connected;
        }
        catch (OperationCanceledException)
        {
            return ReconnectResult.GiveUp;
        }
        catch (Exception ex)
        {
            if (isReconnect) return ReconnectResult.Retry;
            ShowQuadrumFailed(ex.Message);
            return ReconnectResult.GiveUp;
        }
        finally
        {
            _ = Dispatcher.BeginInvoke(EndLetInCountdown);
        }
    }

    private void ShowQuadrumFailed(string message) => Dispatcher.BeginInvoke(() =>
    {
        ExitCode = QuadrumExitCodes.ConnectFailed;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
        RemoteImage.Opacity = 0.45;
        PlaceholderText.Text = "Not connected";
        ReconnectText.Text = message;
        StopReconnectButton.Visibility = Visibility.Collapsed;
        ReconnectNowButton.Visibility = Visibility.Visible;
        ShowReconnectBanner();
    });

    private async Task ReconnectQuadrumLoopAsync(string reason)
    {
        if (_quadrumCts == null || _quadrumCts.IsCancellationRequested) return;
        var ct = _quadrumCts.Token;
        var policy = new ReconnectPolicy(TimeSpan.FromMinutes(2));

        while (!ct.IsCancellationRequested && !_quadrumUserDisconnected)
        {
            var delay = policy.NextDelay(DateTimeOffset.UtcNow);
            if (delay == null)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    ExitCode = QuadrumExitCodes.ConnectionLost;
                    StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
                    RemoteImage.Opacity = 0.45;
                    ReconnectText.Text = $"Lost connection to {_options.DisplayTitle} ({reason}).";
                    StopReconnectButton.Visibility = Visibility.Collapsed;
                    ReconnectNowButton.Visibility = Visibility.Visible;
                    ShowReconnectBanner();
                });
                return;
            }

            string banner = policy.BannerText(_options.DisplayTitle);
            _ = Dispatcher.BeginInvoke(() =>
            {
                StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
                RemoteImage.Opacity = 0.45;
                ReconnectText.Text = banner;
                StopReconnectButton.Visibility = Visibility.Visible;
                ReconnectNowButton.Visibility = Visibility.Collapsed;
                ShowReconnectBanner();
            });

            try { await Task.Delay(delay.Value, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            if (await ConnectQuadrumOnceAsync(isReconnect: true, ct).ConfigureAwait(false) != ReconnectResult.Retry)
                return;
        }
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
        if (_options.Devices.VncClipboard)
        {
            var driver = _vncDriver;
            _clipboard = new WindowsClipboard(() => driver.ClipboardOpen, content =>
            {
                if (content.Kind == ClipboardContent.Text) driver.SendClipboard(Encoding.UTF8.GetString(content.Data));
            });
            driver.Connected += _ => _clipboard.ReadNow();
            driver.ClipboardReceived += text => _clipboard.Put(new ClipboardContent(ClipboardContent.Text, Encoding.UTF8.GetBytes(text), Secret: false));
        }
        _vncKeyboard = new VncKeyboard(_vncDriver.SendKey, () => _vncDriver.SendsKeyPositions);
        _vncDriver.Connected += name => Dispatcher.BeginInvoke(() =>
        {
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
            RemoteImage.Opacity = 1.0;
            ReconnectStrip.Visibility = Visibility.Collapsed;
            PlaceholderText.Visibility = RemoteImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
            PlaceholderText.Text = "Waiting for screen…";
            if (!string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(_options.Title))
                TitleText.Text = name;
            if (_isFullScreen && !ChromeHost.IsMouseOver && _openMenuCount == 0)
                TuckFullScreenChrome();
            else
                UpdateFullScreenKeyCapture();
        });

        _vncDriver.Reconnecting += (banner, canStop) => Dispatcher.BeginInvoke(() =>
        {
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            RemoteImage.Opacity = 0.45;
            ReconnectText.Text = banner;
            StopReconnectButton.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Collapsed;
            ShowReconnectBanner();
        });

        _vncDriver.Ended += (message, exitCode) => Dispatcher.BeginInvoke(() =>
        {
            ExitCode = exitCode;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            RemoteImage.Opacity = 0.45;
            ReconnectText.Text = message;
            StopReconnectButton.Visibility = Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Visible;
            ShowReconnectBanner();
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

    private string? PromptVncPassword(bool lastOneFailed)
    {
        string? prompt = lastOneFailed ? $"{_options.DisplayTitle} did not accept the password. Try again (never saved):" : null;
        var dlg = new PasswordDialog(_options.DisplayTitle, prompt) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.EnteredPassword : null;
    }

    private void ApplyScaleMode()
    {
        bool fit = _scaleMode == ViewerScaleMode.Fit;
        RemoteImage.Stretch = fit ? Stretch.Uniform : Stretch.None;
        PictureScroller.HorizontalScrollBarVisibility = PictureScroller.VerticalScrollBarVisibility =
            fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        SetBarIcon(ScaleButton, fit ? "IconScaleFit" : "IconScaleActual", fit ? "Scale: fit to window" : "Scale: actual size");
        _rdpHost?.SetScaleMode(_scaleMode);
    }

    private void SetBarIcon(Button button, string icon, string tip)
    {
        ((System.Windows.Shapes.Path)button.Content).Data = (Geometry)Resources[icon];
        button.ToolTip = tip;
    }

    internal void SetFullScreen(bool enable)
    {
        if (_isFullScreen == enable) return;
        if (ChromeHost.IsKeyboardFocusWithin) GiveKeyboardToSession(); // the bar moves to another window
        _isFullScreen = enable;

        if (enable)
        {
            _restoreBounds = new Rect(Left, Top, Width, Height);
            _restoreState = WindowState;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            // The top bar is called by the screen's first pixel rows: the resize frame would keep the pointer's
            // messages from WPF there (also with NoResize), and the edge line would lie above the trigger.
            WindowChrome.GetWindowChrome(this).ResizeBorderThickness = new Thickness(0);
            OuterFrame.BorderThickness = new Thickness(1, 0, 1, 1);

            // 2563A: span all or chosen screens when configured; otherwise cover the current screen.
            // Exactly the screen's bounds, not Maximized: that is how Roda knows to take its bars away.
            var hwnd = new WindowInteropHelper(this).Handle;
            var span = ScreenSelectionOptions.ComputeSpanBounds(DisplayMonitors.Enumerate(), _options.Screens);
            if (span.HasValue)
                DisplayMonitors.Place(hwnd, span.Value.Left, span.Value.Top, span.Value.Width, span.Value.Height);
            else
                DisplayMonitors.CoverScreen(hwnd);

            FloatChrome(true);
            TopBorderlineTrigger.Visibility = Visibility.Visible;
            TuckFullScreenChrome();
            SetBarIcon(FullScreenButton, "IconWindowed", "Windowed");
            ShowTalkHint();
        }
        else
        {
            _chromeAutoHideTimer.Stop();
            ResizeMode = ResizeMode.CanResize;
            WindowChrome.GetWindowChrome(this).ResizeBorderThickness = new Thickness(5);
            OuterFrame.BorderThickness = new Thickness(1);
            WindowState = _restoreState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            if (_restoreBounds.Width >= MinWidth && _restoreBounds.Height >= MinHeight)
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
            FloatChrome(false);
            ChromeHost.Visibility = Visibility.Visible;
            TopBorderlineTrigger.Visibility = Visibility.Collapsed;
            SetBarIcon(FullScreenButton, "IconFullScreen", "Full screen");
            UpdateTalkSign();
            UpdateFullScreenKeyCapture();
        }
    }

    /// <summary>The window button on Roda's bar in the session: full screen is put away, a window fills the screen.</summary>
    internal void ToggleWindowFromRemote(bool inUse)
    {
        // any program in the session can send this: obey only while the user is in this window
        if (!inUse) return;
        if (_isFullScreen)
            WindowState = WindowState.Minimized;
        else
            SetFullScreen(true);
    }

    /// <summary>Moves the top chrome into the popup (full screen) or back into the window's own row.</summary>
    private void FloatChrome(bool floating)
    {
        if (floating == (ChromePopup.Child == ChromeHost)) return;
        if (floating)
        {
            RootGrid.Children.Remove(ChromeHost);
            ChromePopup.Child = ChromeHost;
        }
        else
        {
            ChromePopup.IsOpen = false;
            ChromePopup.Child = null;
            ChromeHost.Width = double.NaN;
            RootGrid.Children.Add(ChromeHost);
        }
    }

    private void SyncChromePopup()
    {
        bool open = _isFullScreen && IsActive && ChromeHost.Visibility == Visibility.Visible;
        if (open)
        {
            // a popup stays on one screen: across several, the bar takes the width of the first
            var hwnd = new WindowInteropHelper(this).Handle;
            double screen = DisplayMonitors.ScreenWidth(hwnd) / VisualTreeHelper.GetDpi(this).DpiScaleX;
            ChromeHost.Width = Math.Min(screen, RootGrid.ActualWidth > 0 ? RootGrid.ActualWidth : screen);
        }
        ChromePopup.IsOpen = open;
    }

    internal void RevealFullScreenChrome()
    {
        _chromeAutoHideTimer.Stop();
        ChromeHost.Visibility = Visibility.Visible;
        SyncChromePopup();
        // 2564A: Revealing chrome via borderline or Ctrl+Alt+Home gives Roda back its keys and bars.
        UpdateFullScreenKeyCapture();
    }

    private Button[] BarButtons =>
    [
        AppsButton, MicrophoneButton, AudioButton, CopyButton, PasteButton, SendKeysButton, ScaleButton, MinimizeButton, MaximizeButton, FullScreenButton, AboutButton, DisconnectButton,
        ReconnectNowButton, StopReconnectButton,
    ];

    private static bool IsBarShortcut(Key key) =>
        key == Key.Home && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt);

    /// <summary>2564A: Ctrl+Alt+Home shows the bar and gives it the keyboard; again, or Esc, gives it back to the session.</summary>
    private void MoveKeyboardToOrFromBar()
    {
        if (ChromeHost.IsKeyboardFocusWithin)
        {
            GiveKeyboardToSession();
            TuckFullScreenChrome();
            return;
        }
        if (_isFullScreen)
        {
            RevealFullScreenChrome();
            ViewportGrid.Focus(); // a popup gets its keys through this window, and the Remote Desktop control has them
        }
        foreach (var button in BarButtons) button.Focusable = true;
        BarButtons.First(b => b.IsVisible).Focus();
    }

    private void GiveKeyboardToSession()
    {
        (_terminalControl ?? _rdpHost?.Element ?? ViewportGrid).Focus();
        _rdpHost?.TakeKeyboard();
    }

    private void Viewport_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!ViewportGrid.IsKeyboardFocusWithin) return;
        foreach (var button in BarButtons) button.Focusable = false;
    }

    private void ChromeHost_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape && !IsBarShortcut(ActualKey(e))) return;
        MoveKeyboardToOrFromBar();
        e.Handled = true;
    }

    private void TuckFullScreenChrome()
    {
        _chromeAutoHideTimer.Stop();
        if (!_isFullScreen || ReconnectStrip.Visibility == Visibility.Visible || _openMenuCount > 0 || MicrophoneButton.IsMouseCaptured)
        {
            SyncChromePopup();
            UpdateFullScreenKeyCapture();
            return;
        }
        ChromeHost.Visibility = Visibility.Collapsed;
        SyncChromePopup();
        UpdateFullScreenKeyCapture();
    }

    private void ShowReconnectBanner()
    {
        _chromeAutoHideTimer.Stop();
        ReconnectStrip.Visibility = Visibility.Visible;
        ChromeHost.Visibility = Visibility.Visible;
        SyncChromePopup();
        UpdateFullScreenKeyCapture();
    }

    private void OnChromeAutoHideTick(object? sender, EventArgs e)
    {
        _chromeAutoHideTimer.Stop();
        if (_isFullScreen && !ChromeHost.IsMouseOver && !ChromeHost.IsKeyboardFocusWithin && ReconnectStrip.Visibility != Visibility.Visible && _openMenuCount == 0)
            TuckFullScreenChrome();
    }

    private void ChromeHost_MouseEnter(object sender, MouseEventArgs e)
    {
        _chromeAutoHideTimer.Stop();
    }

    private void ChromeHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isFullScreen && ReconnectStrip.Visibility != Visibility.Visible && _openMenuCount == 0)
        {
            _chromeAutoHideTimer.Stop();
            _chromeAutoHideTimer.Start();
        }
    }

    private void UpdateFullScreenKeyCapture()
    {
        bool captureActive = _isFullScreen
            && IsActive
            && ChromeHost.Visibility != Visibility.Visible;

        _rdpHost?.SetFullScreenKeyboardCapture(captureActive);
        // The Remote Desktop control keeps all keys from WPF: in a window the hook watches Ctrl+Alt+Home for it
        bool watchKeys = captureActive || (_rdpHost != null && IsActive);
        bool captureSystemKeys = captureActive && (_rdpHost != null || _vncDriver != null || _quadrumClient != null);
        FlushReleasedHookKeys(_keyboardHook.SetEngaged(watchKeys, captureSystemKeys));
    }

    private void DisengageFullScreenKeyCapture()
    {
        _rdpHost?.SetFullScreenKeyboardCapture(false);
        FlushReleasedHookKeys(_keyboardHook.SetEngaged(false, captureSystemKeys: false));
    }

    private void ForwardHookKey(uint vkCode, bool isUp)
    {
        _rdpHost?.SendKey(vkCode, isUp);
        if (_vncDriver != null)
        {
            var key = KeyInterop.KeyFromVirtualKey((int)vkCode);
            if (isUp) _vncKeyboard!.Release(key);
            else _vncKeyboard!.Press(key, Environment.TickCount, isRepeat: false);
        }
        else if (_quadrumClient != null && vkCode is > 0 and <= 0xFF)
        {
            if (vkCode == FullscreenKeyInterceptLogic.VkRControl && _quadrumClient.CanTalk)
            {
                MicrophoneButton.HoldKey(!isUp);
                return;
            }
            _quadrumClient.SendKey((ushort)vkCode, !isUp);
        }
    }

    private void FlushReleasedHookKeys(uint[] heldVkCodes)
    {
        foreach (uint vk in heldVkCodes)
            ForwardHookKey(vk, isUp: true);
    }

    private void TrackContextMenu(ContextMenu menu)
    {
        bool barHasKeyboard = ChromeHost.IsKeyboardFocusWithin;
        menu.Opened += (_, _) =>
        {
            _openMenuCount++;
            _chromeAutoHideTimer.Stop();
        };
        menu.Closed += (_, _) =>
        {
            _openMenuCount = Math.Max(0, _openMenuCount - 1);
            // in full screen the bar is a window of its own, and WPF gives the keyboard back to this one
            if (barHasKeyboard) Dispatcher.BeginInvoke(() => menu.PlacementTarget.Focus(), DispatcherPriority.Input);
            if (_isFullScreen && _openMenuCount == 0 && !ChromeHost.IsMouseOver && ReconnectStrip.Visibility != Visibility.Visible)
            {
                _chromeAutoHideTimer.Stop();
                _chromeAutoHideTimer.Start();
            }
        };
    }

    private void TopChromeBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (!_isFullScreen)
                ToggleMaximized();
            return;
        }
        if (!_isFullScreen && e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void TopBorderlineTrigger_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isFullScreen)
            RevealFullScreenChrome();
    }

    private async void AppsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_quadrumClient == null) return;
        var list = await _quadrumClient.ListWindowsAsync();
        var menu = AppsMenu(_quadrumClient, list.Windows ?? [], list.Screens ?? []);
        TrackContextMenu(menu);
        menu.IsOpen = true;
    }

    internal ContextMenu AppsMenu(QuadrumPeerClient client, List<RemoteWindowSummary> windows, List<RemoteScreenSummary> screens)
    {
        var menu = new ContextMenu { PlacementTarget = AppsButton };

        void AddDesktop(string label, int screen, bool isShown)
        {
            var item = new MenuItem { Header = label, IsChecked = _activeRemoteWindowId == 0 && isShown };
            item.Click += async (_, _) =>
            {
                _activeRemoteWindowId = 0;
                _activeRemoteScreen = screen;
                ApplySingleAppChrome(false, null);
                TitleText.Text = _options.DisplayTitle;
                Title = _options.DisplayTitle;
                await client.StartStreamAsync(0, 30, !client.IsAudioMuted, screen: screen);
            };
            menu.Items.Add(item);
        }

        if (screens.Count < 2) AddDesktop("Full desktop", screen: 0, isShown: true);
        bool isGone = screens.All(s => s.Number != _activeRemoteScreen); // the main one is shown then
        for (int i = 0; i < screens.Count && screens.Count > 1; i++)
        {
            var s = screens[i];
            AddDesktop($"Screen {i + 1}{(s.Main ? " (main)" : "")}, {s.Width} × {s.Height}", s.Number, isGone ? s.Main : s.Number == _activeRemoteScreen);
        }

        if (windows.Count > 0)
            menu.Items.Add(new Separator());

        foreach (var w in windows)
        {
            string label = string.IsNullOrWhiteSpace(w.ProcessName) ? w.Title : $"{w.Title} ({w.ProcessName})";
            var item = new MenuItem { Header = label, IsChecked = _activeRemoteWindowId == w.WindowId };
            RodaLanguage.SetKeep(item, true);
            uint wid = w.WindowId;
            string winTitle = w.Title;
            item.Click += async (_, _) =>
            {
                _activeRemoteWindowId = wid;
                string badge = !string.IsNullOrWhiteSpace(_options.MachineBadge)
                    ? _options.MachineBadge!
                    : _options.DisplayTitle;
                ApplySingleAppChrome(true, badge);
                RodaLanguage.SetKeep(TitleText, true);
                TitleText.Text = winTitle;
                Title = $"{winTitle} ({badge})";
                await client.StartStreamAsync(wid, 30, !client.IsAudioMuted);
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void AudioButton_Click(object sender, RoutedEventArgs e)
    {
        bool nextMuted;
        if (_rdpSound != null) nextMuted = _rdpSound.Muted = !_rdpSound.Muted;
        else if (_quadrumClient != null) _quadrumClient.SetAudioMuted(nextMuted = !_quadrumClient.IsAudioMuted);
        else return;
        SetBarIcon(AudioButton, nextMuted ? "IconSoundMuted" : "IconSoundOn", nextMuted ? "Sound: muted" : "Sound: on");
    }

    private void SendKeysButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SendKeysButton };
        void Add(string label, RemoteShortcut sc)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                if (_vncDriver != null) _vncDriver.SendShortcut(sc);
                else if (_quadrumClient != null) _quadrumClient.SendShortcut(sc);
                else if (_rdpHost != null && sc == RemoteShortcut.CtrlAltDel) _rdpHost.SendCtrlAltDel();
            };
            menu.Items.Add(item);
        }

        Add("Ctrl + Alt + Del", RemoteShortcut.CtrlAltDel);
        if (_rdpHost == null)
        {
            Add("Ctrl + Shift + Esc", RemoteShortcut.CtrlShiftEsc);
            menu.Items.Add(new Separator());
            Add("Alt + Tab", RemoteShortcut.AltTab);
            Add("Alt + F4", RemoteShortcut.AltF4);
            Add("Win + D", RemoteShortcut.WinD);
            Add("Win + R", RemoteShortcut.WinR);
        }
        TrackContextMenu(menu);
        menu.IsOpen = true;
    }

    private void ScaleButton_Click(object sender, RoutedEventArgs e)
    {
        _scaleMode = _scaleMode == ViewerScaleMode.Fit ? ViewerScaleMode.Actual : ViewerScaleMode.Fit;
        ApplyScaleMode();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        _terminalControl?.CopySelection();
        _terminalControl?.Focus();
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        _terminalControl?.PasteClipboard();
        _terminalControl?.Focus();
    }

    private void StartTerminalSession()
    {
        DisposeTerminalSession();

        RemoteImage.Visibility = Visibility.Collapsed;
        RdpSurfaceHost.Visibility = Visibility.Collapsed;
        TerminalSurfaceHost.Visibility = Visibility.Visible;
        ReconnectStrip.Visibility = Visibility.Collapsed;
        PlaceholderText.Visibility = Visibility.Collapsed;

        System.Windows.Media.Color canvas = ((System.Windows.Media.SolidColorBrush)FindResource("QuadrumCanvasBg")).Color;
        uint bg = 0xFF000000u | (uint)canvas.R << 16 | (uint)canvas.G << 8 | canvas.B;
        uint fg = 0xFFE6E9EFu;

        TerminalLaunchSpec spec = _options.ParsedProtocol == SessionProtocol.Wsl
            ? TerminalCommandBuilder.ForWsl(
                distribution: _options.WslDistro,
                username: _options.Username,
                workingDirectory: _options.WorkingDirectory,
                title: _options.Title != "Remote session" ? _options.Title : null)
            : TerminalCommandBuilder.ForSsh(
                host: _options.Host,
                port: _options.Port,
                username: _options.Username,
                jumpHost: _options.SshJumpHost ?? (_options.Gateway?.Kind == "ssh" ? _options.Gateway.Host : null),
                title: _options.Title != "Remote session" ? _options.Title : null);

        var session = new TerminalEngineSession(columns: 100, rows: 30, defaultForeground: fg, defaultBackground: bg);
        var control = new WpfTerminalControl(session, fontSize: 13.5);
        _terminalSession = session;
        _terminalControl = control;
        TerminalSurfaceHost.Content = control;

        TitleText.Text = spec.DisplayName;
        Title = spec.DisplayName;

        session.TitleChanged += t => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_terminalSession, session) || string.IsNullOrWhiteSpace(t)) return;
            RodaLanguage.SetKeep(TitleText, true);
            TitleText.Text = t;
            Title = t;
        });

        session.ProcessExited += code => Dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(_terminalSession, session)) return;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            ReconnectText.Text = $"{spec.DisplayName} ended (exit code {code}).";
            StopReconnectButton.Visibility = Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Visible;
            ShowReconnectBanner();
        });

        try
        {
            session.StartPty(spec);
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumOkDot");
            control.Focus();
            Keyboard.Focus(control);
        }
        catch (Exception ex)
        {
            ExitCode = QuadrumExitCodes.ConnectFailed;
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "QuadrumWarnDot");
            session.FeedOutputText($"\r\nCould not start '{spec.Executable}': {ex.Message}\r\n");
            ReconnectText.Text = $"Could not start {spec.DisplayName}: {ex.Message}";
            StopReconnectButton.Visibility = Visibility.Collapsed;
            ReconnectNowButton.Visibility = Visibility.Visible;
            ShowReconnectBanner();
        }
    }

    private void DisposeTerminalSession()
    {
        TerminalSurfaceHost.Content = null;
        _terminalControl?.Dispose();
        _terminalControl = null;
        _terminalSession?.Dispose();
        _terminalSession = null;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChromeHost.IsKeyboardFocusWithin) GiveKeyboardToSession();
        TuckFullScreenChrome();   // else the bar lies over the picture when the window comes back
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximized();

    /// <summary>Maximised keeps Roda's bars in sight. From full screen, the window goes there at once.</summary>
    private void ToggleMaximized()
    {
        if (_isFullScreen)
        {
            _restoreState = WindowState.Maximized;
            SetFullScreen(false);
        }
        else
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void FullScreenButton_Click(object sender, RoutedEventArgs e) => SetFullScreen(!_isFullScreen);

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        bool barHasKeyboard = ChromeHost.IsKeyboardFocusWithin;
        new AboutWindow(this).ShowDialog();
        // in full screen WPF gives the keyboard to this window itself, and the bar may be hidden by now
        if (barHasKeyboard && !AboutButton.Focus()) GiveKeyboardToSession();
    }

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        ExitCode = QuadrumExitCodes.NormalClose;
        _quadrumUserDisconnected = true;
        _quadrumCts?.Cancel();
        _vncDriver?.DisconnectByUser();
        _rdpHost?.DisconnectByUser();
        Close();
    }

    private void StopReconnectButton_Click(object sender, RoutedEventArgs e)
    {
        _vncDriver?.StopReconnect();
        _quadrumCts?.Cancel();
        if (_rdpHost != null)
        {
            if (_rdpReconnect.Phase == ReconnectPhase.Reconnecting)
            {
                _rdpRetryTimer.Stop();
                _rdpReconnect.StopByUser();
                ReconnectText.Text = _rdpReconnect.BannerText(_options.DisplayTitle);
                StopReconnectButton.Visibility = Visibility.Collapsed;
            }
            _rdpHost.DisconnectByUser();
        }
    }

    private void ReconnectNowButton_Click(object sender, RoutedEventArgs e)
    {
        ExitCode = QuadrumExitCodes.NormalClose;
        if (_vncDriver != null)
        {
            _vncDriver.ReconnectNow();
            return;
        }
        if (_quadrumClient != null)
        {
            _quadrumUserDisconnected = false;
            _quadrumCts?.Cancel();
            _quadrumCts?.Dispose();
            _quadrumCts = new CancellationTokenSource();
            PlaceholderText.Text = $"Connecting to {_options.DisplayTitle}…";
            ReconnectStrip.Visibility = Visibility.Collapsed;
            _ = ConnectQuadrumOnceAsync(isReconnect: false, _quadrumCts.Token);
            return;
        }
        if (_rdpHost != null)
        {
            RetryRdp();
            return;
        }
        if (_options.ParsedProtocol is SessionProtocol.Ssh or SessionProtocol.Wsl)
        {
            StartTerminalSession();
        }
    }

    private (int X, int Y) MapPointer(MouseEventArgs e)
    {
        var pos = e.GetPosition(RemoteImage);
        return DisplayMath.MapToRemotePixel(pos.X, pos.Y, RemoteImage.ActualWidth, RemoteImage.ActualHeight, _remoteWidth, _remoteHeight);
    }

    private static MouseButtons CurrentMouseButtons()
    {
        MouseButtons b = MouseButtons.None;
        if (Mouse.LeftButton == MouseButtonState.Pressed) b |= MouseButtons.Left;
        if (Mouse.MiddleButton == MouseButtonState.Pressed) b |= MouseButtons.Middle;
        if (Mouse.RightButton == MouseButtonState.Pressed) b |= MouseButtons.Right;
        return b;
    }

    private static int MapQuadrumMouseButton(MouseButton btn) => btn switch
    {
        MouseButton.Right => 1,
        MouseButton.Middle => 2,
        MouseButton.XButton1 => 3,
        MouseButton.XButton2 => 4,
        _ => 0,
    };

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isFullScreen && ChromeHost.Visibility == Visibility.Visible && ReconnectStrip.Visibility != Visibility.Visible && _openMenuCount == 0)
        {
            if (e.GetPosition(ViewportGrid).Y > 40)
                TuckFullScreenChrome();
        }

        if (_remoteWidth <= 0 || _remoteHeight <= 0 || PictureScroller.IsMouseOver) return;
        if (_vncDriver != null)
        {
            var (rx, ry) = MapPointer(e);
            _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
        }
        else if (_quadrumClient != null)
        {
            var (rx, ry) = MapPointer(e);
            _quadrumClient.SendMouse("move", rx, ry, _remoteWidth, _remoteHeight);
        }
    }

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ViewportGrid.Focus();
        if (_remoteWidth <= 0 || _remoteHeight <= 0 || PictureScroller.IsMouseOver) return;
        if (_vncDriver != null)
        {
            var (rx, ry) = MapPointer(e);
            _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
            e.Handled = true;
        }
        else if (_quadrumClient != null)
        {
            var (rx, ry) = MapPointer(e);
            _quadrumClient.SendMouse("down", rx, ry, _remoteWidth, _remoteHeight, MapQuadrumMouseButton(e.ChangedButton));
            e.Handled = true;
        }
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_remoteWidth <= 0 || _remoteHeight <= 0 || PictureScroller.IsMouseOver) return;
        if (_vncDriver != null)
        {
            var (rx, ry) = MapPointer(e);
            _vncDriver.SendPointer(rx, ry, CurrentMouseButtons());
            e.Handled = true;
        }
        else if (_quadrumClient != null)
        {
            var (rx, ry) = MapPointer(e);
            _quadrumClient.SendMouse("up", rx, ry, _remoteWidth, _remoteHeight, MapQuadrumMouseButton(e.ChangedButton));
            e.Handled = true;
        }
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_remoteWidth <= 0 || _remoteHeight <= 0 || PictureScroller.IsMouseOver) return;
        if (_vncDriver != null)
        {
            var (rx, ry) = MapPointer(e);
            MouseButtons wheel = e.Delta > 0 ? MouseButtons.WheelUp : MouseButtons.WheelDown;
            MouseButtons held = CurrentMouseButtons();
            _vncDriver.SendPointer(rx, ry, held | wheel);
            _vncDriver.SendPointer(rx, ry, held);
            e.Handled = true;
        }
        else if (_quadrumClient != null)
        {
            var (rx, ry) = MapPointer(e);
            _quadrumClient.SendMouse("wheel", rx, ry, _remoteWidth, _remoteHeight, wheelDelta: e.Delta);
            e.Handled = true;
        }
    }

    private static Key ActualKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key,
    };

    private void Viewport_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = ActualKey(e);

        if (IsBarShortcut(key))
        {
            MoveKeyboardToOrFromBar();
            e.Handled = true;
            return;
        }

        if (key == Key.RightCtrl && _quadrumClient?.CanTalk == true)
        {
            MicrophoneButton.HoldKey(true);
            e.Handled = true;
            return;
        }

        // 2564A: Windows keys go to the remote computer only while full screen
        if (!_isFullScreen && key is Key.LWin or Key.RWin)
            return;

        if (_vncDriver != null)
        {
            e.Handled = _vncKeyboard!.Press(key, e.Timestamp, e.IsRepeat);
        }
        else if (_quadrumClient != null)
        {
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk is > 0 and <= 0xFF)
            {
                _quadrumClient.SendKey((ushort)vk, true);
                e.Handled = true;
            }
        }
    }

    private void Viewport_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        Key key = ActualKey(e);
        if (key == Key.RightCtrl && _quadrumClient?.CanTalk == true)
        {
            MicrophoneButton.HoldKey(false);
            e.Handled = true;
            return;
        }

        if (!_isFullScreen && key is Key.LWin or Key.RWin)
            return;

        if (_vncDriver != null)
        {
            e.Handled = _vncKeyboard!.Release(key);
        }
        else if (_quadrumClient != null)
        {
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk is > 0 and <= 0xFF)
            {
                _quadrumClient.SendKey((ushort)vk, false);
                e.Handled = true;
            }
        }
    }

    private void Viewport_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;

        if (_vncDriver != null)
        {
            // Only text that no single key sent, such as an accent and a letter combined
            if (_vncDriver.SendsKeyPositions) return;
            foreach (char ch in e.Text.Where(c => c >= 0x20))
            {
                var sym = VncKeyMapper.FromChar(ch);
                _vncDriver.SendKey(sym, 0, true);
                _vncDriver.SendKey(sym, 0, false);
            }
        }
        else if (_quadrumClient != null)
        {
            string nonAscii = new(e.Text.Where(c => c >= 0x80).ToArray());
            if (nonAscii.Length > 0)
                _quadrumClient.SendText(nonAscii);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _resizeDebounce.Stop();
        _chromeAutoHideTimer.Stop();
        _talkHintTimer.Stop();
        _rdpRetryTimer.Stop();
        _keyboardHook.Dispose();
        _clipboard?.Dispose();
        _quadrumUserDisconnected = true;
        _quadrumCts?.Cancel();
        _quadrumClient?.Dispose();
        _quadrumCts?.Dispose();
        RdpSurfaceHost.Content = null;
        _rdpHost?.Dispose();
        _rdpHost = null;
        _rdpSound?.Dispose();
        _rdpMicrophone?.Dispose();
        DisposeTerminalSession();
        _loopbackDriver?.Dispose();
        _videoRenderer?.Dispose();
        _vncDriver?.Dispose();
        _vncTarget?.Dispose();
    }
}
