using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Xunit;

namespace Quadrum.Tests;

/// <summary>What the host answers over the network, without a window and without a picture.</summary>
public sealed class HostConnectionTests
{
    private const string Pin = "made-up-pin";

    [Fact]
    public async Task Host_RefusesAProofMadeForAnotherCertificate()
    {
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, pin: Pin);
        host.Start();
        using var interceptor = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir: null);

        // A computer in between passes on the proof of a client that saw the certificate of that computer
        Assert.False((await SignInAsync(host, QuadrumTlsIdentity.Sha256Fingerprint(interceptor))).Accepted);
        Assert.True((await SignInAsync(host, host.CertFingerprint)).Accepted);
    }

    [Fact]
    public async Task Host_AnswersCtrlAltDelWhenItCannotSendIt()
    {
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, pin: Pin);
        host.Start();
        var answer = await SignInAsync(host, host.CertFingerprint, askForCtrlAltDel: true);
        Assert.Equal("shortcut_refused", answer.Type);
        Assert.Contains("Ctrl+Alt+Del", answer.Reason);
    }

    [Fact]
    public async Task ServiceHost_PassesCtrlAltDelOnWithoutARefusal()
    {
        using var asked = new ManualResetEventSlim();
        using var host = new QuadrumHostServer(IPAddress.Loopback, port: 0, pin: Pin) { OnRequestSas = asked.Set };
        host.Start();
        var answer = await SignInAsync(host, host.CertFingerprint, askForCtrlAltDel: true);
        Assert.Equal("pong", answer.Type);
        Assert.True(asked.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task BrowserViewer_AnswersCtrlAltDel()
    {
        using var certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir: null);
        using var server = new QuadrumWebViewerServer(IPAddress.Loopback, port: 0, certificate, new HostAccess(Pin));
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

        string nonce = (await ReadAsync()).GetProperty("nonce").GetString()!;
        await SendAsync(new { type = "auth", pinProof = QuadrumTlsIdentity.ComputePinProof(Pin, nonce, "web") });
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
            using var host = new QuadrumHostServer(IPAddress.Loopback, port, Pin);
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

    /// <summary>Signs in as a client that saw a certificate with this fingerprint. Returns the last answer of the host.</summary>
    private static async Task<ControlMessage> SignInAsync(QuadrumHostServer host, string seenFingerprint, bool askForCtrlAltDel = false)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.BoundPort, cts.Token);
        using var ssl = new SslStream(tcp.GetStream(), false,
            (_, cert, _, _) => QuadrumTlsIdentity.Sha256Fingerprint(cert!) == host.CertFingerprint);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "127.0.0.1" }, cts.Token);
        using var writeLock = new SemaphoreSlim(1, 1);
        async Task<ControlMessage> ReadAsync() =>
            QuadrumFraming.DecodeControl((await QuadrumFraming.ReadFrameAsync(ssl, cts.Token))!.Value.Payload)!;
        Task SendAsync(ControlMessage message) => QuadrumFraming.WriteControlAsync(ssl, writeLock, message, cts.Token);

        string proof = QuadrumTlsIdentity.ComputePinProof(Pin, (await ReadAsync()).Nonce!, seenFingerprint);
        await SendAsync(new ControlMessage { Type = "auth", PinProof = proof });
        var answer = await ReadAsync();
        if (!askForCtrlAltDel) return answer;

        await SendAsync(new ControlMessage { Type = "shortcut", Shortcut = "CtrlAltDel" });
        await SendAsync(new ControlMessage { Type = "ping" });
        return await ReadAsync();
    }
}
