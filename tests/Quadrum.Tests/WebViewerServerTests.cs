using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Host;
using Xunit;

namespace Quadrum.Tests;

/// <summary>
/// Live HTTP + WebSocket integration test for the opt-in zero-install LAN browser viewer (cards 2578A, 2912A).
/// </summary>
public sealed class WebViewerServerTests
{
    private static bool PaintFrame(int frameIndex, int w, int h, byte[] bgra)
    {
        int stride = w * 4;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + x * 4;
                bgra[i + 0] = (byte)((x + frameIndex * 15) & 0xFF);
                bgra[i + 1] = (byte)((y + frameIndex * 7) & 0xFF);
                bgra[i + 2] = 120;
                bgra[i + 3] = 255;
            }
        }
        return true;
    }

    [Fact]
    public async Task WebViewerServer_ServesSelfContainedHtmlAndStreamsH264OverWebSocket()
    {
        using var certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir: null);
        var answer = VisitorAccess.Refused;
        var access = new HostAccess { Ask = (_, _) => Task.FromResult(answer) };
        using var server = new QuadrumWebViewerServer(
            IPAddress.Loopback,
            port: 0,
            certificate,
            access,
            hostName: "Web-Test",
            syntheticFrameGenerator: PaintFrame);
        server.Start();
        Assert.True(server.BoundPort > 0);

        // 1. GET / serves self-contained HTML with WebCodecs and zero external URLs
        using (var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert!.Thumbprint == certificate.Thumbprint }))
        {
            string html = await http.GetStringAsync($"https://127.0.0.1:{server.BoundPort}/");
            Assert.Contains("VideoDecoder", html);
            Assert.DoesNotContain("https://", html);
            Assert.DoesNotContain("http://", html);
        }

        // Another website open in the same browser cannot use the viewer
        using (var ws = NewWebSocket())
        {
            ws.Options.SetRequestHeader("Origin", "https://elsewhere.example");
            await Assert.ThrowsAsync<WebSocketException>(() =>
                ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.BoundPort}/ws"), CancellationToken.None));
        }

        // 2. Someone who is refused gets no picture
        using (var ws = NewWebSocket())
        {
            await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.BoundPort}/ws"), CancellationToken.None);
            string challengeJson = await ReadTextAsync(ws);
            using var chDoc = JsonDocument.Parse(challengeJson);
            Assert.Equal("challenge", chDoc.RootElement.GetProperty("type").GetString());

            await SendTextAsync(ws, """{"type":"auth"}""");
            Assert.Contains("asking", await ReadTextAsync(ws));
            string ackJson = await ReadTextAsync(ws);
            using var ackDoc = JsonDocument.Parse(ackJson);
            Assert.False(ackDoc.RootElement.GetProperty("accepted").GetBoolean());
        }

        // 3. Someone who is let in receives binary H.264 video packets
        answer = VisitorAccess.Control;
        using (var ws = NewWebSocket())
        {
            ws.Options.SetRequestHeader("Origin", $"https://127.0.0.1:{server.BoundPort}");
            await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{server.BoundPort}/ws"), CancellationToken.None);
            string challengeJson = await ReadTextAsync(ws);
            using var chDoc = JsonDocument.Parse(challengeJson);
            Assert.Equal("challenge", chDoc.RootElement.GetProperty("type").GetString());

            await SendTextAsync(ws, """{"type":"auth"}""");
            Assert.Contains("asking", await ReadTextAsync(ws));

            string ackJson = await ReadTextAsync(ws);
            using var ackDoc = JsonDocument.Parse(ackJson);
            Assert.True(ackDoc.RootElement.GetProperty("accepted").GetBoolean());

            await SendTextAsync(ws, """{"type":"start_stream","windowId":0,"fps":30,"preferHevc":false,"audioEnabled":false}""");

            byte[] bin = await ReadBinaryAsync(ws, TimeSpan.FromSeconds(5));
            Assert.True(bin.Length > QuadrumFraming.VideoHeaderBytes);
            var pkt = QuadrumFraming.DecodeVideo(bin);
            Assert.Equal(EncodedVideoPacket.CodecH264, pkt.Codec);
            Assert.Equal(320, pkt.Width);
            Assert.Equal(240, pkt.Height);
            Assert.True(pkt.Data.Length > 0);
        }
    }

    private static ClientWebSocket NewWebSocket()
    {
        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return ws;
    }

    private static Task SendTextAsync(ClientWebSocket ws, string text) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string> ReadTextAsync(ClientWebSocket ws)
    {
        byte[] buf = new byte[16 * 1024];
        var res = await ws.ReceiveAsync(buf, CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Text, res.MessageType);
        return Encoding.UTF8.GetString(buf, 0, res.Count);
    }

    private static async Task<byte[]> ReadBinaryAsync(ClientWebSocket ws, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        byte[] buf = new byte[512 * 1024];
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, cts.Token);
            if (res.MessageType == WebSocketMessageType.Binary)
            {
                byte[] copy = new byte[res.Count];
                Buffer.BlockCopy(buf, 0, copy, 0, res.Count);
                return copy;
            }
        }
    }
}
