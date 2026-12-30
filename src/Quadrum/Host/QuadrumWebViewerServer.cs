using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quadrum.Core;
using Quadrum.Core.Protocol;

namespace Quadrum.Host;

/// <summary>
/// Opt-in zero-install LAN/Tailscale HTTPS + WebSocket browser viewer server (cards 2578A, 2912A).
/// Uses raw <see cref="TcpListener"/> + RFC 6455 <see cref="WebSocket.CreateFromStream"/> so it needs zero
/// administrator privileges (no <c>netsh http add urlacl</c>) and zero external packages.
/// Streams H.264 Annex-B frames via <c>quadrum_media.dll</c> to the browser's WebCodecs <c>VideoDecoder</c>.
/// </summary>
public sealed class QuadrumWebViewerServer : IDisposable
{
    private const string VisitorName = "A browser"; // it has no name of its own
    private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly TimeSpan SignInTime = TimeSpan.FromSeconds(15); // the page answers the challenge by itself

    private readonly X509Certificate2 _certificate;
    private readonly HostAccess _access;
    private readonly string _hostName;
    private readonly TcpListener _listener;
    private readonly HostInputInjector _input = new();
    private readonly Func<int, int, int, byte[], bool>? _syntheticFrameGenerator;
    private readonly CancellationTokenSource _cts = new();

    private readonly PinAttemptLimiter _pinLimiter = new();
    private readonly SignInSlots _signInSlots = new();
    private Task? _acceptTask;
    private bool _disposed;

    public int BoundPort { get; private set; }
    public Action<string>? OnStatus { get; set; }

    public QuadrumWebViewerServer(
        IPAddress bindAddress,
        int port,
        X509Certificate2 certificate,
        HostAccess access,
        string? hostName = null,
        Func<int, int, int, byte[], bool>? syntheticFrameGenerator = null)
    {
        _certificate = certificate;
        _access = access;
        _hostName = string.IsNullOrWhiteSpace(hostName) ? Environment.MachineName : hostName.Trim();
        _syntheticFrameGenerator = syntheticFrameGenerator;
        _listener = new TcpListener(bindAddress, port);
    }

    public void Start()
    {
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        OnStatus?.Invoke("Browser viewer is on. The browser warns about the certificate: check that it shows the fingerprint above.");
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { continue; }

            client.NoDelay = true;
            _ = Task.Run(() => HandleHttpOrWsAsync(client, ct), ct);
        }
    }

    private async Task HandleHttpOrWsAsync(TcpClient tcp, CancellationToken ct)
    {
        using var tcpScope = tcp;

        try
        {
            IPAddress remoteAddress = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address;
            using var slot = _signInSlots.TryTake(remoteAddress);
            if (slot == null) return;
            using var signInCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            signInCts.CancelAfter(SignInTime);
            var signInCt = signInCts.Token;

            using var stream = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, signInCt).ConfigureAwait(false);

            string? requestHead = await ReadHttpHeadersAsync(stream, signInCt).ConfigureAwait(false);
            if (string.IsNullOrEmpty(requestHead)) return;

            string[] lines = requestHead.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return;
            string method = reqLine[0];
            string path = reqLine[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                    headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }

            if (path.StartsWith("/ws", StringComparison.OrdinalIgnoreCase)
                && headers.TryGetValue("Upgrade", out string? upg)
                && string.Equals(upg, "websocket", StringComparison.OrdinalIgnoreCase)
                && headers.TryGetValue("Sec-WebSocket-Key", out string? wsKey))
            {
                // Browsers let any website open a WebSocket here, but always say which site it was.
                if (headers.TryGetValue("Origin", out string? origin)
                    && !string.Equals(origin, $"https://{headers.GetValueOrDefault("Host")}", StringComparison.OrdinalIgnoreCase))
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), signInCt).ConfigureAwait(false);
                    return;
                }

                string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WsMagicGuid)));
                string handshake =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), signInCt).ConfigureAwait(false);

                using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(20));
                await HandleWebSocketSessionAsync(ws, remoteAddress, slot, signInCt, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) && (path == "/" || path.StartsWith("/?", StringComparison.Ordinal)))
            {
                byte[] body = Encoding.UTF8.GetBytes(QuadrumWebViewerPage.Html);
                string head =
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: text/html; charset=utf-8\r\n" +
                    "Cache-Control: no-store\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), signInCt).ConfigureAwait(false);
                await stream.WriteAsync(body, signInCt).ConfigureAwait(false);
                return;
            }

            byte[] notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(notFound, signInCt).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static async Task<string?> ReadHttpHeadersAsync(Stream stream, CancellationToken ct)
    {
        byte[] buf = new byte[8192];
        int total = 0;
        while (total < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct).ConfigureAwait(false);
            if (n <= 0) return null;
            total += n;
            string s = Encoding.ASCII.GetString(buf, 0, total);
            int idx = s.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (idx >= 0) return s[..idx];
        }
        return null;
    }

    private async Task HandleWebSocketSessionAsync(WebSocket ws, IPAddress remoteAddress, IDisposable signInSlot, CancellationToken signInCt, CancellationToken hostCt)
    {
        using var writeLock = new SemaphoreSlim(1, 1);
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(hostCt);
        var ct = sessionCts.Token;

        async Task SendJsonAsync(ControlMessage msg, CancellationToken sendCt)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(msg, JsonOpts);
            await writeLock.WaitAsync(sendCt).ConfigureAwait(false);
            try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, sendCt).ConfigureAwait(false); }
            finally { writeLock.Release(); }
        }

        string nonce = QuadrumTlsIdentity.GenerateNonceHex();
        await SendJsonAsync(new ControlMessage { Type = "challenge", HostName = _hostName, Nonce = nonce }, signInCt).ConfigureAwait(false);

        var authMsg = await ReadControlMessageAsync(ws, signInCt).ConfigureAwait(false);
        if (authMsg == null || authMsg.Type != "auth") return;

        bool? pinOk = _pinLimiter.Check(
            remoteAddress,
            DateTimeOffset.UtcNow,
            () => QuadrumTlsIdentity.VerifyPinProof(_access.Pin, nonce, "web", authMsg.PinProof ?? ""));
        if (pinOk == null)
        {
            await SendJsonAsync(new ControlMessage { Type = "auth_ack", Accepted = false, Reason = "Too many failed PIN attempts." }, signInCt).ConfigureAwait(false);
            return;
        }

        if (pinOk == false)
        {
            await SendJsonAsync(new ControlMessage { Type = "auth_ack", Accepted = false, Reason = "Incorrect access PIN." }, signInCt).ConfigureAwait(false);
            return;
        }

        var nextMessage = ReadControlMessageAsync(ws, ct);
        var access = await _access.AdmitAsync(
            VisitorName,
            remoteAddress.ToString(),
            tellToWait: () => SendJsonAsync(new ControlMessage { Type = "asking", HostName = _hostName }, ct),
            otherSideActs: nextMessage,
            ct).ConfigureAwait(false);
        await SendJsonAsync(new ControlMessage
        {
            Type = "auth_ack",
            Accepted = access != VisitorAccess.Refused,
            Reason = access == VisitorAccess.Refused ? $"Nobody at {_hostName} let you in." : null,
            HostName = _hostName,
            ViewOnly = access == VisitorAccess.Look,
        }, ct).ConfigureAwait(false);
        if (access == VisitorAccess.Refused) return;
        signInSlot.Dispose();

        CancellationTokenSource? streamCts = null;
        Task? streamTask = null;
        var forceKeyframe = new VolatileFlag();
        var visitor = new HostVisitor(
            VisitorName,
            remoteAddress.ToString(),
            canControl: access == VisitorAccess.Control,
            send: message => SendJsonAsync(message, ct),
            letGoOfInput: () => _input.EndSession(ws),
            end: ws.Abort);

        void StopStream()
        {
            if (streamCts == null) return;
            streamCts.Cancel();
            try { streamTask?.Wait(800); } catch { }
            streamCts.Dispose();
            streamCts = null;
            streamTask = null;
        }

        try
        {
            _access.Enter(visitor);
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msg = await nextMessage.ConfigureAwait(false);
                if (msg == null) break;
                nextMessage = ReadControlMessageAsync(ws, ct);

                switch (msg.Type)
                {
                    case "list_windows":
                        await SendJsonAsync(new ControlMessage
                        {
                            Type = "window_list",
                            Windows = HostWindowCatalog.ListShareableWindows(),
                        }, ct).ConfigureAwait(false);
                        break;

                    case "start_stream":
                        StopStream();
                        streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        var sct = streamCts.Token;
                        uint targetWin = msg.WindowId;
                        int fps = Math.Clamp(msg.Fps > 0 ? msg.Fps : 30, 10, 60);
                        forceKeyframe.Value = true;
                        streamTask = Task.Factory.StartNew(
                            () => RunWebVideoLoop(ws, writeLock, targetWin, fps, forceKeyframe, sct, ct),
                            sct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                        break;

                    case "request_keyframe":
                        forceKeyframe.Value = true;
                        break;

                    case "mouse":
                    case "key":
                    case "text":
                    case "resize":
                    case "shortcut":
                        if (visitor.CanControl && _input.RefusalFor(msg) is { } refusal)
                            await SendJsonAsync(refusal, ct).ConfigureAwait(false);
                        else
                            visitor.PassInput(() => _input.Enqueue(ws, msg));
                        break;
                }
            }
        }
        finally
        {
            _access.Leave(visitor);
            _input.EndSession(ws);
            StopStream();
        }
    }

    private static async Task<ControlMessage?> ReadControlMessageAsync(WebSocket ws, CancellationToken ct)
    {
        byte[] buf = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
            if (res.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage) break;
            if (ms.Length > 256 * 1024) return null;
        }
        if (ms.Length == 0) return null;
        return JsonSerializer.Deserialize<ControlMessage>(ms.ToArray(), JsonOpts);
    }

    private sealed class VolatileFlag { public volatile bool Value; }

    private unsafe void RunWebVideoLoop(
        WebSocket ws,
        SemaphoreSlim writeLock,
        uint windowId,
        int fps,
        VolatileFlag forceKeyframe,
        CancellationToken ct,
        CancellationToken sessionCt)
    {
        QuadrumMediaNative.openuu_media_startup();

        IntPtr hwnd = windowId != 0 ? new IntPtr(unchecked((int)windowId)) : IntPtr.Zero;
        IntPtr dxgi = IntPtr.Zero;
        int rawW = 1280, rawH = 720;

        if (_syntheticFrameGenerator != null)
        {
            rawW = 320; rawH = 240;
        }
        else if (hwnd != IntPtr.Zero && HostWindowCatalog.TryGetVisibleBounds(hwnd, out var wb))
        {
            rawW = wb.Width; rawH = wb.Height;
        }
        else
        {
            dxgi = QuadrumMediaNative.openuu_dxgi_capturer_create(out int sw, out int sh);
            if (sw > 0 && sh > 0) { rawW = sw; rawH = sh; }
        }

        var (encW, encH) = DisplayMath.AlignEvenVideoSize(rawW, rawH, maxLongEdge: 1920);
        // Browser WebCodecs baseline uses H.264 Annex-B for universal hardware support
        IntPtr encoder = QuadrumMediaNative.openuu_encoder_create(
            encW, encH, fps, 4_500_000, EncodedVideoPacket.CodecH264, out _, out _);
        if (encoder == IntPtr.Zero)
        {
            if (dxgi != IntPtr.Zero) QuadrumMediaNative.openuu_dxgi_capturer_destroy(dxgi);
            return;
        }

        byte[] bgra = new byte[encW * encH * 4];
        byte[] annexB = new byte[2 * 1024 * 1024];
        int stride = encW * 4;
        ulong lastHash = 0;
        int frameIdx = 0;
        var swClock = Stopwatch.StartNew();
        double intervalMs = 1000.0 / fps;

        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                long t0 = swClock.ElapsedMilliseconds;
                bool hasFrame = false;

                if (_syntheticFrameGenerator != null)
                {
                    hasFrame = _syntheticFrameGenerator(frameIdx++, encW, encH, bgra);
                }
                else
                {
                    int rc;
                    ulong hash = 0;
                    fixed (byte* pBgra = bgra)
                    {
                        if (hwnd != IntPtr.Zero)
                            rc = QuadrumMediaNative.openuu_capture_hwnd_bgra(hwnd, encW, encH, pBgra, stride, out hash);
                        else if (dxgi != IntPtr.Zero)
                            rc = QuadrumMediaNative.openuu_dxgi_capturer_grab_bgra(dxgi, encW, encH, pBgra, stride, out hash);
                        else
                            rc = -1;
                    }
                    if (rc == 1 && (hash != lastHash || forceKeyframe.Value || lastHash == 0))
                    {
                        lastHash = hash;
                        hasFrame = true;
                    }
                }

                if (hasFrame)
                {
                    if (forceKeyframe.Value)
                    {
                        forceKeyframe.Value = false;
                        QuadrumMediaNative.openuu_encoder_force_keyframe(encoder);
                    }

                    ulong ptsUs = (ulong)(swClock.ElapsedTicks * 1_000_000.0 / Stopwatch.Frequency);
                    int len;
                    byte isKey;
                    fixed (byte* pBgra = bgra)
                    fixed (byte* pOut = annexB)
                    {
                        len = QuadrumMediaNative.openuu_encoder_encode_bgra(encoder, pBgra, stride, ptsUs, pOut, annexB.Length, out isKey);
                    }

                    if (len > 0)
                    {
                        byte[] payload = new byte[QuadrumFraming.VideoHeaderBytes + len];
                        payload[0] = EncodedVideoPacket.CodecH264;
                        payload[1] = isKey != 0 ? EncodedVideoPacket.FlagKeyframe : (byte)0;
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(2, 4), windowId);
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(6, 8), ptsUs);
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(14, 2), (ushort)encW);
                        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(16, 2), (ushort)encH);
                        Buffer.BlockCopy(annexB, 0, payload, QuadrumFraming.VideoHeaderBytes, len);

                        try
                        {
                            writeLock.Wait(ct);
                            // Cancelling a send aborts the whole WebSocket, so only the end of the session may do that.
                            try { ws.SendAsync(payload, WebSocketMessageType.Binary, true, sessionCt).GetAwaiter().GetResult(); }
                            finally { writeLock.Release(); }
                        }
                        catch
                        {
                            break;
                        }
                    }
                }

                int sleepMs = (int)Math.Max(2, intervalMs - (swClock.ElapsedMilliseconds - t0));
                if (ct.WaitHandle.WaitOne(sleepMs)) break;
            }
        }
        finally
        {
            QuadrumMediaNative.openuu_encoder_destroy(encoder);
            if (dxgi != IntPtr.Zero) QuadrumMediaNative.openuu_dxgi_capturer_destroy(dxgi);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _acceptTask?.Wait(500); } catch { }
        _input.Dispose();
        _cts.Dispose();
    }
}
