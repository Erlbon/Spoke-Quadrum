// Licensed under the Apache License 2.0.
// UI-framework-agnostic stream transport for Roda.TerminalCore.

using System.Text;
using RoyalTerminal.Terminal;

namespace Roda.TerminalCore;

/// <summary>
/// Options for starting a <see cref="StreamTerminalTransport"/> over an existing
/// bidirectional <see cref="Stream"/> (or a read/write stream pair).
/// </summary>
public sealed class StreamTransportOptions : ITerminalTransportOptions
{
    public StreamTransportOptions(Stream readStream, Stream writeStream, bool leaveOpen = false)
    {
        ReadStream = readStream ?? throw new ArgumentNullException(nameof(readStream));
        WriteStream = writeStream ?? throw new ArgumentNullException(nameof(writeStream));
        LeaveOpen = leaveOpen;
    }

    public StreamTransportOptions(Stream duplexStream, bool leaveOpen = false)
        : this(duplexStream, duplexStream, leaveOpen)
    {
    }

    public Stream ReadStream { get; }
    public Stream WriteStream { get; }
    public bool LeaveOpen { get; }
    public string TransportId => "stream";
    public int Columns { get; init; } = 80;
    public int Rows { get; init; } = 24;
    public TerminalSessionDimensions Dimensions => new(Columns, Rows, 0, 0);
    public Action<int, int>? OnResize { get; init; }
}

/// <summary>
/// A lightweight <see cref="ITerminalTransport"/> backed by any <see cref="Stream"/> pair.
/// Useful for in-process pipelines, unit tests, pipes, and custom network streams.
/// </summary>
public sealed class StreamTerminalTransport : ITerminalTransport
{
    private readonly Lock _writeLock = new();
    private Stream? _readStream;
    private Stream? _writeStream;
    private bool _leaveOpen;
    private Action<int, int>? _onResize;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private bool _disposed;
    private volatile bool _isRunning;

    public event Action<byte[], int>? DataReceived;
    public event Action<int>? ProcessExited;

    public bool IsRunning => _isRunning;

    public ValueTask StartAsync(ITerminalTransportOptions options, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isRunning)
        {
            throw new InvalidOperationException("Stream transport is already running.");
        }

        if (options is not StreamTransportOptions streamOptions)
        {
            throw new ArgumentException("Expected StreamTransportOptions.", nameof(options));
        }

        _readStream = streamOptions.ReadStream;
        _writeStream = streamOptions.WriteStream;
        _leaveOpen = streamOptions.LeaveOpen;
        _onResize = streamOptions.OnResize;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _isRunning = true;
        _readTask = Task.Run(() => ReadLoopAsync(_readStream, _cts.Token), CancellationToken.None);
        return ValueTask.CompletedTask;
    }

    private async Task ReadLoopAsync(Stream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        int exitCode = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                DataReceived?.Invoke(buffer, read);
            }
        }
        catch (OperationCanceledException)
        {
            exitCode = 0;
        }
        catch (IOException)
        {
            exitCode = 1;
        }
        catch (ObjectDisposedException)
        {
            exitCode = 0;
        }
        finally
        {
            _isRunning = false;
            ProcessExited?.Invoke(exitCode);
        }
    }

    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Write(bytes, 0, bytes.Length);
    }

    public void Write(byte[] data, int offset, int count)
    {
        if (_disposed || !_isRunning || _writeStream is null || count <= 0) return;
        lock (_writeLock)
        {
            if (_disposed || !_isRunning || _writeStream is null) return;
            try
            {
                _writeStream.Write(data, offset, count);
                _writeStream.Flush();
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    public void SendInput(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        byte[] copy = data.ToArray();
        Write(copy, 0, copy.Length);
    }

    public void Resize(TerminalSessionDimensions dimensions)
    {
        _onResize?.Invoke(dimensions.Columns, dimensions.Rows);
    }

    public void Resize(int columns, int rows)
    {
        _onResize?.Invoke(columns, rows);
    }

    public ValueTask StopAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }

    public void Stop()
    {
        _isRunning = false;
        try { _cts?.Cancel(); } catch { }
        if (!_leaveOpen)
        {
            try { _readStream?.Dispose(); } catch { }
            if (!ReferenceEquals(_writeStream, _readStream))
            {
                try { _writeStream?.Dispose(); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _cts?.Dispose();
    }
}
