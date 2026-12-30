using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Media;
using Quadrum.Peer;
using Quadrum.Win32;

namespace Quadrum.Host;

/// <summary>
/// Pure-C# LAN / Tailscale TLS Quadrum host server (cards 2911A, 2912A, 2914A).
/// Zero public relays, zero coordination servers, zero external STUN.
/// Streams either Full Desktop (DXGI + GDI fallback) or a Single App Window (PrintWindow) encoded via
/// <c>quadrum_media.dll</c> (H.264/HEVC) plus 48 kHz WASAPI loopback AAC-LC audio.
/// </summary>
public sealed class QuadrumHostServer : IDisposable
{
    private static readonly TimeSpan TlsHandshakeTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SignInTime = TimeSpan.FromMinutes(5); // a person compares the fingerprint and types the password
    private const int MaxSignInFrameBytes = 64 * 1024; // a domain user can have a large ticket
    private const int VoiceTailMs = 500; // the player still has this much to play after the last packet

    private readonly X509Certificate2 _certificate;
    private readonly string _fingerprint;
    private readonly string _hostName;
    private readonly TcpListener _listener;
    private readonly HostInputInjector _input = new();
    private readonly Func<int, int, int, byte[], bool>? _syntheticFrameGenerator;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<object, VoiceSession> _voiceSessions = new();
    private readonly Microphone _microphone = new();
    private long _lastVoiceMs = -VoiceTailMs;

    private readonly SignInSlots _signInSlots = new();
    private Task? _acceptTask;
    private bool _disposed;

    public int BoundPort { get; private set; }
    internal X509Certificate2 Certificate => _certificate;
    public string CertFingerprint => _fingerprint;
    public HostAccess Access { get; } = new();
    public Action? OnRequestSas { get => _input.OnRequestSas; set => _input.OnRequestSas = value; }
    public Action<string>? OnStatus { get; set; }

    /// <summary>Off for the service: nobody at this PC would see that they are being talked to or heard.</summary>
    public bool OffersVoice { get; init; }

    public int Listeners => _voiceSessions.Count;
    public bool SomeoneTalks => _voiceSessions.Values.Any(s => s.Talks);
    public Action? OnVoiceChanged { get; set; }
    public Action? OnMicrophoneFailed { get; set; }

    /// <summary>What someone who controls this PC copied on theirs.</summary>
    public Action<ClipboardContent>? OnClipboard { get; set; }

    /// <summary>The clipboard of this PC and of those who control it are one (card 4440A).</summary>
    public bool SharesClipboard
    {
        get => _sharesClipboard;
        set
        {
            _sharesClipboard = value;
            foreach (var visitor in Access.Visitors) visitor.TellClipboard(value);
        }
    }

    private volatile bool _sharesClipboard;

    internal Func<PointerState?> ReadPointer { get; init; } = WindowsPointer.Read;
    internal Func<IReadOnlyList<MonitorRect>> ReadScreens { get; init; } = DisplayMonitors.EnumerateInRealPixels;

    public bool SomeoneTakesClipboard => ClipboardTakers().Any();

    public void SendClipboard(ClipboardContent content)
    {
        foreach (var visitor in ClipboardTakers()) _ = visitor.Clipboard!.SendAsync(content);
    }

    private IEnumerable<HostVisitor> ClipboardTakers() =>
        _sharesClipboard ? Access.Visitors.Where(v => v.CanControl && v.Clipboard != null) : [];

    private sealed class VoiceSession(Action<EncodedAudioPacket> send, Action<bool> tellTalking)
    {
        public volatile bool Talks;
        public Action<EncodedAudioPacket> Send => send;
        public Action<bool> TellTalking => tellTalking;
    }

    public QuadrumHostServer(
        IPAddress bindAddress,
        int port,
        string? configDir = null,
        string? hostName = null,
        Func<int, int, int, byte[], bool>? syntheticFrameGenerator = null)
    {
        _hostName = string.IsNullOrWhiteSpace(hostName) ? Environment.MachineName : hostName.Trim();
        _certificate = QuadrumTlsIdentity.LoadOrCreateHostCertificate(configDir, _hostName);
        _fingerprint = QuadrumTlsIdentity.Sha256Fingerprint(_certificate);
        _syntheticFrameGenerator = syntheticFrameGenerator;
        _listener = new TcpListener(bindAddress, port);
        _microphone.OnVoice = SendVoice;
        _microphone.OnFailed = () =>
        {
            TellTalking(false);
            OnMicrophoneFailed?.Invoke();
        };
    }

    /// <summary>Turns this PC's microphone on or off for everyone who is connected.</summary>
    public void SetTalking(bool talking)
    {
        _microphone.Set(talking);
        TellTalking(talking);
    }

    internal void TellTalking(bool talking)
    {
        foreach (var session in _voiceSessions.Values) session.TellTalking(talking);
    }

    internal void SendVoice(EncodedAudioPacket packet)
    {
        foreach (var session in _voiceSessions.Values) session.Send(packet);
    }

    public void Start()
    {
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        OnStatus?.Invoke($"Quadrum Host listening on port {BoundPort}");
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
    }

    /// <summary>What to tell the user when <see cref="Start"/> cannot open the port.</summary>
    internal static string PortErrorText(int port, SocketException error)
    {
        string cause = error.SocketErrorCode switch
        {
            SocketError.AddressAlreadyInUse =>
                $"another program already uses port {port}. It can be the Quadrum service, or another Quadrum window that shares this PC.",
            SocketError.AccessDenied =>
                $"Windows does not let it use port {port}. Another program can have the port, or Windows keeps it for itself.",
            _ => $"it cannot open port {port}: {error.Message}",
        };
        int otherPort = port <= 65000 ? port + 10 : port - 10; // the next port is for the browser viewer
        return $"Quadrum cannot share this PC, because {cause}\n\n"
            + "Close the other program and try again, or start Quadrum with another port. For example:\n"
            + $"Quadrum.exe --host-mode --port {otherPort}\n\n"
            + "The other person must then connect to the same port.";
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
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken hostCt)
    {
        using var tcpScope = tcp;
        using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        using var writeLock = new SemaphoreSlim(1, 1);
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(hostCt);
        var ct = sessionCts.Token;

        try
        {
            IPAddress remoteAddress = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address;
            using var slot = _signInSlots.TryTake(remoteAddress);
            if (slot == null) return;
            using var signInCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            signInCts.CancelAfter(TlsHandshakeTime);
            var signInCt = signInCts.Token;

            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = _certificate,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12, // Windows 10 has no TLS 1.3
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, signInCt).ConfigureAwait(false);

            signInCts.CancelAfter(SignInTime);
            await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage
            {
                Type = "challenge",
                HostName = _hostName,
                Nonce = QuadrumTlsIdentity.GenerateNonceHex(), // a viewer up to 0.1.9.2 asks for a PIN: any will do, a person is asked
                SignIn = true,
                CanAsk = Access.Ask != null,
            }, signInCt).ConfigureAwait(false);

            async Task<ControlMessage?> ReadSignInAsync() =>
                await QuadrumFraming.ReadFrameAsync(ssl, signInCt, MaxSignInFrameBytes).ConfigureAwait(false) is { Kind: QuadrumFrameKind.Control } frame
                    ? QuadrumFraming.DecodeControl(frame.Payload)
                    : null;
            Task SendSignInAsync(ControlMessage message) => QuadrumFraming.WriteControlAsync(ssl, writeLock, message, signInCt);

            if (await ReadSignInAsync().ConfigureAwait(false) is not { Type: "auth" } auth) return;

            string? user = null;
            string? error = Access.IsLockedOut(remoteAddress) ? "Too many failed attempts. Try again shortly." : null;
            if (error == null && auth.Token != null)
            {
                (user, error) = await WindowsSignIn.CheckAsync(ssl, auth.Token, _hostName, SendSignInAsync, ReadSignInAsync).ConfigureAwait(false);
                if (error != null) Access.CountWrongPassword(remoteAddress);
            }
            else if (error == null && Access.Ask == null)
            {
                error = $"Nobody is asked at {_hostName}. Sign in with a Windows user, with Quadrum 0.1.10 or later.";
            }
            if (error != null)
            {
                await SendSignInAsync(new ControlMessage { Type = "auth_ack", Accepted = false, Reason = error }).ConfigureAwait(false);
                return;
            }

            var nextFrame = QuadrumFraming.ReadFrameAsync(ssl, ct, MaxSignInFrameBytes);
            string visitorName = HostAccess.CleanName(auth.HostName);
            var access = await Access.AdmitAsync(
                visitorName,
                remoteAddress,
                user,
                tellToWait: request => auth.HostName == null
                    ? Task.CompletedTask // up to 0.1.9.2: it understands only an answer, and waits 10 seconds for it
                    : QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage { Type = "asking", Seconds = request.Seconds, GetsControl = request.GetsControl }, ct),
                otherSideActs: nextFrame,
                ct).ConfigureAwait(false);
            await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage
            {
                Type = "auth_ack",
                Accepted = access != VisitorAccess.Refused,
                Reason = access == VisitorAccess.Refused ? $"Nobody at {_hostName} let you in." : null,
                HostName = _hostName,
                Voice = OffersVoice,
                Clipboard = SharesClipboard,
                ViewOnly = access == VisitorAccess.Look,
            }, ct).ConfigureAwait(false);
            if (access == VisitorAccess.Refused) return;
            slot.Dispose();

            OnStatus?.Invoke($"Client connected from {tcp.Client.RemoteEndPoint}");

            CancellationTokenSource? streamCts = null;
            Task? streamTask = null;
            using var audio = new AudioStreamer(
                AudioSource.ComputerSound,
                ownVoicePlays: () => Environment.TickCount64 - Volatile.Read(ref _lastVoiceMs) < VoiceTailMs);
            using var voicePlayer = new AudioStreamPlayer();
            var voice = new VoiceSession(
                send: pkt => _ = QuadrumFraming.WriteAudioAsync(ssl, writeLock, pkt, ct, QuadrumFrameKind.Voice).ContinueWith(_ => { }, TaskScheduler.Default),
                tellTalking: talking => _ = QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage { Type = "talk", Talking = talking }, ct)
                    .ContinueWith(_ => { }, TaskScheduler.Default));
            audio.OnEncodedAudio = pkt =>
            {
                _ = QuadrumFraming.WriteAudioAsync(ssl, writeLock, pkt, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            };
            volatile_ref_bool forceKeyframe = new();
            void SendPointer(ControlMessage message) =>
                QuadrumFraming.WriteControlAsync(ssl, writeLock, message, ct).GetAwaiter().GetResult();
            var visitor = new HostVisitor(
                visitorName,
                remoteAddress.ToString(),
                canControl: access == VisitorAccess.Control,
                send: message => QuadrumFraming.WriteControlAsync(ssl, writeLock, message, ct),
                letGoOfInput: () => _input.EndSession(ssl),
                end: tcp.Dispose)
            {
                Clipboard = auth.Clipboard
                    ? new ClipboardLane(piece => QuadrumFraming.WriteFrameAsync(ssl, writeLock, QuadrumFrameKind.Clipboard, piece, ct))
                    : null,
            };

            void StopVideoStream()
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
                Access.Enter(visitor);
                if (OffersVoice && auth.Voice)
                {
                    _voiceSessions[ssl] = voice;
                    OnVoiceChanged?.Invoke();
                }

                while (!ct.IsCancellationRequested)
                {
                    var frame = await nextFrame.ConfigureAwait(false);
                    if (frame == null) break;
                    nextFrame = QuadrumFraming.ReadFrameAsync(ssl, ct);
                    if (frame.Value.Kind == QuadrumFrameKind.Voice && voice.Talks)
                    {
                        Volatile.Write(ref _lastVoiceMs, Environment.TickCount64);
                        voicePlayer.Submit(QuadrumFraming.DecodeAudio(frame.Value.Payload));
                    }
                    if (frame.Value.Kind == QuadrumFrameKind.Clipboard && SharesClipboard && visitor.CanControl
                        && visitor.Clipboard?.Receive(frame.Value.Payload) is { } copied)
                    {
                        OnClipboard?.Invoke(copied);
                        foreach (var other in ClipboardTakers().Where(v => v != visitor)) _ = other.Clipboard!.SendAsync(copied);
                    }
                    if (frame.Value.Kind != QuadrumFrameKind.Control) continue;
                    var msg = QuadrumFraming.DecodeControl(frame.Value.Payload);
                    if (msg == null) continue;

                    switch (msg.Type)
                    {
                        case "list_windows":
                            await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage
                            {
                                Type = "window_list",
                                Windows = HostWindowCatalog.ListShareableWindows(),
                                Screens = [.. ReadScreens().OrderBy(s => s.Left).ThenBy(s => s.Top)
                                    .Select(s => new RemoteScreenSummary(s.Number, s.Width, s.Height, s.IsPrimary))],
                            }, ct).ConfigureAwait(false);
                            break;

                        case "start_stream":
                            StopVideoStream();
                            streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            var sct = streamCts.Token;
                            uint targetWin = msg.WindowId;
                            int screen = msg.Screen;
                            int fps = Math.Clamp(msg.Fps > 0 ? msg.Fps : 30, 10, 60);
                            bool preferHevc = msg.PreferHevc;
                            forceKeyframe.Value = true;
                            streamTask = Task.Factory.StartNew(
                                () => RunVideoStreamLoop(ssl, writeLock, targetWin, screen, fps, preferHevc, forceKeyframe,
                                    new PointerReporter((x, y) => _input.PutPointerAt(ssl, x, y), WindowsPointer.Picture), SendPointer, sct, ct),
                                sct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                            if (msg.AudioEnabled) audio.Start(msg.MuteHost);
                            break;

                        case "stop_stream":
                            StopVideoStream();
                            audio.Stop();
                            break;

                        case "audio_control":
                            if (msg.AudioEnabled) audio.Start(msg.MuteHost);
                            else audio.Stop();
                            break;

                        case "talk" when _voiceSessions.ContainsKey(ssl):
                            voice.Talks = msg.Talking;
                            OnVoiceChanged?.Invoke();
                            break;

                        case "request_keyframe":
                            forceKeyframe.Value = true;
                            break;

                        case "ping":
                            await QuadrumFraming.WriteControlAsync(ssl, writeLock, new ControlMessage { Type = "pong" }, ct).ConfigureAwait(false);
                            break;

                        case "mouse":
                        case "key":
                        case "text":
                        case "resize":
                        case "shortcut":
                            if (visitor.CanControl && _input.RefusalFor(msg) is { } refusal)
                                await QuadrumFraming.WriteControlAsync(ssl, writeLock, refusal, ct).ConfigureAwait(false);
                            else
                                visitor.PassInput(() => _input.Enqueue(ssl, msg));
                            break;
                    }
                }
            }
            finally
            {
                Access.Leave(visitor);
                visitor.Clipboard?.DropReads();
                _input.EndSession(ssl);
                if (_voiceSessions.TryRemove(ssl, out _)) OnVoiceChanged?.Invoke();
                StopVideoStream();
                audio.Stop();
            }
        }
        catch
        {
        }
    }

    private sealed class volatile_ref_bool { public volatile bool Value; }

    private unsafe void RunVideoStreamLoop(
        Stream stream,
        SemaphoreSlim writeLock,
        uint windowId,
        int screen,
        int fps,
        bool preferHevc,
        volatile_ref_bool forceKeyframe,
        PointerReporter pointer,
        Action<ControlMessage> sendPointer,
        CancellationToken ct,
        CancellationToken sessionCt)
    {
        DisplayMonitors.UseRealPixels();
        QuadrumMediaNative.openuu_media_startup();

        IntPtr hwnd = windowId != 0 ? new IntPtr(unchecked((int)windowId)) : IntPtr.Zero;
        IntPtr dxgi = IntPtr.Zero;
        int rawW = 1280;
        int rawH = 720;

        if (_syntheticFrameGenerator != null)
        {
            rawW = 320;
            rawH = 240;
        }
        else if (hwnd != IntPtr.Zero && HostWindowCatalog.TryGetVisibleBounds(hwnd, out var wb))
        {
            rawW = wb.Width;
            rawH = wb.Height;
        }
        else
        {
            dxgi = QuadrumMediaNative.openuu_dxgi_capturer_create(screen, out int sw, out int sh);
            if (sw > 0 && sh > 0) { rawW = sw; rawH = sh; }
        }

        var (encW, encH) = DisplayMath.AlignEvenVideoSize(rawW, rawH, maxLongEdge: 1920);
        byte pref = preferHevc ? EncodedVideoPacket.CodecHevc : EncodedVideoPacket.CodecH264;
        IntPtr encoder = QuadrumMediaNative.openuu_encoder_create(
            encW, encH, fps, 6_000_000, pref, out byte actualCodec, out _);

        if (encoder == IntPtr.Zero)
        {
            if (dxgi != IntPtr.Zero) QuadrumMediaNative.openuu_dxgi_capturer_destroy(dxgi);
            return;
        }

        byte[] bgra = new byte[encW * encH * 4];
        byte[] annexB = new byte[2 * 1024 * 1024];
        int stride = encW * 4;
        ulong lastHash = 0;
        int frameIndex = 0;
        var swClock = Stopwatch.StartNew();
        double frameIntervalMs = 1000.0 / fps;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long t0 = swClock.ElapsedMilliseconds;
                bool hasFrame = false;

                if (_syntheticFrameGenerator != null)
                {
                    hasFrame = _syntheticFrameGenerator(frameIndex++, encW, encH, bgra);
                }
                else
                {
                    int capRc;
                    ulong hash = 0;
                    fixed (byte* pBgra = bgra)
                    {
                        if (hwnd != IntPtr.Zero)
                            capRc = QuadrumMediaNative.openuu_capture_hwnd_bgra(hwnd, encW, encH, pBgra, stride, out hash);
                        else if (dxgi != IntPtr.Zero)
                            capRc = QuadrumMediaNative.openuu_dxgi_capturer_grab_bgra(dxgi, encW, encH, pBgra, stride, out hash);
                        else
                            capRc = -1;
                    }
                    if (capRc == 1 && (hash != lastHash || forceKeyframe.Value || lastHash == 0))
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
                    int encodedLen;
                    byte isKey;
                    fixed (byte* pBgra = bgra)
                    fixed (byte* pOut = annexB)
                    {
                        encodedLen = QuadrumMediaNative.openuu_encoder_encode_bgra(
                            encoder, pBgra, stride, ptsUs, pOut, annexB.Length, out isKey);
                    }

                    if (encodedLen > 0)
                    {
                        byte[] payload = new byte[encodedLen];
                        Buffer.BlockCopy(annexB, 0, payload, 0, encodedLen);
                        try
                        {
                            QuadrumFraming.WriteVideoAsync(stream, writeLock, new EncodedVideoPacket
                            {
                                Codec = actualCodec == 0 ? EncodedVideoPacket.CodecH264 : actualCodec,
                                Flags = isKey != 0 ? EncodedVideoPacket.FlagKeyframe : (byte)0,
                                WindowId = windowId,
                                TimestampUs = ptsUs,
                                Width = (ushort)encW,
                                Height = (ushort)encH,
                                Data = payload,
                            }, sessionCt).GetAwaiter().GetResult(); // stopping the stream must not cut a frame in half
                        }
                        catch
                        {
                            break;
                        }
                    }
                }

                if (ReadPointer() is { } state && pointer.Next(state, HostWindowCatalog.PictureArea(hwnd, screen, ReadScreens())) is { } news)
                {
                    try { sendPointer(news); }
                    catch { break; }
                }

                int sleepMs = (int)Math.Max(2, frameIntervalMs - (swClock.ElapsedMilliseconds - t0));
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
        _microphone.Dispose();
        _input.Dispose();
        _certificate.Dispose();
        _cts.Dispose();
    }
}
