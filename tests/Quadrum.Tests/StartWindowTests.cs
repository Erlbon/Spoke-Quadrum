using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.UI;
using Xunit;

namespace Quadrum.Tests;

/// <summary>Starting Quadrum without a command, and who is connected for Roda (cards 4449B, 4450B). No window is shown.</summary>
public class StartWindowTests
{
    private static IEnumerable<T> All<T>(DependencyObject under) where T : DependencyObject =>
        LogicalTreeHelper.GetChildren(under).OfType<DependencyObject>().SelectMany(c => All<T>(c).Concat(c is T t ? [t] : []));

    private static T Named<T>(DependencyObject under, string name) where T : DependencyObject =>
        All<T>(under).Single(e => AutomationProperties.GetName(e) == name || (e as ContentControl)?.Content as string == name);

    private static void Press(DependencyObject under, string name) =>
        Named<Button>(under, name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    [Fact]
    public void Start_window_connects_and_remembers_the_computer_until_it_is_removed() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-start-");
        var used = new UsedComputers(dir.FullName);
        string[]? started = null;
        StartWindow Open() => new(used, command => started = command);

        var window = Open();
        Named<TextBox>(window, "Name or address").Text = "not an address";
        Press(window, "Connect");
        Assert.Null(started);

        Named<TextBox>(window, "Name or address").Text = " Server:2222 ";
        Named<TextBox>(window, "User name, if you know it").Text = "anna";
        window.KindMenu().Items.OfType<MenuItem>().Single(i => (string)i.Header == "Terminal (SSH)").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Press(window, "Connect");
        var (session, _) = SessionLaunchParser.Parse(started!);
        Assert.Equal((SessionProtocol.Ssh, "Server", 2222, "anna", "Server"), (session!.ParsedProtocol, session.Host, session.Port, session.Username, session.Title));

        started = null;
        window = Open();
        Press(window, "Connect to Server, port 2222, Terminal (SSH), anna");
        Assert.Equal("Server", SessionLaunchParser.Parse(started!).Options!.Host);

        window = Open();
        Press(window, "Remove Server, port 2222 from the list");
        Assert.Empty(used.Read());
        Press(window, "Share this PC");
        Assert.Equal(["--host-mode"], started!);
        dir.Delete(recursive: true);
    });

    [Fact]
    public void Remote_Desktop_computer_gets_what_is_ticked_and_keeps_it_for_the_next_time() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-share-");
        var used = new UsedComputers(dir.FullName);
        used.Remember(new("rdp", "from-before", 3389, User: null)); // saved by a version without the ticks
        string[]? started = null;
        StartWindow Open() => new(used, command => started = command);
        string Shared() => SessionLaunchParser.Parse(started!).Options!.Devices.ToSharedList();

        Press(Open(), "Connect to from-before, Remote Desktop");
        Assert.Equal("clipboard,sound", Shared());

        var window = Open();
        Named<TextBox>(window, "Name or address").Text = "Server";
        Named<CheckBox>(window, "Clipboard").IsChecked = false;
        Named<CheckBox>(window, "Microphone").IsChecked = true;
        Named<CheckBox>(window, "Drive C:").IsChecked = true;
        Press(window, "Connect");
        Assert.Equal("sound,microphone,C:", Shared());

        started = null;
        Press(Open(), "Connect to Server, Remote Desktop");
        Assert.Equal("sound,microphone,C:", Shared());

        window = Open();
        Press(window, "Change Server");
        Assert.True(Named<CheckBox>(window, "Drive C:").IsChecked);
        Named<TextBox>(window, "Name or address").Text = "Server2"; // another computer does not get the drive
        Assert.False(Named<CheckBox>(window, "Drive C:").IsChecked);
        Assert.False(Named<CheckBox>(window, "Microphone").IsChecked);

        Assert.Equal("none", SessionLaunchParser.Parse(["--protocol", "rdp", "--host", "a", "--share", "none"]).Options!.Devices.ToSharedList());
        Assert.NotNull(SessionLaunchParser.Parse(["--protocol", "rdp", "--host", "a", "--share", "sound,drives"]).Error);
        dir.Delete(recursive: true);
    });

    [Fact]
    public void Used_computers_keep_the_last_one_first_and_the_user_typed_in_the_session()
    {
        var dir = Directory.CreateTempSubdirectory("quadrum-test-used-");
        var used = new UsedComputers(dir.FullName);
        used.Remember(new("quadrum", "work-pc", 39481, User: null));
        used.Remember(new("rdp", "server", 3389, User: null));
        used.RememberUser("quadrum", "work-pc", 39481, "anna");
        used.RememberUser("quadrum", "from-roda", 39481, "anna"); // not opened from the start window
        used.Remember(new("quadrum", "Work-PC", 39481, User: null));
        Assert.Equal([new("quadrum", "Work-PC", 39481, "anna"), new("rdp", "server", 3389, null)], used.Read());
        dir.Delete(recursive: true);
    }

    [Theory]
    [InlineData("work-pc", "work-pc", null)]
    [InlineData("[fd7a::1]:3390", "fd7a::1", 3390)]
    [InlineData("fd7a::1", "fd7a::1", null)]
    [InlineData("work-pc:0", null, null)]
    [InlineData("--host", null, null)]
    public void Address_is_read_with_or_without_a_port(string text, string? host, int? port) =>
        Assert.Equal(host == null ? null : (host, port), StartWindow.ReadAddress(text));

    [Fact]
    public async Task Another_program_sees_who_is_connected_and_can_disconnect_one()
    {
        string name = $"quadrum-test-{Guid.NewGuid():N}";
        var access = new HostAccess();
        var ended = new TaskCompletionSource();
        HostVisitor Visitor(string who, Action end) => new(who, "192.168.1.7", canControl: true, send: _ => Task.CompletedTask, letGoOfInput: () => { }, end);
        var anna = Visitor("anna-pc", () => ended.SetResult());
        access.Enter(anna);
        access.Enter(Visitor("work-pc", () => Assert.Fail("only the other one was disconnected")));

        Assert.Null(SharingPipe.Ask(name, "list")); // nobody shares
        bool shown = false;
        using (SharingPipe.Open(name, access, show: () => shown = true))
        {
            Assert.Null(SharingPipe.Open(name, access, show: null));
            var state = SharingPipe.Ask(name, "list")!;
            Assert.True(state.HasWindow);
            Assert.Equal(["anna-pc", "work-pc"], state.Visitors.Select(v => v.Name));

            Assert.Equal(["work-pc"], SharingPipe.Ask(name, $"disconnect {anna.Id}")!.Visitors.Select(v => v.Name));
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(shown);
            Assert.NotNull(SharingPipe.Ask(name, "show"));
            Assert.True(shown);
        }
    }
}
