using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Media;
using Quadrum.Peer;
using Quadrum.UI;
using Xunit;

namespace Quadrum.Tests;

/// <summary>Who gets in, what they may do, and how it ends for one of them (cards 4446B, 4447A, 4448B).</summary>
public sealed class HostAccessTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("quadrum-test-access-");
    private readonly VideoDisplayRenderer _renderer = new(dispatcher: null);

    public void Dispose()
    {
        _renderer.Dispose();
        _dir.Delete(recursive: true);
    }

    private QuadrumHostServer StartHost(VisitorAccess answer, Action? onCtrlAltDel = null)
    {
        var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: _dir.FullName) { OnRequestSas = onCtrlAltDel };
        host.Access.Ask = (_, _) => Task.FromResult(answer);
        host.Start();
        return host;
    }

    private QuadrumPeerClient NewViewer() => new(new TrustedHostStore(Path.Combine(_dir.FullName, "viewer")), _renderer);

    private static async Task<(bool Ok, string? Error, bool CanRetry)> ConnectAsync(QuadrumPeerClient viewer, QuadrumHostServer host)
    {
        int before = host.Access.Visitors.Length;
        var result = await viewer.ConnectAsync("127.0.0.1", host.BoundPort, _ => true, () => throw new InvalidOperationException("asked for a PIN"));
        if (result.Ok) Assert.True(SpinWait.SpinUntil(() => host.Access.Visitors.Length > before, 5000)); // listed just after the answer
        return result;
    }

    [Fact]
    public async Task The_answer_decides_who_gets_in_and_whether_they_only_look()
    {
        foreach (var answer in new[] { VisitorAccess.Refused, VisitorAccess.Look, VisitorAccess.Control })
        {
            using var host = StartHost(answer);
            using var viewer = NewViewer();
            bool waited = false;
            viewer.WaitingToBeLetIn += (seconds, givesControl) => waited = seconds == 30 && !givesControl;

            var (ok, error, canRetry) = await ConnectAsync(viewer, host);

            Assert.True(waited);
            Assert.Equal(answer != VisitorAccess.Refused, ok);
            Assert.Equal(answer == VisitorAccess.Look, viewer.ViewOnly);
            if (ok) Assert.Equal(Environment.MachineName, Assert.Single(host.Access.Visitors).Name);
            else Assert.Equal((false, $"Nobody at {Environment.MachineName} let you in."), (canRetry, error));
        }
    }

    /// <summary>The Windows user who runs the tests signs in to this PC, so no password is needed here.</summary>
    [Fact]
    public async Task The_Windows_user_of_the_PC_gets_control_in_5_seconds_and_a_wrong_password_gets_nothing()
    {
        using var host = StartHost(VisitorAccess.Refused);
        VisitorRequest? asked = null;
        host.Access.Ask = (request, _) =>
        {
            asked = request;
            return Task.FromResult(VisitorAccess.Control);
        };
        using var viewer = NewViewer();
        var shown = (Seconds: 0, GivesControl: false);
        viewer.WaitingToBeLetIn += (seconds, givesControl) => shown = (seconds, givesControl);
        viewer.AskSignIn = _ => new SignInChoice(CredentialCache.DefaultNetworkCredentials);

        var (ok, error, _) = await ConnectAsync(viewer, host);
        Assert.True(ok, error);
        Assert.Equal((5, true), shown);
        Assert.Equal(Environment.UserName, asked!.User, ignoreCase: true);
        Assert.True(asked.GetsControl);

        asked = null;
        viewer.AskSignIn = _ => new SignInChoice(new NetworkCredential("quadrum-no-such-user", "made-up", Environment.MachineName));
        for (int i = 0; i < 5; i++) Assert.Contains("not right", (await ConnectAsync(viewer, host)).Error);
        Assert.Contains("Too many", (await ConnectAsync(viewer, host)).Error);
        Assert.Null(asked);
    }

    /// <summary>Who may only look gets nothing of the clipboard, and nobody gets back what they sent.</summary>
    [Fact]
    public async Task The_clipboard_goes_both_ways_between_those_who_control_and_stops_when_it_is_switched_off()
    {
        using var host = StartHost(VisitorAccess.Control);
        host.SharesClipboard = true;
        var atHost = new BlockingCollection<ClipboardContent>();
        host.OnClipboard = atHost.Add;
        var picture = new ClipboardContent(ClipboardContent.Picture, RandomNumberGenerator.GetBytes(300_000), Secret: true);
        var text = new ClipboardContent(ClipboardContent.Text, "blåbær"u8.ToArray(), Secret: false);

        var got = new[] { new BlockingCollection<ClipboardContent>(), new BlockingCollection<ClipboardContent>(), new BlockingCollection<ClipboardContent>() };
        var viewers = got.Select(list =>
        {
            var viewer = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(_dir.FullName, "viewer")), _renderer) { SharesClipboard = true };
            viewer.ClipboardReceived += list.Add;
            return viewer;
        }).ToArray();
        try
        {
            await ConnectAsync(viewers[0], host);
            await ConnectAsync(viewers[1], host);
            host.Access.Ask = (_, _) => Task.FromResult(VisitorAccess.Look);
            await ConnectAsync(viewers[2], host);
            Assert.Equal([true, true, false], viewers.Select(v => v.ClipboardOpen));

            viewers[0].SendClipboard(picture);
            foreach (var arrived in new[] { atHost, got[1] })
            {
                Assert.True(arrived.TryTake(out var content, 5000));
                Assert.Equal(picture.Data, content!.Data);
                Assert.True(content.Secret);
            }
            host.SendClipboard(text);
            foreach (var arrived in new[] { got[0], got[1] })
            {
                Assert.True(arrived.TryTake(out var content, 5000));
                Assert.Equal(text.Data, content!.Data); // for the first viewer: not its own picture
            }

            host.SharesClipboard = false;
            Assert.True(SpinWait.SpinUntil(() => !viewers[0].ClipboardOpen, 5000));
            Assert.False(host.SomeoneTakesClipboard);
            Assert.Empty(got[2]);
        }
        finally
        {
            foreach (var viewer in viewers) viewer.Dispose();
        }
    }

    /// <summary>Only the names go over at first. What the other computer says must not lead out of the folder the files are pasted in.</summary>
    [Fact]
    public async Task Copied_files_are_fetched_through_the_host_and_stay_in_their_folder()
    {
        byte[] large = RandomNumberGenerator.GetBytes(700_001);
        var folder = _dir.CreateSubdirectory("copied").CreateSubdirectory("inside");
        File.WriteAllBytes(Path.Combine(folder.FullName, "blåbær.bin"), large);

        using var host = StartHost(VisitorAccess.Control);
        host.SharesClipboard = true;
        var got = new BlockingCollection<ClipboardContent>();
        using var from = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(_dir.FullName, "viewer")), _renderer) { SharesClipboard = true };
        using var to = new QuadrumPeerClient(new TrustedHostStore(Path.Combine(_dir.FullName, "viewer")), _renderer) { SharesClipboard = true };
        to.ClipboardReceived += got.Add;
        await ConnectAsync(from, host);
        await ConnectAsync(to, host);

        from.SendClipboard(CopiedFiles.Offer([folder.Parent!.FullName], read => read()));
        Assert.True(got.TryTake(out var files, 5000));
        var list = await CopiedFiles.ListAsync(files!.ReadFile!);
        Assert.Equal([@"copied", @"copied\inside", @"copied\inside\blåbær.bin"], list.Select(f => f.Path));
        using var fetched = new MemoryStream();
        while (fetched.Length < list[2].Size) fetched.Write(await files.ReadFile!(2, fetched.Length, ClipboardLane.MaxReadBytes));
        Assert.Equal(large, fetched.ToArray());
        await Assert.ThrowsAsync<IOException>(() => files.ReadFile!(3, 0, 10));

        foreach (string path in new[] { @"..\up.txt", @"C:\Windows\x.txt", @"\\server\x.txt", @"a\..\..\x.txt", "a:stream" })
        {
            byte[] bad = JsonSerializer.SerializeToUtf8Bytes(new[] { new CopiedFile(path, false, 1, default) });
            await Assert.ThrowsAsync<InvalidDataException>(() => CopiedFiles.ListAsync((_, offset, _) => Task.FromResult(offset == 0 ? bad : [])));
        }
    }

    [Fact]
    public async Task The_service_asks_nobody_and_lets_in_only_who_signs_in()
    {
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, configDir: _dir.FullName);
        host.Start();
        using var viewer = NewViewer();
        bool? canAsk = null;
        viewer.AskSignIn = can =>
        {
            canAsk = can;
            return new SignInChoice(Account: null);
        };
        Assert.False((await ConnectAsync(viewer, host)).Ok);
        Assert.False(canAsk);

        viewer.AskSignIn = _ => new SignInChoice(CredentialCache.DefaultNetworkCredentials);
        var (ok, error, _) = await ConnectAsync(viewer, host);
        Assert.True(ok, error);
        Assert.False(viewer.ViewOnly);
    }

    [Fact]
    public async Task The_question_goes_away_when_the_other_side_leaves()
    {
        using var host = StartHost(VisitorAccess.Refused);
        var withdrawn = new TaskCompletionSource();
        host.Access.Ask = async (_, ct) =>
        {
            using var gone = ct.Register(withdrawn.SetResult);
            await withdrawn.Task;
            return VisitorAccess.Refused;
        };
        using var viewer = NewViewer();
        viewer.WaitingToBeLetIn += (_, _) => viewer.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(viewer, host));
        await withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>A viewer that ignores "view only" must not get further than one that follows it.</summary>
    [Fact]
    public async Task The_host_itself_drops_the_input_of_someone_who_may_only_look()
    {
        int arrived = 0;
        using var host = StartHost(VisitorAccess.Look, () => Interlocked.Increment(ref arrived));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.BoundPort, cts.Token);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) => QuadrumTlsIdentity.Sha256Fingerprint(cert!) == host.CertFingerprint);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, cts.Token);
        using var writeLock = new SemaphoreSlim(1, 1);
        async Task<ControlMessage> ReadAsync() => QuadrumFraming.DecodeControl((await QuadrumFraming.ReadFrameAsync(ssl, cts.Token))!.Value.Payload)!;
        Task SendAsync(ControlMessage message) => QuadrumFraming.WriteControlAsync(ssl, writeLock, message, cts.Token);
        async Task PressCtrlAltDelAsync()
        {
            await SendAsync(new ControlMessage { Type = "shortcut", Shortcut = "CtrlAltDel" });
            await SendAsync(new ControlMessage { Type = "ping" });
            Assert.Equal("pong", (await ReadAsync()).Type); // answered in order, so the host has handled the shortcut
        }

        Assert.NotNull((await ReadAsync()).Nonce); // Quadrum up to 0.1.9.2 needs it
        await SendAsync(new ControlMessage { Type = "auth", PinProof = "00" }); // and sends no name
        Assert.True((await ReadAsync()) is { Type: "auth_ack", Accepted: true, ViewOnly: true });
        await PressCtrlAltDelAsync();
        var visitor = Assert.Single(host.Access.Visitors);
        Assert.Equal("Someone", visitor.Name);

        host.Access.SetControl(visitor, true);
        Assert.True((await ReadAsync()) is { Type: "access", ViewOnly: false });
        await PressCtrlAltDelAsync();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref arrived) > 0, 5000));

        host.Access.SetControl(visitor, false);
        Assert.True((await ReadAsync()) is { Type: "access", ViewOnly: true });
        await PressCtrlAltDelAsync();
        await Task.Delay(200, cts.Token);
        Assert.Equal(1, arrived);
    }

    [Fact]
    public async Task Disconnect_ends_it_for_one_person_who_then_has_to_be_let_in_again()
    {
        using var host = StartHost(VisitorAccess.Control);
        using var first = NewViewer();
        using var second = NewViewer();
        var ended = new TaskCompletionSource<string>();
        first.EndedByHost += ended.SetResult;
        first.Disconnected += reason => ended.TrySetException(new Exception($"It would connect again by itself: {reason}"));
        Assert.True((await ConnectAsync(first, host)).Ok);
        var firstVisitor = Assert.Single(host.Access.Visitors);
        Assert.True((await ConnectAsync(second, host)).Ok);
        host.Access.SetControl(firstVisitor, false);
        Assert.True(SpinWait.SpinUntil(() => first.ViewOnly, 5000));

        host.Access.Disconnect(firstVisitor);

        Assert.Contains("let you in again", await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(first.ViewOnly); // the strip no longer says so
        Assert.DoesNotContain(firstVisitor, host.Access.Visitors);
        bool secondStillIn = false;
        second.AccessChanged += () => secondStillIn = true;
        host.Access.SetControl(Assert.Single(host.Access.Visitors), false);
        Assert.True(SpinWait.SpinUntil(() => secondStillIn, 5000));

        VisitorRequest? asked = null;
        host.Access.Ask = (request, _) =>
        {
            asked = request;
            return Task.FromResult(VisitorAccess.Refused);
        };
        first.AskSignIn = _ => new SignInChoice(CredentialCache.DefaultNetworkCredentials);
        Assert.False((await ConnectAsync(first, host)).Ok);
        Assert.True(asked is { User: not null, GetsControl: false }); // the right password alone is not enough now
    }

    [Fact]
    public async Task A_browser_is_asked_about_and_can_only_look_too()
    {
        using var certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir: null);
        var access = new HostAccess { Ask = (_, _) => Task.FromResult(VisitorAccess.Look) };
        using var server = new QuadrumWebViewerServer(IPAddress.Loopback, port: 0, certificate, access);
        server.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => cert!.GetCertHashString() == certificate.GetCertHashString();
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.BoundPort}/ws"), cts.Token);
        async Task<ControlMessage> ReadAsync()
        {
            byte[] buffer = new byte[16 * 1024];
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            return QuadrumFraming.DecodeControl(buffer[..result.Count])!;
        }
        Task SendAsync(object message) => ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, cts.Token);

        await ReadAsync();
        await SendAsync(new { type = "auth" });
        Assert.Equal("asking", (await ReadAsync()).Type);
        Assert.True((await ReadAsync()) is { Type: "auth_ack", Accepted: true, ViewOnly: true });
        await SendAsync(new { type = "shortcut", shortcut = "CtrlAltDel" }); // someone with control would get "shortcut_refused"
        await SendAsync(new { type = "list_windows" });
        Assert.Equal("window_list", (await ReadAsync()).Type);

        access.Disconnect(Assert.Single(access.Visitors));
        Assert.Equal("ended", (await ReadAsync()).Type);
    }

    /// <summary>Someone who controls the PC must not let others in, and closing the question lets nobody in.</summary>
    [Fact]
    public void Only_the_person_at_the_PC_can_answer() => FullScreenTopEdgeTests.OnWindowThread(() =>
    {
        bool Reaches(LetInWindow window, IntPtr mark)
        {
            SetMessageExtraInfo(mark);
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent };
            ((UIElement)window.Content).RaiseEvent(press);
            SetMessageExtraInfo(0);
            return !press.Handled;
        }

        var signedIn = new VisitorRequest("LAPTOP-7", "192.0.2.7", "someone", GetsControl: true);
        var closed = new LetInWindow(signedIn);
        Assert.False(Reaches(closed, HostInputInjector.RemoteInputMark));
        Assert.True(Reaches(closed, 0));
        closed.Close();
        Assert.Equal(VisitorAccess.Refused, closed.Answer.Result);

        var answered = new LetInWindow(signedIn);
        var buttons = ((StackPanel)answered.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>();
        buttons.Single(b => (string)b.Content == "Let them look").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal(VisitorAccess.Look, answered.Answer.Result);

        foreach (bool getsControl in new[] { true, false })
        {
            var request = signedIn with { GetsControl = getsControl };
            var unanswered = new LetInWindow(request);
            for (int i = 0; i < request.Seconds; i++) unanswered.OneSecondPassed();
            Assert.Equal(getsControl ? VisitorAccess.Control : VisitorAccess.Refused, unanswered.Answer.Result);
        }
    });

    [DllImport("user32.dll")]
    private static extern IntPtr SetMessageExtraInfo(IntPtr info);
}
