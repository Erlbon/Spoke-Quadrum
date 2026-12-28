using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Quadrum.Core;
using Quadrum.Host;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>
/// Interactive LAN / Tailscale host window for <c>Quadrum.exe --host-mode</c> (cards 2911A, 2912A).
/// Displays the local IP addresses, TCP port, TLS SHA-256 fingerprint, and one-time/configured access PIN.
/// </summary>
public sealed class HostStatusWindow : Window
{
    private readonly QuadrumHostServer _server;
    private readonly TextBlock _statusText;
    private readonly TextBox _webUrlBox;
    private readonly CheckBox _webToggle;
    private readonly TalkButton _talk;
    private readonly TextBlock _talkText;
    private int _listeners;
    private readonly int _preferredWebPort;
    private QuadrumWebViewerServer? _webServer;

    public HostStatusWindow(SessionLaunchOptions options)
    {
        WindowIcon.Follow(this);
        Title = "Spoke-Quadrum Host (LAN / Tailscale)";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "QuadrumSurface");
        SetResourceReference(ForegroundProperty, "QuadrumText");
        FontFamily = new FontFamily("Jost, Segoe UI, sans-serif");
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Quadrum;component/Themes/Buttons.xaml", UriKind.Relative) });
        var raised = (Style)Resources["RodaRaisedButton"];

        int port = options.Port is >= 1 and <= 65535
            ? options.Port
            : SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
        _preferredWebPort = options.WebPort is >= 1 and <= 65535 ? options.WebPort : port + 1;

        _server = new QuadrumHostServer(IPAddress.Any, port, configDir: options.ResolveConfigDir()) { OffersVoice = true };
        _statusText = new TextBlock { Text = "Starting host…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };

        _talkText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        _talk = CreateTalkButton();
        _talk.TalkingChanged += talking =>
        {
            _server.SetTalking(talking);
            ShowVoice();
        };
        _talk.RefusedRemotePress += () => _talkText.Text = "Only the person at this computer can turn its microphone on.";

        _server.OnVoiceChanged = () => Dispatcher.BeginInvoke(ShowVoice);
        _server.OnMicrophoneFailed = () => Dispatcher.BeginInvoke(() =>
        {
            _talk.TurnOff();
            TalkButton.ShowMicrophoneFailed(this);
        });
        _server.OnStatus = msg => Dispatcher.BeginInvoke(() => _statusText.Text = msg);
        try
        {
            _server.Start();
        }
        catch
        {
            _server.Dispose();
            throw;
        }

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "Sharing this computer on LAN & Tailscale",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        });
        root.Children.Add(new TextBlock
        {
            Text = "Anyone with the access PIN can see and control this computer. Connections are direct: Quadrum uses no server on the internet.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 12),
        });

        var ips = GetLocalIpv4Addresses().ToList();
        string primaryIp = ips.FirstOrDefault() ?? "127.0.0.1";
        string addresses = ips.Count > 0
            ? string.Join(", ", ips.Select(ip => $"{ip}:{_server.BoundPort}"))
            : $"127.0.0.1:{_server.BoundPort}";

        AddReadOnlyField(root, "Address (LAN / Tailscale)", addresses, mono: true);
        AddReadOnlyField(root, "Access PIN", _server.Pin, mono: true);
        AddReadOnlyField(root, "TLS SHA-256 fingerprint", _server.CertFingerprint, mono: true);

        // Opt-in LAN browser viewer (cards 2578A, 2912A: off by default unless --web-port is set or ticked)
        _webToggle = new CheckBox
        {
            Content = $"Enable LAN browser viewer (HTTPS port {_preferredWebPort})",
            IsChecked = options.WebPort > 0,
            Margin = new Thickness(0, 6, 0, 4),
        };
        AutomationProperties.SetName(_webToggle, "Enable LAN browser viewer");
        _webUrlBox = new TextBox
        {
            IsReadOnly = true,
            Visibility = Visibility.Collapsed,
            FontFamily = new FontFamily("Consolas, Courier New"),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 0, 0, 6),
        };
        AutomationProperties.SetName(_webUrlBox, "LAN browser viewer URL");

        void SyncWebServer()
        {
            if (_webToggle.IsChecked == true)
            {
                if (_webServer == null)
                {
                    try
                    {
                        _webServer = new QuadrumWebViewerServer(IPAddress.Any, _preferredWebPort, _server.Certificate, _server.Pin);
                        _webServer.OnStatus = msg => Dispatcher.BeginInvoke(() => _statusText.Text = msg);
                        _webServer.Start();
                        _webUrlBox.Text = $"https://{primaryIp}:{_webServer.BoundPort}/";
                        _webUrlBox.Visibility = Visibility.Visible;
                    }
                    catch (Exception ex)
                    {
                        _statusText.Text = $"Browser viewer could not start: {ex.Message}";
                        _webToggle.IsChecked = false;
                    }
                }
            }
            else
            {
                _webServer?.Dispose();
                _webServer = null;
                _webUrlBox.Visibility = Visibility.Collapsed;
            }
        }

        _webToggle.Checked += (_, _) => SyncWebServer();
        _webToggle.Unchecked += (_, _) => SyncWebServer();
        root.Children.Add(_webToggle);
        root.Children.Add(_webUrlBox);
        if (options.WebPort > 0) SyncWebServer();

        root.Children.Add(CreateTalkRow());
        ShowVoice();
        root.Children.Add(_statusText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var copyPin = new Button
        {
            Content = "Copy PIN",
            Style = raised,
            Focusable = true,
            MinWidth = 92,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(10, 5, 10, 5),
        };
        AutomationProperties.SetName(copyPin, "Copy PIN");
        copyPin.Click += (_, _) =>
        {
            try { Clipboard.SetText(_server.Pin); } catch { }
            _statusText.Text = "PIN copied to clipboard.";
        };

        var stop = new Button
        {
            Content = "Stop sharing",
            Style = raised,
            Focusable = true,
            MinWidth = 104,
            Padding = new Thickness(10, 5, 10, 5),
        };
        AutomationProperties.SetName(stop, "Stop sharing");
        stop.Click += (_, _) => Close();

        buttons.Children.Add(copyPin);
        buttons.Children.Add(stop);
        root.Children.Add(buttons);
        Content = root;

        Closed += (_, _) =>
        {
            _webServer?.Dispose();
            _server.Dispose();
        };
    }

    private TalkButton CreateTalkButton()
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = (Geometry)Resources["IconMicrophone"],
            Style = (Style)Resources["BarIcon"],
            Margin = new Thickness(0, 0, 7, 0),
        };
        var button = new TalkButton
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock() } },
            Style = (Style)Resources[typeof(TalkButton)],
            Focusable = true,
            Height = 36,
            MinWidth = 184, // the same with either text
            FontSize = 14,
            ToolTip = "Hold to talk. Click to leave it on.",
        };
        AutomationProperties.SetName(button, "Microphone");
        return button;
    }

    private UIElement CreateTalkRow()
    {
        AutomationProperties.SetLiveSetting(_talkText, AutomationLiveSetting.Polite);
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
        row.Children.Add(_talk);
        row.Children.Add(_talkText);
        var rule = new Border { Height = 4, BorderThickness = new Thickness(0, 1, 0, 1), Margin = new Thickness(0, 6, 0, 0) };
        rule.SetResourceReference(Border.BorderBrushProperty, "QuadrumDoubleLine");
        return new StackPanel { Children = { rule, row } };
    }

    private void ShowVoice()
    {
        int before = _listeners;
        _listeners = _server.Listeners;
        if (_listeners == 0 || _listeners > before) _talk.TurnOff(); // nobody new hears a microphone that was left on for another

        _talk.IsEnabled = _listeners > 0;
        ((TextBlock)((StackPanel)_talk.Content).Children[1]).Text = _talk.IsTalking ? "Your microphone is on" : "Hold to talk";
        _talkText.Text = (_listeners > 0, _talk.IsTalking, _server.SomeoneTalks) switch
        {
            (false, _, _) => "You can talk when someone is connected",
            (_, true, true) => "Both microphones are on",
            (_, true, false) => "The other person hears you",
            (_, false, true) => "The other person is talking",
            _ => "Your microphone is off",
        };
    }

    private static void AddReadOnlyField(Panel parent, string label, string value, bool mono)
    {
        parent.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 2),
        });
        var box = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = mono ? new FontFamily("Consolas, Courier New") : parent.GetValue(TextBlock.FontFamilyProperty) as FontFamily,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 0, 0, 6),
        };
        AutomationProperties.SetName(box, label);
        parent.Children.Add(box);
    }

    private static IEnumerable<string> GetLocalIpv4Addresses()
    {
        var results = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        results.Add(ua.Address.ToString());
                }
            }
        }
        catch
        {
        }
        return results;
    }
}
