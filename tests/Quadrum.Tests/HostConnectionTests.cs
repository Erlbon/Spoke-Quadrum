using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Quadrum.Peer;
using Xunit;

namespace Quadrum.Tests;

/// <summary>What the host answers over the network, without a window and without a picture.</summary>
public sealed class HostConnectionTests
{
    [Fact]
    public async Task Host_RefusesAProofMadeForAnotherCertificate()
    {
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0);
        host.Start();
        using var interceptor = new QuadrumHostServer(IPAddress.Loopback, port: 0);
        interceptor.Start();

        // A computer in between passes on the proof of a client that saw the certificate of that computer
        Assert.False((await SignInAsync(host, seen: interceptor)).Accepted);
        Assert.True((await SignInAsync(host, seen: host)).Accepted);
    }

    [Fact]
    public async Task Host_AnswersCtrlAltDelWhenItCannotSendIt()
    {
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0);
        host.Start();
        var answer = await SignInAsync(host, seen: host, askForCtrlAltDel: true);
        Assert.Equal("shortcut_refused", answer.Type);
        Assert.Contains("Ctrl+Alt+Del", answer.Reason);
    }

    [Fact]
    public async Task ServiceHost_PassesCtrlAltDelOnWithoutARefusal()
    {
        using var asked = new ManualResetEventSlim();
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0) { OnRequestSas = asked.Set };
        host.Start();
        var answer = await SignInAsync(host, seen: host, askForCtrlAltDel: true);
        Assert.Equal("pong", answer.Type);
        Assert.True(asked.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task BrowserViewer_AnswersCtrlAltDel()
    {
        using var certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir: null);
        using var server = new QuadrumWebViewerServer(IPAddress.Loopback, port: 0, certificate, new HostAccess { Ask = (_, _) => Task.FromResult(VisitorAccess.Control) });
        server.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => cert!.GetCertHashString() == certificate.GetCertHashString();
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.BoundPort}/ws"), cts.Token);

        async Task<JsonElement> ReadAsync()
        {
            byte[] buffer = new byte[16 * 1024];
            var result = await ws.ReceiveAsync(buffer, cts.Token);
            return JsonDocument.Parse(buffer.AsMemory(0, result.Count)).RootElement;
        }
        Task SendAsync(object message) =>
            ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, cts.Token);

        await ReadAsync();
        await SendAsync(new { type = "auth" });
        Assert.Equal("asking", (await ReadAsync()).GetProperty("type").GetString());
        Assert.True((await ReadAsync()).GetProperty("accepted").GetBoolean());
        await SendAsync(new { type = "shortcut", shortcut = "CtrlAltDel" });
        Assert.Equal("shortcut_refused", (await ReadAsync()).GetProperty("type").GetString());
        Assert.Contains("shortcut_refused", QuadrumWebViewerPage.Html);
    }

    [Fact]
    public void PortInUse_GivesAMessageWithThePortAndAnotherOne()
    {
        var other = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            using var host = new QuadrumHostServer(IPAddress.Loopback, port);
            var error = Assert.Throws<SocketException>(host.Start);
            string text = QuadrumHostServer.PortErrorText(port, error);
            Assert.Contains($"port {port}", text);
            Assert.Contains("--host-mode --port ", text);
        }
        finally
        {
            other.Stop();
        }
        Assert.Contains("--port 65525", QuadrumHostServer.PortErrorText(65535, new SocketException((int)SocketError.AccessDenied)));
    }

    private static async Task<SslStream> ConnectAsync(QuadrumHostServer host, CancellationToken ct)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.BoundPort, ct);
        var ssl = new SslStream(tcp.GetStream(), false,
            (_, cert, _, _) => QuadrumTlsIdentity.Sha256Fingerprint(cert!) == host.CertFingerprint);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, ct);
        return ssl;
    }

    /// <summary>Signs in as the Windows user who runs the tests, with a proof for the certificate of <paramref name="seen"/>.</summary>
    private static async Task<ControlMessage> SignInAsync(QuadrumHostServer host, QuadrumHostServer seen, bool askForCtrlAltDel = false)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ssl = await ConnectAsync(host, cts.Token);
        using var seenSsl = await ConnectAsync(seen, cts.Token);
        using var writeLock = new SemaphoreSlim(1, 1);
        async Task<ControlMessage> ReadAsync() =>
            QuadrumFraming.DecodeControl((await QuadrumFraming.ReadFrameAsync(ssl, cts.Token))!.Value.Payload)!;
        Task SendAsync(ControlMessage message) => QuadrumFraming.WriteControlAsync(ssl, writeLock, message, cts.Token);

        await ReadAsync();
        using var proof = WindowsSignIn.Prove(seenSsl, CredentialCache.DefaultNetworkCredentials);
        await SendAsync(new ControlMessage { Type = "auth", Token = proof.GetOutgoingBlob((string?)null, out _) });
        var answer = await ReadAsync();
        while (answer.Type == "auth_token")
        {
            await SendAsync(new ControlMessage { Type = "auth_token", Token = proof.GetOutgoingBlob(answer.Token, out _) });
            answer = await ReadAsync();
        }
        if (!askForCtrlAltDel) return answer;

        await SendAsync(new ControlMessage { Type = "shortcut", Shortcut = "CtrlAltDel" });
        await SendAsync(new ControlMessage { Type = "ping" });
        return await ReadAsync();
    }
}
