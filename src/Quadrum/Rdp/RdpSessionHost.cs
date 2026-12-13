using System.Windows;
using System.Windows.Forms.Integration;
using AxMSTSCLib;
using MSTSCLib;
using Quadrum.Core;

namespace Quadrum.Rdp;

/// <summary>
/// Hosts Windows' native RDP ActiveX control via Devolutions' MIT <c>Devolutions.MsRdpEx</c> interop package
/// (control only, never hooking mstsc.exe, card 2561A).
/// Enforces NLA (2566A), applies per-computer device redirection (2562A), dynamically resizes the remote desktop
/// on window/DPI changes (2563A), and forwards Windows keys only while full screen (2564A).
/// </summary>
public sealed class RdpSessionHost : IDisposable
{
    private readonly SessionLaunchOptions _options;
    private readonly WindowsFormsHost _host;
    private readonly AxMsRdpClient9NotSafeForScripting _rdp;
    private bool _connected;
    private bool _userClosed;
    private bool _disposed;

    public UIElement Element => _host;

    public event Action? Connected;
    public event Action<int>? AutoReconnecting; // attempt number
    public event Action<string, int>? Disconnected; // (message, exitCode)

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
        _rdp.CreateControl();

        _rdp.Server = _options.Host;
        if (!string.IsNullOrWhiteSpace(_options.Username))
            _rdp.UserName = _options.Username.Trim();

        _rdp.DesktopWidth = Math.Clamp(initialWidthPx, 640, 8192);
        _rdp.DesktopHeight = Math.Clamp(initialHeightPx, 480, 8192);
        _rdp.ColorDepth = 32;

        var adv = _rdp.AdvancedSettings9;
        adv.RDPPort = _options.Port is >= 1 and <= 65535 ? _options.Port : 3389;

        // 2566A: Network Level Authentication always; warn/stop on untrusted server certs
        adv.EnableCredSspSupport = true;
        adv.AuthenticationLevel = 2;

        // 2565A: Quiet auto-reconnect built into the RDP transport
        adv.EnableAutoReconnect = true;
        adv.MaxReconnectAttempts = 12;

        // 2563A: Fit & dynamically update remote display resolution
        adv.SmartSizing = _options.ParsedScale == ViewerScaleMode.Fit;

        // 2562A: Per-computer device redirection choices
        var dev = _options.Devices ?? new DeviceRedirectionOptions();
        adv.RedirectClipboard = dev.Clipboard;
        adv.AudioRedirectionMode = dev.AudioPlayback ? 0u : 2u; // 0 = bring to this computer, 2 = do not play
        adv.AudioCaptureRedirectionMode = dev.Microphone;
        adv.RedirectPrinters = dev.Printers;
        adv.RedirectSmartCards = dev.SmartCards;
        adv.RedirectDrives = dev.Drives is { Count: > 0 };
        adv.RedirectDevices = dev.Usb;

        // 2564A: Windows keys go to remote only when full screen
        _rdp.SecuredSettings3.KeyboardHookMode = _options.FullScreen ? 1 : 0;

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

        try
        {
            if (_rdp.GetOcx() is IMsRdpClientNonScriptable5 nonScriptable)
            {
                nonScriptable.AllowPromptingForCredentials = true;
                nonScriptable.PromptForCredentials = string.IsNullOrWhiteSpace(_options.Username);
                nonScriptable.WarnAboutClipboardRedirection = false;
                nonScriptable.WarnAboutDirectXRedirection = false;
                nonScriptable.WarnAboutPrinterRedirection = false;
                nonScriptable.WarnAboutSendingCredentials = false;
            }
        }
        catch
        {
        }

        _rdp.OnConnected += (_, _) =>
        {
            _connected = true;
            Connected?.Invoke();
            TryUpdateDisplay((uint)Math.Max(640, initialWidthPx), (uint)Math.Max(480, initialHeightPx), dpiScalePercent);
        };

        _rdp.OnAutoReconnecting2 += (_, e) =>
        {
            AutoReconnecting?.Invoke(e.attemptCount);
        };

        _rdp.OnDisconnected += (_, e) =>
        {
            bool wasConnected = _connected;
            _connected = false;
            // DiscReason 1 = local user disconnect, 2 = remote logoff, 3 = remote admin disconnect
            bool normal = _userClosed || e.discReason is 1 or 2;
            int exitCode = normal
                ? QuadrumExitCodes.NormalClose
                : wasConnected ? QuadrumExitCodes.ConnectionLost : QuadrumExitCodes.ConnectFailed;
            string msg = normal
                ? $"Disconnected from {_options.DisplayTitle}."
                : $"Remote Desktop disconnected (code {e.discReason}).";
            Disconnected?.Invoke(msg, exitCode);
        };

        _rdp.Connect();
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

    public void SetFullScreenKeyboardCapture(bool fullScreen)
    {
        try
        {
            _rdp.SecuredSettings3.KeyboardHookMode = fullScreen ? 1 : 0;
        }
        catch
        {
        }
    }

    public void TryUpdateDisplay(uint widthPx, uint heightPx, uint desktopScalePercent = 100)
    {
        if (!_connected || _disposed || widthPx < 200 || heightPx < 200) return;
        try
        {
            uint clampedScale = Math.Clamp(desktopScalePercent, 100u, 500u);
            _rdp.UpdateSessionDisplaySettings(widthPx, heightPx, widthPx, heightPx, 0, clampedScale, 100);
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
