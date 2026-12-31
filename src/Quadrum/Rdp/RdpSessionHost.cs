using System.Windows;
using System.Windows.Forms.Integration;
using AxMSTSCLib;
using MSTSCLib;
using Quadrum.Core;

namespace Quadrum.Rdp;

/// <summary>
/// Hosts IronRDP's Remote Desktop control (4251A), which answers to the calls of the one in Windows; their
/// definitions come from Devolutions' MIT <c>Devolutions.MsRdpEx</c> package.
/// Offers NLA (2566A), applies per-computer device redirection (2562A), dynamically resizes the remote desktop
/// on window/DPI changes (2563A), and takes keys from Quadrum's own hook while full screen (2564A).
/// </summary>
public sealed class RdpSessionHost : IDisposable
{
    private readonly SessionLaunchOptions _options;
    private readonly WindowsFormsHost _host;
    private readonly IronRdpControl _rdp = new();
    // Roda in the session opens this channel to ask for the window (its RemoteSessionButtons); at most 7 characters
    private const string RemoteWindowChannel = "RODAWIN";

    private string SignInTarget => $"Spoke-Quadrum:{_options.Username?.Trim()}@{_options.Host}:{_rdp.AdvancedSettings9.RDPPort}";
    private RdpSignIn? _signIn;

    private bool _connectStarted;
    private readonly System.Windows.Threading.DispatcherTimer _lineCheck = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _connected;
    private bool _signedIn;
    private bool _userClosed;
    private bool _disposed;
    private bool _switchingKeyCapture;
    private bool _connectingAgain;

    public UIElement Element => _host;

    public event Action? Connected;
    public event Action<int>? AutoReconnecting; // attempt number
    public event Action<string, int, int>? Disconnected; // (message, exitCode, disconnect reason)
    public event Action? SignedOut; // instead of Disconnected
    public event Action<bool>? FullScreenRequested;
    public event Action? WindowToggleRequested;

    public RdpSessionHost(SessionLaunchOptions options)
    {
        _options = options;
        _host = new WindowsFormsHost
        {
            Child = _rdp,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    public void Connect(int initialWidthPx, int initialHeightPx, uint dpiScalePercent = 100)
    {
        Prepare(initialWidthPx, initialHeightPx, dpiScalePercent);
        SignInAndConnect(refused: false);
    }

    /// <summary>All of <see cref="Connect"/> before the password box and the network.</summary>
    internal void Prepare(int initialWidthPx, int initialHeightPx, uint dpiScalePercent = 100)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(RdpSessionHost));
        if (_connectStarted)
            throw new InvalidOperationException("RdpSessionHost is single-use; create a new instance to reconnect.");
        _connectStarted = true;

        _rdp.CreateControl();

        var initialDisplay = DisplayMath.ComputeRdpDisplaySettings(
            (uint)Math.Max(640, initialWidthPx),
            (uint)Math.Max(480, initialHeightPx),
            dpiScalePercent);

        _rdp.Server = _options.Host;
        if (!string.IsNullOrWhiteSpace(_options.Username))
            _rdp.UserName = _options.Username.Trim();

        _rdp.DesktopWidth = (int)initialDisplay.WidthPx;
        _rdp.DesktopHeight = (int)initialDisplay.HeightPx;
        _rdp.ColorDepth = 32;

        var adv = _rdp.AdvancedSettings9;
        adv.RDPPort = _options.Port is >= 1 and <= 65535 ? _options.Port : 3389;

        // 2566A: offer Network Level Authentication, but a server without it is not refused; warn when the server's identity cannot be verified
        adv.EnableCredSspSupport = true;
        adv.AuthenticationLevel = 2;

        // 2565A: Quiet auto-reconnect built into the RDP transport
        adv.EnableAutoReconnect = true;
        adv.MaxReconnectAttempts = 12;

        // 2563A: Fit & dynamically update remote display resolution
        adv.SmartSizing = _options.ParsedScale == ViewerScaleMode.Fit;

        // 2562A: Per-computer device redirection choices.
        // Keep global RedirectDrives off and toggle individual drives via IMsRdpDriveCollection below
        // so only the drives picked by the user are redirected.
        var dev = _options.Devices;
        adv.RedirectClipboard = dev.Clipboard;
        adv.AudioRedirectionMode = dev.AudioPlayback ? 0u : 2u; // 0 = bring to this computer, 2 = do not play
        adv.RedirectPrinters = dev.Printers;
        adv.RedirectSmartCards = dev.SmartCards;
        adv.RedirectDrives = false;
        adv.RedirectDevices = dev.Usb;

        // 2564A: the window goes full screen, not the control in it, and Quadrum's own hook passes the Windows keys on
        adv.ContainerHandledFullScreen = 1;
        adv.DisplayConnectionBar = false;
        adv.EnableWindowsKey = 1;
        _rdp.SecuredSettings3.KeyboardHookMode = 0;
        _rdp.FullScreen = _options.FullScreen;

        // 2567A: RD Gateway configuration when assigned to this computer
        if (_options.Gateway is { IsRdGateway: true } gw)
        {
            try
            {
                var ts = _rdp.TransportSettings2;
                ts.GatewayHostname = gw.Host.Trim();
                ts.GatewayUsageMethod = 1u;        // Always use RD Gateway
                ts.GatewayProfileUsageMethod = 1u; // Use explicit gateway settings
                ts.GatewayCredsSource = 4u;        // Ask / any supported credential source
                ts.GatewayCredSharing = 1u;
                if (!string.IsNullOrWhiteSpace(gw.User))
                    ts.GatewayUsername = gw.User.Trim();
            }
            catch
            {
            }
        }

        // 2563A: Multi-monitor selection ("all" or specific picked screens)
        if (_options.Screens != null && _options.Screens.ParsedMode != ScreenSelectionMode.ThisScreen)
        {
            try
            {
                if (_rdp.GetOcx() is IMsRdpExtendedSettings ext)
                {
                    object useMulti = true;
                    ext.set_Property("UseMultimon", ref useMulti);
                    if (_options.Screens.ParsedMode == ScreenSelectionMode.SelectedScreens)
                    {
                        string csv = _options.Screens.FormatSelectedMonitorsCsv();
                        if (!string.IsNullOrEmpty(csv))
                        {
                            object sel = csv;
                            ext.set_Property("SelectedMonitors", ref sel);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        object hostReports = true; // the window says it itself; IronRDP's own message would stay on top after a drop
        ((IMsRdpExtendedSettings)_rdp.GetOcx()!).set_Property("IronRdpHostReportsFailures", ref hostReports);

        _rdp.CreateVirtualChannels(RemoteWindowChannel);
        _rdp.OnChannelReceivedData += (_, e) =>
        {
            // Roda sends UTF-16, and the control hands the bytes over one by one
            if (e.chanName == RemoteWindowChannel && e.data.Replace("\0", "") == "window")
                WindowToggleRequested?.Invoke();
        };

        try
        {
            if (_rdp.GetOcx() is IMsRdpClientNonScriptable5 nonScriptable)
            {
                nonScriptable.AllowPromptingForCredentials = true;
                nonScriptable.WarnAboutClipboardRedirection = false;
                nonScriptable.WarnAboutDirectXRedirection = false;
                nonScriptable.WarnAboutPrinterRedirection = false;
                nonScriptable.WarnAboutSendingCredentials = false;

                ApplySelectedDrives(nonScriptable, dev.Drives);
            }
        }
        catch
        {
        }

        if (_rdp.GetOcx() is IMsRdpClientNonScriptable7 { CameraRedirConfigCollection: { } cameras })
        {
            cameras.RedirectByDefault = dev.Camera;
            cameras.Rescan();
        }

        // A line that died while nothing was sent looks alive: an empty message on our own channel finds out.
        // IronRDP's own keep-alive moves the mouse over there, and that PC would never lock.
        _lineCheck.Tick += (_, _) =>
        {
            try { _rdp.SendOnVirtualChannel(RemoteWindowChannel, " "); } catch { }
        };

        _rdp.OnConnected += (_, _) =>
        {
            _connected = true;
            _lineCheck.Start();
            Connected?.Invoke();
        };

        // The display cannot be resized before sign-in is done, so say "connected" again then
        _rdp.OnLoginComplete += (_, _) => { _signedIn = true; KeepSignIn(); Connected?.Invoke(); };

        _rdp.OnAutoReconnected += (_, _) => Connected?.Invoke();

        _rdp.OnAutoReconnecting2 += (_, e) =>
        {
            AutoReconnecting?.Invoke(e.attemptCount);
        };

        _rdp.OnRequestGoFullScreen += (_, _) => { if (!_switchingKeyCapture) FullScreenRequested?.Invoke(true); };
        _rdp.OnRequestLeaveFullScreen += (_, _) => { if (!_switchingKeyCapture) FullScreenRequested?.Invoke(false); };

        _rdp.OnDisconnected += (_, e) =>
        {
            bool wasConnected = _connected;
            _connected = _signedIn = false;
            _lineCheck.Stop();
            if (_connectingAgain)
            {
                _connectingAgain = false;
                ConnectOnceClosed(refused: false);
                return;
            }
            string why = _rdp.GetErrorDescription((uint)e.discReason, (uint)_rdp.ExtendedDisconnectReason);
            if (!_userClosed && RdpDisconnect.IsRefusedSignIn(why))
            {
                RdpSignIn.Forget(SignInTarget);
                ConnectOnceClosed(refused: true);
                return;
            }
            if (RdpDisconnect.IsSignOut((int)_rdp.ExtendedDisconnectReason))
            {
                SignedOut?.Invoke();
                return;
            }
            // DiscReason 1 = local disconnect, 2 = remote, by the user, 3 = remote, by the server
            bool normal = _userClosed || e.discReason is 1 or 2;
            int exitCode = normal
                ? QuadrumExitCodes.NormalClose
                : wasConnected ? QuadrumExitCodes.ConnectionLost : QuadrumExitCodes.ConnectFailed;
            string msg = normal
                ? $"Disconnected from {_options.DisplayTitle}."
                : $"Remote Desktop disconnected (code {e.discReason}).";
            Disconnected?.Invoke(msg, exitCode, e.discReason);
        };
    }

    // The control cannot connect inside its own message that it is disconnected
    private void ConnectOnceClosed(bool refused) => _host.Dispatcher.BeginInvoke(() =>
    {
        try { SignInAndConnect(refused); }
        catch (Exception ex) { Disconnected?.Invoke($"Could not start Remote Desktop: {ex.Message}", QuadrumExitCodes.ConnectFailed, 0); }
    });

    /// <summary>
    /// Connects again with the microphone: the control offers one only when it connects. False when the line is down;
    /// the next try then brings it.
    /// </summary>
    public bool ConnectAgainWithMicrophone()
    {
        _options.Devices.Microphone = true;
        if (!_connected) return false;
        _connectingAgain = true;
        _rdp.Disconnect();
        return true;
    }

    /// <summary>The control has no box that remembers a password, so Quadrum asks and hands it over.</summary>
    private void SignInAndConnect(bool refused)
    {
        if (_disposed) return;
        string? user = refused ? _signIn?.User : _options.Username?.Trim();
        if (refused) _signIn = null;
        _signIn ??= refused ? null : RdpSignIn.Saved(SignInTarget);
        _signIn ??= RdpSignIn.Ask(new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(_host)!).Handle, _options.Host, user, refused);
        if (_disposed) return;   // closed while the box was open
        if (_signIn == null)
        {
            Disconnected?.Invoke($"Not signed in to {_options.DisplayTitle}.", QuadrumExitCodes.ConnectFailed, 0);
            return;
        }
        _rdp.UserName = _signIn.User;
        _rdp.AdvancedSettings9.AudioCaptureRedirectionMode = _options.Devices.Microphone;
        ((IMsRdpClientNonScriptable5)_rdp.GetOcx()!).ClearTextPassword = _signIn.Password;
        _rdp.Connect();
    }

    private void KeepSignIn()
    {
        if (_signIn is not { Remember: true }) return;
        _signIn.Save(SignInTarget);
        _signIn = _signIn with { Remember = false };
    }

    /// <summary>Connects the same control again after a drop (2565A).</summary>
    public void Reconnect(int widthPx, int heightPx)
    {
        if (_disposed || _connected || _rdp.Connected != 0) return;
        _userClosed = false;
        _rdp.DesktopWidth = Math.Max(640, widthPx) & ~1;
        _rdp.DesktopHeight = Math.Max(480, heightPx);
        SignInAndConnect(refused: false);
    }

    private static void ApplySelectedDrives(IMsRdpClientNonScriptable3 nonScriptable, IReadOnlyCollection<string>? selectedDrives)
    {
        try
        {
            var drives = nonScriptable.DriveCollection;
            if (drives == null) return;
            drives.RescanDrives(false);
            uint count = drives.DriveCount;
            for (uint i = 0; i < count; i++)
            {
                var drive = drives.get_DriveByIndex(i);
                if (drive == null) continue;
                drive.RedirectionState = DeviceRedirectionOptions.MatchesDrive(drive.Name, selectedDrives);
            }
        }
        catch
        {
        }
    }

    public void SetScaleMode(ViewerScaleMode mode)
    {
        try
        {
            _rdp.AdvancedSettings9.SmartSizing = mode == ViewerScaleMode.Fit;
        }
        catch
        {
        }
    }

    /// <summary>
    /// Tells the control whether the window is full screen, so that its Ctrl+Alt+Break asks for the other of the two.
    /// </summary>
    public void SetFullScreenKeyboardCapture(bool fullScreen)
    {
        if (_disposed) return;
        try
        {
            // the control answers this with a request to go or leave full screen: our own echo, not the user's
            _switchingKeyCapture = true;
            _rdp.FullScreen = fullScreen;
        }
        catch
        {
        }
        finally { _switchingKeyCapture = false; }
    }

    public void TryUpdateDisplay(uint widthPx, uint heightPx, uint desktopScalePercent = 100)
    {
        if (!_signedIn || _disposed || widthPx < 200 || heightPx < 200) return; // a size sent during sign-in can get lost
        try
        {
            var d = DisplayMath.ComputeRdpDisplaySettings(widthPx, heightPx, desktopScalePercent);
            _rdp.UpdateSessionDisplaySettings(
                d.WidthPx,
                d.HeightPx,
                d.PhysicalWidthMm,
                d.PhysicalHeightMm,
                0,
                d.DesktopScalePercent,
                100); // the device scale: IronRDP refuses any other
        }
        catch
        {
        }
    }

    /// <summary>Gives the session the keyboard: IronRDP does not take it before a click in the picture.</summary>
    public void TakeKeyboard()
    {
        if (_connected && !_disposed) _rdp.Focus();
    }

    public void SendCtrlAltDel()
    {
        uint[] keys = [FullscreenKeyInterceptLogic.VkLControl, FullscreenKeyInterceptLogic.VkLMenu, 0x2E];
        foreach (uint key in keys) SendKey(key, isUp: false);
        foreach (uint key in keys.Reverse()) SendKey(key, isUp: true);
    }

    /// <summary>
    /// A Ctrl tap while Alt is down: the control lets go of Alt when it loses the focus, and Alt alone opens a menu there.
    /// </summary>
    public void MaskHeldAlt()
    {
        SendKey(FullscreenKeyInterceptLogic.VkLControl, isUp: false);
        SendKey(FullscreenKeyInterceptLogic.VkLControl, isUp: true);
    }

    public void SendKey(uint virtualKey, bool isUp)
    {
        if (!_connected || _disposed) return;
        uint scan = MapVirtualKey(virtualKey, 4); // MAPVK_VK_TO_VSC_EX: 0xE0 in the high byte marks an extended key
        bool extended = scan > 0xFF;
        int keyData = 1 | (int)((scan & 0xFF) << 16) | (extended ? 1 << 24 : 0); // as lParam of WM_KEYDOWN
        try { ((IMsRdpClientNonScriptable5)_rdp.GetOcx()!).SendKeys(1, ref isUp, ref keyData); }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    public void DisconnectByUser()
    {
        _userClosed = true;
        try
        {
            if (_connected) _rdp.Disconnect();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _userClosed = true;
        _lineCheck.Stop();
        try { if (_connected) _rdp.Disconnect(); } catch { }
        try { _host.Dispose(); } catch { }
        try { _rdp.Dispose(); } catch { }
    }
}
