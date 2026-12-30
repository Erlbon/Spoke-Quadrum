using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Quadrum.Core;
using Quadrum.Host;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>
/// Interactive LAN / Tailscale host window for <c>Quadrum.exe --host-mode</c> (cards 2911A, 2912A).
/// Displays the local IP addresses, TCP port, user name and TLS SHA-256 fingerprint.
/// </summary>
public sealed class HostStatusWindow : Window
{
    private readonly QuadrumHostServer _server;
    private readonly WindowsClipboard _clipboard;
    private readonly TextBlock _statusText;
    private readonly StackPanel _visitorRows = new();
    private readonly SharingSign _sign;
    private readonly SharingPipe? _pipe;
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
        SetResourceReference(StyleProperty, "RodaDialog");

        int port = options.Port is >= 1 and <= 65535
            ? options.Port
            : SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
        _preferredWebPort = options.WebPort is >= 1 and <= 65535 ? options.WebPort : port + 1;

        _server = new QuadrumHostServer(IPAddress.Any, port, configDir: options.ResolveConfigDir()) { OffersVoice = true, SharesClipboard = true };
        _clipboard = new WindowsClipboard(() => _server.SomeoneTakesClipboard, _server.SendClipboard);
        _server.OnClipboard = _clipboard.Put;
        _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };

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
        _server.Access.Ask = AskFirst;
        _server.Access.OnChanged = () => Dispatcher.BeginInvoke(ShowVisitors);
        _sign = new SharingSign(Close);
        try
        {
            _server.Start();
        }
        catch
        {
            _clipboard.Dispose();
            _server.Dispose();
            throw;
        }
        _pipe = SharingPipe.Open(SharingPipe.NameFor(service: false), _server.Access, show: () => Dispatcher.BeginInvoke(() =>
        {
            WindowState = WindowState.Normal;
            Activate();
        }));
        _statusText.Text = $"Quadrum Host listening on port {_server.BoundPort}";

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
            Text = "On the other computer, sign in with your Windows user and password. You are told here, and can say no. Without them, you have to let the person in. Connections are direct: Quadrum uses no server on the internet.",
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
        AddReadOnlyField(root, "User name", WindowsIdentity.GetCurrent().Name, mono: true);
        AddReadOnlyField(root, "TLS SHA-256 fingerprint", _server.CertFingerprint, mono: true);

        var shareClipboard = new CheckBox
        {
            Content = "Share the clipboard with those who control this PC",
            IsChecked = true,
            ToolTip = "What you copy on one PC can be pasted on the other: text and pictures.",
            Margin = new Thickness(0, 6, 0, 0),
        };
        AutomationProperties.SetName(shareClipboard, "Share the clipboard");
        LocalPerson.Only(shareClipboard);
        shareClipboard.Click += (_, _) => _server.SharesClipboard = shareClipboard.IsChecked == true;
        root.Children.Add(shareClipboard);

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
                        _webServer = new QuadrumWebViewerServer(IPAddress.Any, _preferredWebPort, _server.Certificate, _server.Access);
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

        root.Children.Add(CreateVisitorList());
        root.Children.Add(CreateTalkRow());
        ShowVoice();
        root.Children.Add(_statusText);

        var about = new Hyperlink(new Run("About Quadrum"));
        about.Click += (_, _) => new AboutWindow(this).ShowDialog();
        var aboutText = new TextBlock(about) { VerticalAlignment = VerticalAlignment.Center };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var stop = new Button
        {
            Content = "Stop sharing",
            MinWidth = 104,
        };
        AutomationProperties.SetName(stop, "Stop sharing");
        stop.Click += (_, _) => Close();

        buttons.Children.Add(stop);
        root.Children.Add(new DockPanel { Children = { aboutText, buttons } });
        Content = root;
        ShowVisitors();

        Closed += (_, _) =>
        {
            _pipe?.Dispose();
            _webServer?.Dispose();
            _clipboard.Dispose();
            _server.Dispose();
            _sign.EndSharing();
        };
    }

    private Task<VisitorAccess> AskFirst(VisitorRequest request, CancellationToken ct) =>
        LetInWindow.AskAsync(Dispatcher, request, ct);

    private StackPanel CreateVisitorList()
    {
        var heading = new TextBlock { Text = "Connected now", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) };
        AutomationProperties.SetName(_visitorRows, "Connected now");
        return new StackPanel { Children = { heading, _visitorRows } };
    }

    private void ShowVisitors()
    {
        var visitors = _server.Access.Visitors;
        _visitorRows.Children.Clear();
        foreach (var visitor in visitors) _visitorRows.Children.Add(CreateVisitorRow(visitor));
        if (visitors.Length == 0)
        {
            var nobody = new TextBlock { Text = "Nobody is connected", FontSize = 12 };
            nobody.SetResourceReference(TextBlock.ForegroundProperty, "QuadrumSubtext");
            _visitorRows.Children.Add(nobody);
        }
        _sign.ShowFor(visitors);
    }

    private DockPanel CreateVisitorRow(HostVisitor visitor)
    {
        var access = new Button
        {
            Content = visitor.CanControl ? "Control ▾" : "Look ▾",
            MinWidth = 88,
            Margin = new Thickness(8, 0, 8, 0),
        };
        AutomationProperties.SetName(access, $"{visitor.Name} can {(visitor.CanControl ? "control" : "look")}");
        LocalPerson.Only(access);
        access.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = access };
            LocalPerson.Only(menu);
            foreach (bool control in new[] { false, true })
            {
                var item = new MenuItem { Header = control ? "Control: see, and use the mouse and keyboard" : "Look: see only", IsChecked = visitor.CanControl == control };
                item.Click += (_, _) => _server.Access.SetControl(visitor, control);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };

        var disconnect = new Button { Content = "Disconnect", MinWidth = 92, ToolTip = "They cannot come back unless you let them in again. The others stay connected." };
        AutomationProperties.SetName(disconnect, $"Disconnect {visitor.Name}");
        disconnect.Click += (_, _) =>
        {
            _server.Access.Disconnect(visitor);
            _statusText.Text = $"{visitor.Name} is disconnected.";
        };

        var where = new Run($"  {visitor.Address}, since {visitor.Since:HH:mm}") { FontSize = 12 };
        where.SetResourceReference(TextElement.ForegroundProperty, "QuadrumSubtext");
        var who = new TextBlock(new Run(visitor.Name) { FontWeight = FontWeights.SemiBold })
        {
            Inlines = { where },
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { access, disconnect } };
        DockPanel.SetDock(buttons, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 2, 0, 4), Children = { buttons, who } };
    }

    private TalkButton CreateTalkButton()
    {
        var icon = new System.Windows.Shapes.Path
        {
            Margin = new Thickness(0, 0, 7, 0),
        };
        icon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "IconMicrophone");
        icon.SetResourceReference(StyleProperty, "BarIcon");
        var button = new TalkButton
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock() } },
            Height = 36,
            MinWidth = 184, // the same with either text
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
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 2),
        });
        var box = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = mono ? new FontFamily("Consolas, Courier New") : parent.GetValue(TextBlock.FontFamilyProperty) as FontFamily,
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
