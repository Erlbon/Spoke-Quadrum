using System.Windows;
using System.Windows.Forms.Integration;
using AxMSTSCLib;
using MSTSCLib;
using Quadrum.Core;

namespace Quadrum.Rdp;

/// <summary>
/// Hosts Windows' native RDP ActiveX control via Devolutions' MIT <c>Devolutions.MsRdpEx</c> interop package
/// (control only, never hooking mstsc.exe, card 2561A).
/// Offers NLA (2566A), applies per-computer device redirection (2562A), dynamically resizes the remote desktop
/// on window/DPI changes (2563A), and forwards Windows keys only while full screen (2564A).
/// </summary>
public sealed class RdpSessionHost : IDisposable
{
    private readonly SessionLaunchOptions _options;
    private readonly WindowsFormsHost _host;
    private readonly AxMsRdpClient9NotSafeForScripting _rdp;
    // Roda in the session opens this channel to ask for the window (its RemoteSessionButtons); at most 7 characters
    private const string RemoteWindowChannel = "RODAWIN";

    private bool _connectStarted;
    private bool _connected;
    private bool _userClosed;
    private bool _disposed;
    private bool _switchingKeyCapture;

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
        _rdp = new AxMsRdpClient9NotSafeForScripting();
        _host = new WindowsFormsHost
        {
            Child = _rdp,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
    }

    public void Connect(int initialWidthPx, int initialHeightPx, uint dpiScalePercent = 100)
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
        var dev = _options.Devices ?? new DeviceRedirectionOptions();
        adv.RedirectClipboard = dev.Clipboard;
        adv.AudioRedirectionMode = dev.AudioPlayback ? 0u : 2u; // 0 = bring to this computer, 2 = do not play
        adv.AudioCaptureRedirectionMode = dev.Microphone;
        adv.RedirectPrinters = dev.Printers;
        adv.RedirectSmartCards = dev.SmartCards;
        adv.RedirectDrives = false;
        adv.RedirectDevices = dev.Usb;

        // 2564A: Container-handled fullscreen (keeps ActiveX inside ViewerWindow without Microsoft's bar)
        // + KeyboardHookMode = 2 ("Apply Windows key combinations only in full screen"), set pre-connect.
        // Runtime toggling is driven by _rdp.FullScreen in SetFullScreenKeyboardCapture().
        adv.ContainerHandledFullScreen = 1;
        adv.DisplayConnectionBar = false;
        adv.EnableWindowsKey = 1;
        _rdp.SecuredSettings3.KeyboardHookMode = 2;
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

        _rdp.CreateVirtualChannels(RemoteWindowChannel);
        _rdp.OnChannelReceivedData += (_, e) =>
        {
            if (e.chanName == RemoteWindowChannel && e.data == "window")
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

        _rdp.OnConnected += (_, _) =>
        {
            _connected = true;
            Connected?.Invoke();
        };

        // The display cannot be resized before sign-in is done, so say "connected" again then
        _rdp.OnLoginComplete += (_, _) => Connected?.Invoke();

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
            _connected = false;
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

        _rdp.Connect();
    }

    /// <summary>Connects the same control again after a drop (2565A).</summary>
    public void Reconnect(int widthPx, int heightPx)
    {
        if (_disposed || _connected || _rdp.Connected != 0) return;
        _userClosed = false;
        _rdp.DesktopWidth = Math.Max(640, widthPx) & ~1;
        _rdp.DesktopHeight = Math.Max(480, heightPx);
        _rdp.Connect();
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
    /// Updates the embedded ActiveX fullscreen flag, which dynamically engages or disengages
    /// Windows-key capture under pre-connect <c>KeyboardHookMode = 2</c> and <c>ContainerHandledFullScreen = 1</c>.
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
        if (!_connected || _disposed || widthPx < 200 || heightPx < 200) return;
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
                d.DeviceScalePercent);
        }
        catch
        {
        }
    }

    public void SendCtrlAltDel()
    {
        try
        {
            if (_rdp.GetOcx() is not IMsRdpClientNonScriptable5 ns) return;
            void SendOne(int scanCode, bool keyUp)
            {
                bool up = keyUp;
                int code = scanCode;
                ns.SendKeys(1, ref up, ref code);
            }
            SendOne(0x1D, false); // LCtrl down
            SendOne(0x38, false); // LAlt down
            SendOne(0x53, false); // Delete down
            SendOne(0x53, true);  // Delete up
            SendOne(0x38, true);  // LAlt up
            SendOne(0x1D, true);  // LCtrl up
        }
        catch
        {
        }
    }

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
        try { if (_connected) _rdp.Disconnect(); } catch { }
        try { _host.Dispose(); } catch { }
        try { _rdp.Dispose(); } catch { }
    }
}
