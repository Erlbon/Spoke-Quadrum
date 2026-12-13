using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Quadrum.Core;
using Quadrum.Host;

namespace Quadrum.UI;

/// <summary>
/// Interactive LAN / Tailscale host window for <c>Quadrum.exe --host-mode</c> (cards 2911A, 2912A).
/// Displays the local IP addresses, TCP port, TLS SHA-256 fingerprint, and one-time/configured access PIN.
/// </summary>
public sealed class HostStatusWindow : Window
{
    private readonly QuadrumHostServer _server;
    private readonly TextBlock _statusText;

    public HostStatusWindow(SessionLaunchOptions options)
    {
        Title = "Spoke-Quadrum Host (LAN / Tailscale)";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "QuadrumSurface");
        SetResourceReference(ForegroundProperty, "QuadrumText");

        int port = options.Port is >= 1 and <= 65535
            ? options.Port
            : SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);

        _server = new QuadrumHostServer(IPAddress.Any, port, options.HostPin, options.ConfigDir);
        _statusText = new TextBlock { Text = "Starting host…", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };

        _server.OnStatus = msg => Dispatcher.BeginInvoke(() => _statusText.Text = msg);
        _server.Start();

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
            Text = "Direct connections only — no public relay or coordination server is contacted.",
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 12),
        });

        string addresses = string.Join(", ", GetLocalIpv4Addresses().Select(ip => $"{ip}:{_server.BoundPort}"));
        if (string.IsNullOrWhiteSpace(addresses))
            addresses = $"127.0.0.1:{_server.BoundPort}";

        AddReadOnlyField(root, "Address (LAN / Tailscale)", addresses, mono: true);
        AddReadOnlyField(root, "Access PIN", _server.Pin, mono: true);
        AddReadOnlyField(root, "TLS SHA-256 fingerprint", _server.CertFingerprint, mono: true);

        root.Children.Add(_statusText);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var copyPin = new Button
        {
            Content = "Copy PIN",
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
            MinWidth = 104,
            Padding = new Thickness(10, 5, 10, 5),
        };
        AutomationProperties.SetName(stop, "Stop sharing");
        stop.Click += (_, _) => Close();

        buttons.Children.Add(copyPin);
        buttons.Children.Add(stop);
        root.Children.Add(buttons);
        Content = root;

        Closed += (_, _) => _server.Dispose();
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
