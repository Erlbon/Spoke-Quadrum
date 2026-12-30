using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using MarcusW.VncClient;
using MarcusW.VncClient.Protocol;
using MarcusW.VncClient.Protocol.Implementation;
using MarcusW.VncClient.Protocol.Implementation.MessageTypes.Outgoing;
using MarcusW.VncClient.Protocol.Implementation.Services.Transports;
using MarcusW.VncClient.Protocol.SecurityTypes;
using MarcusW.VncClient.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Quadrum.Core;

namespace Quadrum.Vnc;

/// <summary>
/// Live VNC session driver using <c>MarcusW.VncClient</c> (MIT) with Roda's 2-minute quiet reconnect
/// state machine (<see cref="ReconnectPolicy"/>, cards 2565A &amp; 2915A).
/// </summary>
public sealed class VncSessionDriver : IDisposable
{
    private readonly SessionLaunchOptions _options;
    private readonly VncRenderTarget _renderTarget;
    private readonly Dispatcher _dispatcher;
    private readonly Func<bool, string?> _promptPassword; // told whether the last password failed
    private readonly ReconnectPolicy _reconnect = new();

    private readonly VncClient _client;
    private volatile QemuKeyEventEncodingType? _qemuKeys;
    private RfbConnection? _connection;
    private CancellationTokenSource? _cts;
    private bool _everConnected;
    private bool _userClosed;
    private bool _disposed;
    private string? _sessionPassword;
    private bool _passwordUsed;
    private bool _passwordFailed;
    private bool _promptCancelled;
    private volatile string? _clipboard; // what both sides have

    public event Action<string>? Connected;
    public event Action<string, bool>? Reconnecting; // (bannerText, canStop)
    public event Action<string>? ClipboardReceived;
    public event Action<string, int>? Ended;         // (message, exitCode)

    public VncSessionDriver(
        SessionLaunchOptions options,
        VncRenderTarget renderTarget,
        Dispatcher dispatcher,
        Func<bool, string?> promptPassword)
    {
        _options = options;
        _renderTarget = renderTarget;
        _dispatcher = dispatcher;
        _promptPassword = promptPassword;
        _client = new VncClient(NullLoggerFactory.Instance, new VncImplementation(
            context => DefaultImplementation.GetDefaultMessageTypes(context).Append(new QemuKeyEventMessageType()).Append(new ClientCutTextMessageType()),
            context => DefaultImplementation.GetDefaultEncodingTypes(context).Append(_qemuKeys = new QemuKeyEventEncodingType())));
    }

    public int FrameWidth => _renderTarget.FrameWidth;
    public int FrameHeight => _renderTarget.FrameHeight;

    public void Start()
    {
        _userClosed = false;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => RunConnectLoopAsync(ct), ct);
    }

    public void StopReconnect()
    {
        _reconnect.StopByUser();
        _cts?.Cancel();
        Ended?.Invoke(_reconnect.BannerText(_options.DisplayTitle), QuadrumExitCodes.NormalClose);
    }

    public void ReconnectNow()
    {
        _reconnect.MarkConnected();
        Start();
    }

    public void DisconnectByUser()
    {
        _userClosed = true;
        _reconnect.StopByUser();
        _cts?.Cancel();
        CloseConnection(_connection);
    }

    public void SendPointer(int x, int y, MouseButtons buttons)
    {
        var conn = _connection;
        if (conn == null || conn.ConnectionState != ConnectionState.Connected) return;
        try
        {
            conn.EnqueueMessage(new PointerEventMessage(new MarcusW.VncClient.Position(x, y), buttons));
        }
        catch
        {
        }
    }

    /// <summary>True when the server takes key positions, so its own keyboard layout decides what they type.</summary>
    public bool SendsKeyPositions => _qemuKeys?.IsConfirmed == true;

    public void SendKey(KeySymbol sym, uint position, bool pressed)
    {
        var conn = _connection;
        if (conn == null || conn.ConnectionState != ConnectionState.Connected) return;
        try
        {
            if (position != 0 && SendsKeyPositions) conn.EnqueueMessage(new QemuKeyEventMessage(sym, position, pressed));
            else conn.EnqueueMessage(new KeyEventMessage(pressed, sym));
        }
        catch
        {
        }
    }

    public void SendShortcut(RemoteShortcut shortcut)
    {
        var keys = VncKeyMapper.ShortcutChord(shortcut);
        if (keys.Length == 0) return;
        foreach (var k in keys) SendKey(k, 0, true);
        for (int i = keys.Length - 1; i >= 0; i--) SendKey(keys[i], 0, false);
    }

    /// <summary>Only while the user shares the clipboard with this computer (card 4441B).</summary>
    public bool ClipboardOpen => _options.Devices.VncClipboard && _connection?.ConnectionState == ConnectionState.Connected;

    public void SendClipboard(string text)
    {
        var message = new ClientCutTextMessage(text);
        if (!ClipboardOpen || message.Text == _clipboard) return;
        _clipboard = message.Text;
        try { _connection?.EnqueueMessage(message); }
        catch { _clipboard = null; }
    }

    private void OnServerClipboard(string text)
    {
        string own = new ClientCutTextMessage(text).Text;
        if (own == _clipboard) return; // some servers send back what they got
        _clipboard = own;
        ClipboardReceived?.Invoke(own.ReplaceLineEndings());
    }

    private async Task RunConnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed && !_userClosed)
        {
            _passwordUsed = false;
            _promptCancelled = false;
            try
            {
                var parameters = new ConnectParameters
                {
                    TransportParameters = new TcpTransportParameters
                    {
                        Host = _options.Host,
                        Port = _options.Port,
                    },
                    ConnectTimeout = TimeSpan.FromSeconds(10),
                    MaxReconnectAttempts = 0,
                    AllowSharedConnection = true,
                    InitialRenderTarget = _renderTarget,
                    InitialOutputHandler = _options.Devices.VncClipboard ? new ServerOutput(OnServerClipboard) : null,
                    AuthenticationHandler = new PromptAuthHandler(GetPassword),
                };

                var conn = await _client.ConnectAsync(parameters, ct).ConfigureAwait(false);
                _connection = conn;
                _everConnected = true;
                _passwordFailed = false;
                _reconnect.MarkConnected();

                var dropTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnPropChanged(object? s, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(RfbConnection.ConnectionState) &&
                        conn.ConnectionState is ConnectionState.Interrupted or ConnectionState.ReconnectFailed or ConnectionState.Closed)
                    {
                        dropTcs.TrySetResult(true);
                    }
                }

                conn.PropertyChanged += OnPropChanged;
                Connected?.Invoke(string.IsNullOrWhiteSpace(conn.DesktopName) ? _options.DisplayTitle : conn.DesktopName);

                using (ct.Register(() => dropTcs.TrySetCanceled()))
                {
                    try { await dropTcs.Task.ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        CloseConnection(conn); // it may have come up just after the user closed the session
                        break;
                    }
                }

                conn.PropertyChanged -= OnPropChanged;
                CloseConnection(conn);

                if (_userClosed || ct.IsCancellationRequested) break;
            }
            catch (Exception) when (_promptCancelled)
            {
                Ended?.Invoke($"Signing in to {_options.DisplayTitle} was cancelled.", QuadrumExitCodes.ConnectFailed);
                return;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HandshakeFailedException) when (_passwordUsed)
            {
                _sessionPassword = null;
                _passwordFailed = true;
                continue; // asks again at once
            }
            catch (Exception ex)
            {
                if (!_everConnected)
                {
                    // Initial connect failure: allow retry inside 2-minute window if QEMU is still booting,
                    // otherwise report cleanly when timed out.
                    var initialDelay = _reconnect.NextDelay(DateTimeOffset.UtcNow);
                    if (initialDelay == null)
                    {
                        Ended?.Invoke($"Could not connect to {_options.DisplayTitle}: {ex.Message}", QuadrumExitCodes.ConnectFailed);
                        return;
                    }
                    Reconnecting?.Invoke(_reconnect.BannerText(_options.DisplayTitle), true);
                    try { await Task.Delay(initialDelay.Value, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    continue;
                }
            }

            // Dropped after being connected: 2-minute quiet retry window (2565A / 2915A)
            var delay = _reconnect.NextDelay(DateTimeOffset.UtcNow);
            if (delay == null)
            {
                int exitCode = _reconnect.Phase == ReconnectPhase.StoppedByUser
                    ? QuadrumExitCodes.NormalClose
                    : QuadrumExitCodes.ConnectionLost;
                Ended?.Invoke(_reconnect.BannerText(_options.DisplayTitle), exitCode);
                return;
            }

            Reconnecting?.Invoke(_reconnect.BannerText(_options.DisplayTitle), true);
            try { await Task.Delay(delay.Value, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private string? GetPassword()
    {
        _passwordUsed = true;
        if (!string.IsNullOrEmpty(_sessionPassword))
            return _sessionPassword;

        string? entered = _dispatcher.Invoke(() => _promptPassword(_passwordFailed));
        _promptCancelled = entered == null;
        if (!string.IsNullOrEmpty(entered))
            _sessionPassword = entered;
        return entered;
    }

    private void CloseConnection(RfbConnection? conn)
    {
        if (conn == null || Interlocked.CompareExchange(ref _connection, null, conn) != conn) return;
        // Not Dispose: when the server hangs up at the same moment, the library then ends the process.
        conn.CloseAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _userClosed = true;
        _cts?.Cancel();
        CloseConnection(_connection);
        _cts?.Dispose();
    }

    private sealed class PromptAuthHandler(Func<string?> askPassword) : IAuthenticationHandler
    {
        public Task<TInput> ProvideAuthenticationInputAsync<TInput>(
            RfbConnection connection,
            ISecurityType securityType,
            IAuthenticationInputRequest<TInput> request)
            where TInput : class, IAuthenticationInput
        {
            if (typeof(TInput) == typeof(PasswordAuthenticationInput))
            {
                string? pw = askPassword();
                if (pw == null)
                    throw new OperationCanceledException("Password entry cancelled.");
                return Task.FromResult((TInput)(object)new PasswordAuthenticationInput(pw));
            }
            throw new NotSupportedException($"Unsupported VNC authentication request: {typeof(TInput).Name}");
        }
    }
}
