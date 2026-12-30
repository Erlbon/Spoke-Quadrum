using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Media;

namespace Quadrum.Peer;

/// <summary>
/// Pure-C# TLS client for Quadrum LAN/Tailscale hosts (cards 2566A, 2912A, 2914A).
/// Verifies server certificate fingerprint via <see cref="TrustedHostStore"/>, authenticates via HMAC-SHA256 PIN proof,
/// feeds H.264/HEVC frames into <see cref="VideoDisplayRenderer"/>, plays AAC-LC audio via <see cref="AudioStreamPlayer"/>,
/// and supports switching between Full Desktop and Single-App Seamless Windows.
/// </summary>
public sealed class QuadrumPeerClient : IDisposable
{
    private static readonly TimeSpan StepTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LetInMargin = TimeSpan.FromSeconds(15); // on top of the time that the other PC gives its person

    private readonly TrustedHostStore _trustStore;
    private readonly VideoDisplayRenderer _renderer;
    private readonly AudioStreamPlayer _audio = new();
    private readonly AudioStreamPlayer _voicePlayer = new();
    private readonly Microphone _microphone = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly HashSet<ushort> _heldKeys = [];
    private readonly ClipboardLane _clipboard; // for all connections, so that connecting again does not send the same again

    private TcpClient? _tcp;
    private SslStream? _ssl;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private TaskCompletionSource<ControlMessage>? _pendingWindowList;
    private volatile bool _awaitsCtrlAltDel; // the host may only refuse what the user asked for
    private bool _disposed;

    public string RemoteHostName { get; private set; } = "";
    public uint ActiveWindowId { get; private set; }
    public bool IsAudioMuted => _audio.IsMuted;

    /// <summary>The other PC is shared from a window, by a Quadrum that knows voice.</summary>
    public bool CanTalk { get; private set; }
    public bool OtherTalks { get; private set; }
    public event Action? VoiceChanged;
    public event Action? MicrophoneFailed;

    /// <summary>The person at the other PC lets this viewer look, but not use the mouse and keyboard.</summary>
    public bool ViewOnly { get; private set; }
    public event Action? AccessChanged;

    /// <summary>This PC lets the session use its clipboard.</summary>
    public bool SharesClipboard { get; init; }

    /// <summary>Both PCs share it, and this viewer has control.</summary>
    public bool ClipboardOpen { get; private set; }
    public event Action? ClipboardOpened;
    public event Action<ClipboardContent>? ClipboardReceived;
    private bool _hostSharesClipboard;
    private int _activeScreen;

    /// <summary>The pointer at the other computer has a new shape, or somebody else moves it.</summary>
    public event Action<ControlMessage>? PointerChanged;

    /// <summary>The person at the other PC is asked now, for so many seconds. True: this viewer gets control when nobody answers.</summary>
    public event Action<int, bool>? WaitingToBeLetIn;

    /// <summary>
    /// Asks for a Windows user of the other PC. The argument tells whether a person there can be asked instead.
    /// Null: the user cancelled.
    /// </summary>
    public Func<bool, SignInChoice?> AskSignIn { get; set; } = _ => new SignInChoice(Account: null);

    public event Action<string>? Disconnected;

    /// <summary>The person at the other PC ended it, so trying again by itself is of no use. The text says so.</summary>
    public event Action<string>? EndedByHost;

    /// <summary>The host did not pass on a shortcut. The text says why.</summary>
    public event Action<string>? ShortcutRefused;

    public QuadrumPeerClient(TrustedHostStore trustStore, VideoDisplayRenderer renderer)
    {
        _trustStore = trustStore;
        _renderer = renderer;
        _clipboard = new ClipboardLane(piece => _ssl is { } ssl && _cts is { } cts
            ? QuadrumFraming.WriteFrameAsync(ssl, _writeLock, QuadrumFrameKind.Clipboard, piece, cts.Token)
            : Task.FromCanceled(new CancellationToken(canceled: true)));
        _microphone.OnVoice = SendVoice;
        _microphone.OnFailed = () =>
        {
            TellTalking(false);
            MicrophoneFailed?.Invoke();
        };
    }

    /// <summary>
    /// Connects over TLS, validates the server's certificate via <paramref name="approveCertificate"/> (card 2566A),
    /// and completes the HMAC-SHA256 PIN handshake. <c>CanRetry</c> is false when trying again by itself would only
    /// repeat a refusal, by the user or by the host.
    /// </summary>
    public async Task<(bool Ok, string? Error, bool CanRetry)> ConnectAsync(
        string host,
        int port,
        Func<CertTrustCheck, bool> approveCertificate,
        Func<string?> promptPin,
        CancellationToken ct = default)
    {
        CloseConnection();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        string hostKey = TrustedHostStore.MakeHostKey(host, port);
        string? presentedFp = null;
        string presentedSubject = "";
        string presentedIssuer = "";
        CertTrustCheck? trustCheck = null;

        // The host gets a limited time for each step, but the user is never timed while a dialog is open.
        using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var step = stepCts.Token;
        try
        {
            stepCts.CancelAfter(StepTime);
            _tcp = new TcpClient { NoDelay = true };
            await _tcp.ConnectAsync(host, port, step).ConfigureAwait(false);

            _ssl = new SslStream(_tcp.GetStream(), leaveInnerStreamOpen: false, (_, cert, _, _) =>
            {
                if (cert == null) return false;
                presentedFp = QuadrumTlsIdentity.Sha256Fingerprint(cert);
                presentedSubject = cert.Subject;
                presentedIssuer = cert.Issuer;
                trustCheck = _trustStore.Check(hostKey, presentedFp, presentedSubject, presentedIssuer);
                return true; // Evaluated immediately after AuthenticateAsClientAsync with user decision
            });

            await _ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, step).ConfigureAwait(false);
            stepCts.CancelAfter(Timeout.InfiniteTimeSpan);

            if (trustCheck == null || string.IsNullOrEmpty(presentedFp))
            {
                CloseConnection();
                return (false, "Server presented no TLS certificate.", true);
            }

            if (trustCheck.Status != CertTrustStatus.Trusted)
            {
                if (!approveCertificate(trustCheck))
                {
                    CloseConnection();
                    return (false, trustCheck.Status == CertTrustStatus.Changed
                        ? "Connection stopped because the computer's certificate changed."
                        : "Certificate was not trusted.", false);
                }
                _trustStore.Trust(hostKey, presentedFp, presentedSubject, presentedIssuer);
            }

            // Read challenge
            stepCts.CancelAfter(StepTime);
            var chFrame = await QuadrumFraming.ReadFrameAsync(_ssl, step).ConfigureAwait(false);
            if (chFrame == null || chFrame.Value.Kind != QuadrumFrameKind.Control)
            {
                CloseConnection();
                return (false, "Host closed before handshake.", true);
            }
            var challenge = QuadrumFraming.DecodeControl(chFrame.Value.Payload);
            if (challenge == null || challenge.Type != "challenge" || string.IsNullOrEmpty(challenge.Nonce))
            {
                CloseConnection();
                return (false, "Invalid handshake challenge from host.", true);
            }

            stepCts.CancelAfter(Timeout.InfiniteTimeSpan);
            string? proof = null;
            string? token = null;
            NegotiateAuthentication? account = null;
            if (challenge.SignIn)
            {
                if (AskSignIn(challenge.CanAsk) is not { } choice)
                {
                    CloseConnection();
                    return (false, "Signing in was cancelled.", false);
                }
                if (choice.Account != null)
                {
                    account = WindowsSignIn.Prove(_ssl, choice.Account);
                    token = account.GetOutgoingBlob((string?)null, out _);
                }
            }
            else // up to 0.1.9.2
            {
                string? pin = promptPin();
                if (string.IsNullOrEmpty(pin))
                {
                    CloseConnection();
                    return (false, "Access PIN cancelled.", false);
                }
                proof = QuadrumTlsIdentity.ComputePinProof(pin, challenge.Nonce, presentedFp);
            }

            using var signIn = account;
            stepCts.CancelAfter(StepTime);
            await QuadrumFraming.WriteControlAsync(_ssl, _writeLock, new ControlMessage
            {
                Type = "auth",
                PinProof = proof,
                Token = token,
                Voice = true,
                Clipboard = SharesClipboard,
                HostName = Environment.MachineName,
            }, step).ConfigureAwait(false);

            async Task<ControlMessage?> ReadAnswerAsync() =>
                await QuadrumFraming.ReadFrameAsync(_ssl, step).ConfigureAwait(false) is { Kind: QuadrumFrameKind.Control } frame
                    ? QuadrumFraming.DecodeControl(frame.Payload)
                    : null;
            var ack = await ReadAnswerAsync().ConfigureAwait(false);
            while (ack is { Type: "auth_token" } && signIn != null)
            {
                await QuadrumFraming.WriteControlAsync(_ssl, _writeLock, new ControlMessage
                {
                    Type = "auth_token",
                    Token = signIn.GetOutgoingBlob(ack.Token, out _),
                }, step).ConfigureAwait(false);
                ack = await ReadAnswerAsync().ConfigureAwait(false);
            }
            if (ack?.Type == "asking")
            {
                stepCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(ack.Seconds, 0, 60)) + LetInMargin);
                WaitingToBeLetIn?.Invoke(ack.Seconds, ack.GetsControl);
                ack = await ReadAnswerAsync().ConfigureAwait(false);
            }
            if (ack == null)
            {
                CloseConnection();
                return (false, "Host closed during authentication.", true);
            }
            if (ack.Type != "auth_ack" || !ack.Accepted)
            {
                CloseConnection();
                return (false, ack.Reason ?? "Authentication rejected.", false);
            }

            RemoteHostName = string.IsNullOrWhiteSpace(ack.HostName) ? host : ack.HostName;
            SetVoiceState(canTalk: ack.Voice, otherTalks: false);
            SetViewOnly(ack.ViewOnly);
            SetHostSharesClipboard(ack.Clipboard);
            _readTask = Task.Run(() => ReadLoopAsync(_ssl, _cts.Token), _cts.Token);
            return (true, null, true);
        }
        catch (OperationCanceledException) when (!_cts.IsCancellationRequested)
        {
            CloseConnection();
            throw new TimeoutException($"{host} did not answer in time.");
        }
    }

    /// <summary>The message has the windows, and the screens of a host that can show each of them.</summary>
    public async Task<ControlMessage> ListWindowsAsync(CancellationToken ct = default)
    {
        if (_ssl == null) return new ControlMessage();
        var tcs = new TaskCompletionSource<ControlMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingWindowList = tcs;
        await QuadrumFraming.WriteControlAsync(_ssl, _writeLock, new ControlMessage { Type = "list_windows" }, ct).ConfigureAwait(false);
        using (ct.Register(() => tcs.TrySetCanceled()))
        {
            var finished = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5), ct)).ConfigureAwait(false);
            return finished == tcs.Task ? await tcs.Task.ConfigureAwait(false) : new ControlMessage();
        }
    }

    /// <param name="screen">The number of the screen to show when it is not a window. 0: the main one.</param>
    public Task StartStreamAsync(uint windowId, int fps = 30, bool audioEnabled = true, CancellationToken ct = default, int screen = 0)
    {
        if (_ssl == null) return Task.CompletedTask;
        ActiveWindowId = windowId;
        _activeScreen = screen;
        return QuadrumFraming.WriteControlAsync(_ssl, _writeLock, new ControlMessage
        {
            Type = "start_stream",
            WindowId = windowId,
            Screen = screen,
            Fps = fps,
            PreferHevc = VideoDisplayRenderer.ProbeHevcDecoderSupported(),
            AudioEnabled = audioEnabled && !_audio.IsMuted,
            MuteHost = false,
        }, ct);
    }

    public void SetAudioMuted(bool muted)
    {
        _audio.SetMuted(muted);
        SendControlFireAndForget(new ControlMessage { Type = "audio_control", AudioEnabled = !muted, MuteHost = false });
    }

    /// <summary>Turns this PC's microphone on or off for the other person.</summary>
    public void SetTalking(bool talking)
    {
        _microphone.Set(talking);
        TellTalking(talking);
    }

    internal void TellTalking(bool talking) =>
        SendControlFireAndForget(new ControlMessage { Type = "talk", Talking = talking });

    internal void SendVoice(EncodedAudioPacket packet)
    {
        var ssl = _ssl;
        var cts = _cts;
        if (ssl == null || cts == null || cts.IsCancellationRequested) return;
        _ = QuadrumFraming.WriteAudioAsync(ssl, _writeLock, packet, cts.Token, QuadrumFrameKind.Voice).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private void SetVoiceState(bool canTalk, bool otherTalks)
    {
        if (CanTalk == canTalk && OtherTalks == otherTalks) return;
        CanTalk = canTalk;
        OtherTalks = otherTalks;
        VoiceChanged?.Invoke();
    }

    private void SetViewOnly(bool viewOnly)
    {
        if (ViewOnly == viewOnly) return;
        ViewOnly = viewOnly;
        AccessChanged?.Invoke();
        UpdateClipboard();
    }

    private void SetHostSharesClipboard(bool shares)
    {
        _hostSharesClipboard = shares;
        UpdateClipboard();
    }

    private void UpdateClipboard()
    {
        bool open = SharesClipboard && _hostSharesClipboard && !ViewOnly;
        if (ClipboardOpen == open) return;
        ClipboardOpen = open;
        if (open) ClipboardOpened?.Invoke();
    }

    public void SendClipboard(ClipboardContent content)
    {
        if (ClipboardOpen) _ = _clipboard.SendAsync(content);
    }

    /// <summary>Sends a mouse event at a pixel of the received picture, which can be smaller than the host's screen.</summary>
    public void SendMouse(string action, int x, int y, int pictureWidth, int pictureHeight, int button = 0, int wheelDelta = 0) =>
        SendInput(new ControlMessage
        {
            Type = "mouse",
            WindowId = ActiveWindowId,
            Screen = _activeScreen,
            MouseAction = action,
            X = x,
            Y = y,
            Width = pictureWidth,
            Height = pictureHeight,
            Button = button,
            WheelDelta = wheelDelta,
        });

    public void SendKey(ushort vk, bool isDown)
    {
        if (isDown) _heldKeys.Add(vk);
        else _heldKeys.Remove(vk);
        SendInput(new ControlMessage
        {
            Type = "key",
            WindowId = ActiveWindowId,
            VirtualKey = vk,
            IsDown = isDown,
        });
    }

    public void ReleaseKeys()
    {
        foreach (ushort vk in _heldKeys.ToList()) SendKey(vk, false);
    }

    public void SendText(string text) =>
        SendInput(new ControlMessage { Type = "text", WindowId = ActiveWindowId, Text = text });

    public void SendResize(int width, int height) =>
        SendInput(new ControlMessage { Type = "resize", WindowId = ActiveWindowId, Width = width, Height = height });

    public void SendShortcut(RemoteShortcut shortcut)
    {
        if (shortcut == RemoteShortcut.CtrlAltDel) _awaitsCtrlAltDel = true;
        SendInput(new ControlMessage { Type = "shortcut", WindowId = ActiveWindowId, Shortcut = shortcut.ToString() });
    }

    public void RequestKeyframe() =>
        SendControlFireAndForget(new ControlMessage { Type = "request_keyframe", WindowId = ActiveWindowId });

    private void SendInput(ControlMessage msg)
    {
        if (!ViewOnly) SendControlFireAndForget(msg);
    }

    private void SendControlFireAndForget(ControlMessage msg)
    {
        var ssl = _ssl;
        var cts = _cts;
        if (ssl == null || cts == null || cts.IsCancellationRequested) return;
        _ = QuadrumFraming.WriteControlAsync(ssl, _writeLock, msg, cts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task ReadLoopAsync(SslStream ssl, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await QuadrumFraming.ReadFrameAsync(ssl, ct).ConfigureAwait(false);
                if (frame == null) break;

                switch (frame.Value.Kind)
                {
                    case QuadrumFrameKind.Video:
                        _renderer.Enqueue(QuadrumFraming.DecodeVideo(frame.Value.Payload));
                        break;
                    case QuadrumFrameKind.Audio:
                        _audio.Submit(QuadrumFraming.DecodeAudio(frame.Value.Payload));
                        break;
                    case QuadrumFrameKind.Voice when OtherTalks:
                        _voicePlayer.Submit(QuadrumFraming.DecodeAudio(frame.Value.Payload));
                        break;
                    case QuadrumFrameKind.Clipboard when ClipboardOpen:
                        if (_clipboard.Receive(frame.Value.Payload) is { } copied) ClipboardReceived?.Invoke(copied);
                        break;
                    case QuadrumFrameKind.Control:
                        var msg = QuadrumFraming.DecodeControl(frame.Value.Payload);
                        if (msg?.Type == "window_list")
                            _pendingWindowList?.TrySetResult(msg);
                        else if (msg?.Type == "talk" && CanTalk)
                            SetVoiceState(canTalk: true, msg.Talking);
                        else if (msg?.Type == "access")
                            SetViewOnly(msg.ViewOnly);
                        else if (msg?.Type == "pointer")
                            PointerChanged?.Invoke(msg);
                        else if (msg?.Type == "clipboard")
                            SetHostSharesClipboard(msg.Clipboard);
                        else if (msg?.Type == "ended")
                        {
                            if (ReferenceEquals(_ssl, ssl)) ResetSessionState();
                            EndedByHost?.Invoke(msg.Reason ?? "The person at the other computer ended your connection.");
                            return;
                        }
                        else if (msg?.Type == "shortcut_refused" && _awaitsCtrlAltDel && !string.IsNullOrWhiteSpace(msg.Reason))
                        {
                            _awaitsCtrlAltDel = false;
                            ShortcutRefused?.Invoke(msg.Reason);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_ssl, ssl)) ResetSessionState();
            Disconnected?.Invoke(ex.Message);
            return;
        }

        if (ReferenceEquals(_ssl, ssl)) ResetSessionState();

        if (!ct.IsCancellationRequested)
            Disconnected?.Invoke("Connection closed by host.");
    }

    private void ResetSessionState()
    {
        _microphone.Set(false);
        SetVoiceState(canTalk: false, otherTalks: false);
        SetHostSharesClipboard(false);
        _clipboard.DropReads();
        PointerChanged?.Invoke(new ControlMessage { Type = "pointer", Shape = "" });
        SetViewOnly(false);
    }

    private void CloseConnection()
    {
        ResetSessionState();
        try { _cts?.Cancel(); } catch { }
        try { _ssl?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _ssl = null;
        _tcp = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseConnection();
        _audio.Dispose();
        _voicePlayer.Dispose();
        _microphone.Dispose();
        _writeLock.Dispose();
        _cts?.Dispose();
    }
}
