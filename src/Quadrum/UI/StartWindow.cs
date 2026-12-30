using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Quadrum.Core;
using Quadrum.Win32;

namespace Quadrum.UI;

/// <summary>What opens when Quadrum starts without a command: connect, share this PC, and the computers used before (card 4449B).</summary>
public sealed class StartWindow : Window
{
    private static readonly (string Protocol, string Name)[] Kinds =
        [("rdp", "Remote Desktop"), ("quadrum", "Quadrum"), ("vnc", "VNC"), ("ssh", "Terminal (SSH)")];

    private readonly UsedComputers _used;
    private readonly Action<string[]> _start;
    private readonly TextBox _address = new();
    private readonly TextBox _user = new();
    private readonly Button _kind = new() { MinWidth = 140, Margin = new Thickness(8, 0, 8, 0) };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _usedRows = new();
    private readonly StackPanel _usedPart = new();
    private string _protocol = Kinds[0].Protocol;

    /// <param name="start">Starts Quadrum with a command. Each session and the sharing have a program of their own.</param>
    public StartWindow(UsedComputers used, Action<string[]>? start = null)
    {
        _used = used;
        _start = start ?? (command => Process.Start(Environment.ProcessPath!, command).Dispose());

        WindowIcon.Follow(this);
        Title = "Quadrum";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(StyleProperty, "RodaDialog");

        _problem.SetResourceReference(TextBlock.ForegroundProperty, "QuadrumDangerText");
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);

        var connect = new Button { Content = "Connect", IsDefault = true, IsEnabled = false, MinWidth = 86 };
        connect.Click += (_, _) => Connect();
        _address.TextChanged += (_, _) =>
        {
            connect.IsEnabled = _address.Text.Trim().Length > 0;
            _problem.Visibility = Visibility.Collapsed;
        };
        _kind.Click += (_, _) => KindMenu().IsOpen = true;
        ShowKind();

        AutomationProperties.SetName(_address, "Name or address");
        AutomationProperties.SetName(_user, "User name, if you know it");
        DockPanel.SetDock(connect, Dock.Right);
        DockPanel.SetDock(_kind, Dock.Right);
        _usedPart.Children.Add(Heading("Used before", top: 18));
        _usedPart.Children.Add(new ScrollViewer { Content = _usedRows, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var share = new Button { Content = "Share this PC", MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Left };
        share.Click += (_, _) => Start("--host-mode");
        var shareText = Quiet("Someone else can then see this PC and help you. You are told when they want in.");
        shareText.Margin = new Thickness(12, 0, 0, 0);

        var about = new Hyperlink(new Run("About Quadrum"));
        about.Click += (_, _) => new AboutWindow(this).ShowDialog();

        Content = new StackPanel
        {
            Margin = new Thickness(18, 10, 18, 16),
            Children =
            {
                Heading("Connect to: name or address", top: 0),
                new DockPanel { Children = { connect, _kind, _address } },
                Heading("User name, if you know it", top: 10),
                _user,
                _problem,
                _usedPart,
                Heading("Let someone in", top: 18),
                new DockPanel { Children = { share, shareText } },
                new TextBlock(about) { Margin = new Thickness(0, 18, 0, 0) },
            },
        };
        ShowUsed();
        Loaded += (_, _) => _address.Focus();
    }

    internal ContextMenu KindMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _kind };
        foreach (var (protocol, name) in Kinds)
        {
            var item = new MenuItem { Header = name, IsChecked = protocol == _protocol };
            item.Click += (_, _) =>
            {
                _protocol = protocol;
                ShowKind();
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void ShowKind()
    {
        _kind.Content = $"{NameOf(_protocol)} ▾";
        AutomationProperties.SetName(_kind, $"Kind of connection: {NameOf(_protocol)}");
    }

    private static string NameOf(string protocol) => Array.Find(Kinds, k => k.Protocol == protocol).Name ?? protocol;

    private void Connect()
    {
        if (ReadAddress(_address.Text) is not { } place)
        {
            _problem.Text = "Type a name or an address, such as Work-PC or 192.168.1.20. For another port, type it after a colon: Work-PC:3390.";
            _problem.Visibility = Visibility.Visible;
            return;
        }
        string user = _user.Text.Trim();
        int port = place.Port ?? SessionLaunchOptions.DefaultPortFor(new SessionLaunchOptions { Protocol = _protocol }.ParsedProtocol);
        Open(new UsedComputer(_protocol, place.Host, port, user.Length > 0 ? user : null));
    }

    private void Open(UsedComputer computer)
    {
        _used.Remember(computer);
        Start([
            "--protocol", computer.Protocol, "--host", computer.Host, "--port", $"{computer.Port}", "--title", computer.Host,
            .. computer.User != null ? new[] { "--user", computer.User } : []]);
    }

    private void Start(params string[] command)
    {
        _start(command);
        Close();
    }

    /// <summary>"name", "name:port", an IPv6 address, or one with a port as "[address]:port". Null when it is none of them.</summary>
    internal static (string Host, int? Port)? ReadAddress(string text)
    {
        string host = text.Trim();
        string? port = null;
        int colon = host.LastIndexOf(':');
        if (host.StartsWith('['))
        {
            int end = host.IndexOf(']');
            if (end < 0 || (end < host.Length - 1 && host[end + 1] != ':')) return null;
            if (end < host.Length - 1) port = host[(end + 2)..];
            host = host[1..end];
        }
        else if (colon >= 0 && colon == host.IndexOf(':'))
        {
            port = host[(colon + 1)..];
            host = host[..colon];
        }
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return null;
        if (port == null) return (host, null);
        return int.TryParse(port, out int number) && number is >= 1 and <= 65535 ? (host, number) : null;
    }

    private void ShowUsed()
    {
        var all = _used.Read();
        _usedRows.Children.Clear();
        foreach (var computer in all) _usedRows.Children.Add(CreateRow(computer));
        _usedPart.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private DockPanel CreateRow(UsedComputer computer)
    {
        int usual = SessionLaunchOptions.DefaultPortFor(new SessionLaunchOptions { Protocol = computer.Protocol }.ParsedProtocol);
        string name = computer.Port == usual ? computer.Host : $"{computer.Host}, port {computer.Port}";
        string details = NameOf(computer.Protocol) + (computer.User != null ? $", {computer.User}" : "");

        var text = new TextBlock
        {
            Inlines = { new Run(name) { FontWeight = FontWeights.SemiBold }, new Run($"   {details}") { FontSize = 12 } },
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var open = new Button { Content = text, ToolTip = $"Connect to {name}: {details}" };
        open.SizeChanged += (_, e) => text.Width = e.NewSize.Width - 26; // a button centres its words: as wide as itself, they start at the left
        AutomationProperties.SetName(open, $"Connect to {name}, {details}");
        open.Click += (_, _) => Open(computer);

        var remove = new Button { Content = "Remove", MinWidth = 74, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Takes it out of this list. Nothing happens on the other computer." };
        AutomationProperties.SetName(remove, $"Remove {name} from the list");
        remove.Click += (_, _) =>
        {
            _used.Remove(computer);
            ShowUsed();
            _address.Focus();
        };
        DockPanel.SetDock(remove, Dock.Right);
        return new DockPanel { Margin = new Thickness(0, 2, 2, 4), Children = { remove, open } };
    }

    private static TextBlock Heading(string text, double top) =>
        new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };

    private static TextBlock Quiet(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, "QuadrumSubtext");
        return block;
    }
}
