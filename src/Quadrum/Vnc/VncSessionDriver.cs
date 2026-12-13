using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using MarcusW.VncClient;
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
    private readonly Func<string?> _promptPassword;
    private readonly ReconnectPolicy _reconnect = new();

    private readonly VncClient _client = new(NullLoggerFactory.Instance);
    private RfbConnection? _connection;
    private CancellationTokenSource? _cts;
    private bool _everConnected;
    private bool _userClosed;
    private bool _disposed;
    private string? _sessionPassword;

    public event Action<string>? Connected;
    public event Action<string, bool>? Reconnecting; // (bannerText, canStop)
    public event Action<string, int>? Ended;         // (message, exitCode)

    public VncSessionDriver(
        SessionLaunchOptions options,
        VncRenderTarget renderTarget,
        Dispatcher dispatcher,
        Func<string?> promptPassword)
    {
        _options = options;
        _renderTarget = renderTarget;
        _dispatcher = dispatcher;
        _promptPassword = promptPassword;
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
        CloseCurrentConnection();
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

    public void SendKey(KeySymbol sym, bool pressed)
    {
        var conn = _connection;
        if (conn == null || conn.ConnectionState != ConnectionState.Connected) return;
        try
        {
            conn.EnqueueMessage(new KeyEventMessage(pressed, sym));
        }
        catch
        {
        }
    }

    public void SendShortcut(RemoteShortcut shortcut)
    {
        var keys = VncKeyMapper.ShortcutChord(shortcut);
        if (keys.Length == 0) return;
        foreach (var k in keys) SendKey(k, true);
        for (int i = keys.Length - 1; i >= 0; i--) SendKey(keys[i], false);
    }

    private async Task RunConnectLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed && !_userClosed)
        {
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
                    AuthenticationHandler = new PromptAuthHandler(GetPassword),
                };

                var conn = await _client.ConnectAsync(parameters, ct).ConfigureAwait(false);
                _connection = conn;
                _everConnected = true;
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
                    catch (OperationCanceledException) { break; }
                }

                conn.PropertyChanged -= OnPropChanged;
                CloseCurrentConnection();

                if (_userClosed || ct.IsCancellationRequested) break;
            }
            catch (OperationCanceledException)
            {
                break;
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
        if (!string.IsNullOrEmpty(_sessionPassword))
            return _sessionPassword;

        string? entered = _dispatcher.Invoke(_promptPassword);
        if (!string.IsNullOrEmpty(entered))
            _sessionPassword = entered;
        return entered;
    }

    private void CloseCurrentConnection()
    {
        var conn = Interlocked.Exchange(ref _connection, null);
        if (conn == null) return;
        try { conn.CloseAsync().Wait(500); } catch { }
        try { conn.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _userClosed = true;
        _cts?.Cancel();
        CloseCurrentConnection();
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
