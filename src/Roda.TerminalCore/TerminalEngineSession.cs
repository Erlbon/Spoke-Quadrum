// Licensed under the Apache License 2.0.
// Thread-safe, UI-framework-agnostic terminal engine session wrapping RoyalTerminal's
// managed VT processor (MIT) and ConPTY / POSIX PTY or Stream transport.

using System.Text;
using RoyalTerminal.Avalonia.Rendering;
using RoyalTerminal.Terminal;

namespace Roda.TerminalCore;

/// <summary>
/// Immutable cell snapshot copied off the VT lock for rendering in WPF, Avalonia, or tests.
/// </summary>
public readonly record struct TerminalSnapshotCell(
    int Codepoint,
    string? Grapheme,
    uint Foreground,
    uint Background,
    CellAttributes Attributes,
    bool HasBackground,
    bool IsWide,
    bool IsWideSpacerHead,
    bool IsWideContinuation,
    uint UnderlineColor,
    bool HasUnderlineColor,
    int HyperlinkId)
{
    public bool IsSpace => Codepoint is 0 or ' ' && string.IsNullOrEmpty(Grapheme);

    public string GetDisplayText()
    {
        if (!string.IsNullOrEmpty(Grapheme)) return Grapheme;
        if (Codepoint <= 0 || Codepoint == ' ') return " ";
        if (Rune.TryCreate(Codepoint, out Rune rune)) return rune.ToString();
        return " ";
    }
}

/// <summary>
/// Immutable viewport snapshot for tear-free rendering on any UI toolkit.
/// </summary>
public sealed class TerminalViewportSnapshot
{
    public required int Columns { get; init; }
    public required int Rows { get; init; }
    public required TerminalSnapshotCell[][] Cells { get; init; }
    public required int CursorCol { get; init; }
    public required int CursorRow { get; init; }
    public required bool CursorVisible { get; init; }
    public required int ScrollOffset { get; init; }
    public required int MaxScrollOffset { get; init; }
    public required bool AlternateScreen { get; init; }
    public required uint DefaultForeground { get; init; }
    public required uint DefaultBackground { get; init; }
    public required string Title { get; init; }
}

/// <summary>
/// Backend-neutral terminal session combining RoyalTerminal's pure-managed
/// <see cref="BasicVtProcessor"/> + <see cref="TerminalScreen"/> with either a local
/// ConPTY/POSIX PTY (<see cref="IPty"/>) or a <see cref="StreamTerminalTransport"/>.
/// </summary>
public sealed class TerminalEngineSession : IDisposable
{
    private readonly Lock _sync = new();
    private readonly TerminalScreen _screen;
    private readonly BasicVtProcessor _vt;
    private IPty? _pty;
    private ITerminalTransport? _transport;
    private string _title = string.Empty;
    private bool _disposed;
    private bool _hasExited;
    private int _exitCode;

    public TerminalEngineSession(
        int columns = 80,
        int rows = 24,
        int scrollbackLimit = 10_000,
        uint defaultForeground = 0xFFE6E6E6,
        uint defaultBackground = 0xFF1A1B1E)
    {
        columns = Math.Max(2, columns);
        rows = Math.Max(1, rows);

        _screen = new TerminalScreen(columns, rows, scrollbackLimit)
        {
            DefaultForeground = defaultForeground,
            DefaultBackground = defaultBackground,
        };

        // The control draws no pictures, so none are kept.
        _vt = new BasicVtProcessor(_screen, BasicVtProcessorOptions.Default with { KittyGraphicsStorageLimitBytes = 0 })
        {
            ResponseCallback = OnVtResponse,
            TitleCallback = OnTitleChanged,
            BellCallback = () => BellRang?.Invoke(),
        };
    }

    public event Action? ScreenChanged;
    public event Action<string>? TitleChanged;
    public event Action? BellRang;
    public event Action<int>? ProcessExited;

    public int Columns { get { lock (_sync) return _screen.Columns; } }
    public int Rows { get { lock (_sync) return _screen.ViewportRows; } }
    public string Title { get { lock (_sync) return _title; } }
    public bool IsRunning => (_pty?.IsRunning ?? false) || (_transport?.IsRunning ?? false);
    public bool HasExited => _hasExited;
    public int ExitCode => _exitCode;

    public bool BracketedPaste { get { lock (_sync) return _vt.BracketedPaste; } }
    public bool AlternateScreen { get { lock (_sync) return _vt.AlternateScreen; } }

    public void SetDefaultColors(uint foreground, uint background)
    {
        lock (_sync)
        {
            // Cells keep the colour they were written in; a new theme also recolours those in the default colours.
            _screen.ApplyTheme(_screen.Theme.WithDefaultForeground(foreground).WithDefaultBackground(background).WithCursorColor(foreground));
        }
        ScreenChanged?.Invoke();
    }

    /// <summary>
    /// Starts a local ConPTY (Windows) or POSIX PTY (Linux/macOS) process.
    /// </summary>
    public void StartPty(TerminalLaunchSpec spec, IPtyFactory? ptyFactory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            if (_pty is not null || _transport is not null)
            {
                throw new InvalidOperationException("Terminal session has already been started.");
            }

            _title = spec.DisplayName;
            IPty pty = (ptyFactory ?? new DefaultPtyFactory()).Create();
            pty.DataReceived += OnTransportDataReceived;
            pty.ProcessExited += OnTransportExited;

            Dictionary<string, string>? env = spec.Environment is null
                ? null
                : new Dictionary<string, string>(spec.Environment, StringComparer.OrdinalIgnoreCase);

            _pty = pty;
            try
            {
                pty.Start(
                    shell: spec.Executable,
                    columns: _screen.Columns,
                    rows: _screen.ViewportRows,
                    workingDirectory: spec.WorkingDirectory,
                    environment: env,
                    arguments: spec.Arguments);
            }
            catch
            {
                _pty = null;
                pty.Dispose();
                throw;
            }
        }

        TitleChanged?.Invoke(spec.DisplayName);
        ScreenChanged?.Invoke();
    }

    /// <summary>
    /// Starts the session over an arbitrary <see cref="Stream"/> pair via <see cref="StreamTerminalTransport"/>.
    /// </summary>
    public async ValueTask StartStreamAsync(
        Stream readStream,
        Stream writeStream,
        string displayName = "Stream",
        bool leaveOpen = false,
        Action<int, int>? onResize = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        StreamTerminalTransport transport;
        StreamTransportOptions opts;
        lock (_sync)
        {
            if (_pty is not null || _transport is not null)
            {
                throw new InvalidOperationException("Terminal session has already been started.");
            }

            _title = displayName;
            transport = new StreamTerminalTransport();
            transport.DataReceived += OnTransportDataReceived;
            transport.ProcessExited += OnTransportExited;
            _transport = transport;
            opts = new StreamTransportOptions(readStream, writeStream, leaveOpen)
            {
                Columns = _screen.Columns,
                Rows = _screen.ViewportRows,
                OnResize = onResize,
            };
        }

        await transport.StartAsync(opts, cancellationToken).ConfigureAwait(false);
        TitleChanged?.Invoke(displayName);
        ScreenChanged?.Invoke();
    }

    /// <summary>
    /// Feeds raw VT output bytes directly into the managed VT processor (for tests or external streams).
    /// </summary>
    public void FeedOutput(ReadOnlySpan<byte> bytes)
    {
        if (_disposed || bytes.IsEmpty) return;
        lock (_sync)
        {
            if (_disposed) return;
            _vt.Process(bytes);
        }
        ScreenChanged?.Invoke();
    }

    /// <summary>
    /// Feeds UTF-8 text directly into the managed VT processor.
    /// </summary>
    public void FeedOutputText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        FeedOutput(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Encodes a normalized key press using RoyalTerminal's managed Kitty/legacy key encoder
    /// and writes the resulting VT sequence to the active transport.
    /// Returns true if a sequence was encoded and sent.
    /// </summary>
    public bool SendKey(
        string keyId,
        TerminalModifiers modifiers = TerminalModifiers.None,
        string? text = null,
        uint unshiftedCodepoint = 0,
        TerminalInputAction action = TerminalInputAction.Press)
    {
        if (_disposed) return false;
        byte[] sequence;
        lock (_sync)
        {
            if (_disposed) return false;
            var req = new TerminalKeyEncodingRequest(
                KeyId: keyId,
                Action: action,
                Text: text,
                Modifiers: modifiers,
                IsComposing: false,
                UnshiftedCodepoint: unshiftedCodepoint);
            if (!_vt.TryEncodeKey(in req, out sequence) || sequence.Length == 0)
            {
                return false;
            }
            if (_screen.ScrollOffset != 0)
            {
                _screen.ScrollOffset = 0;
            }
        }

        SendBytes(sequence);
        return true;
    }

    public void SendText(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return;
        lock (_sync)
        {
            if (_screen.ScrollOffset != 0)
            {
                _screen.ScrollOffset = 0;
            }
        }
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        SendBytes(bytes);
    }

    /// <summary>
    /// Sends pasted text, wrapping with bracketed-paste markers (CSI 200~ / CSI 201~) when active
    /// and normalizing CRLF/LF line endings to CR as terminals expect.
    /// </summary>
    public void SendPaste(string text)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return;
        string normalized = text.Replace("\r\n", "\r").Replace("\n", "\r");
        bool bracketed;
        lock (_sync)
        {
            bracketed = _vt.BracketedPaste;
            if (_screen.ScrollOffset != 0)
            {
                _screen.ScrollOffset = 0;
            }
        }

        // Blanks control characters: an "end of paste" code in the text would run the rest as typed commands
        SendBytes(TerminalPasteEncoder.Encode(normalized, bracketed));
    }

    public void SendBytes(ReadOnlySpan<byte> data)
    {
        if (_disposed || data.IsEmpty) return;
        byte[] copy = data.ToArray();
        try
        {
            _pty?.Write(copy, 0, copy.Length);
            _transport?.SendInput(copy);
        }
        catch
        {
            // Transport may have exited concurrently.
        }
    }

    public void Resize(int columns, int rows, int widthPx = 0, int heightPx = 0)
    {
        if (_disposed) return;
        columns = Math.Max(2, columns);
        rows = Math.Max(1, rows);

        bool changed;
        lock (_sync)
        {
            if (_disposed) return;
            changed = _screen.Columns != columns || _screen.ViewportRows != rows;
            if (changed)
            {
                _screen.Resize(columns, rows);
                if (widthPx > 0 && heightPx > 0)
                {
                    _vt.NotifyResize(columns, rows, widthPx, heightPx);
                }
                else
                {
                    _vt.NotifyResize(columns, rows);
                }
            }
        }

        if (changed)
        {
            try
            {
                if (widthPx > 0 && heightPx > 0)
                {
                    _pty?.Resize(columns, rows, widthPx, heightPx);
                }
                else
                {
                    _pty?.Resize(columns, rows);
                }
                _transport?.Resize(new TerminalSessionDimensions(columns, rows, widthPx, heightPx));
            }
            catch
            {
                // Ignore resize race on exit.
            }

            ScreenChanged?.Invoke();
        }
    }

    public void ScrollBy(int deltaLines)
    {
        if (_disposed || deltaLines == 0) return;
        bool changed;
        lock (_sync)
        {
            if (_screen.AlternateBufferActive) return;
            int before = _screen.ScrollOffset;
            int next = Math.Clamp(before + deltaLines, 0, _screen.MaxScrollOffset);
            _screen.ScrollOffset = next;
            changed = next != before;
        }
        if (changed) ScreenChanged?.Invoke();
    }

    public void ScrollToBottom()
    {
        if (_disposed) return;
        bool changed;
        lock (_sync)
        {
            changed = _screen.ScrollOffset != 0;
            _screen.ScrollOffset = 0;
        }
        if (changed) ScreenChanged?.Invoke();
    }

    /// <summary>
    /// Captures a tear-free immutable snapshot of the current viewport for rendering.
    /// </summary>
    public TerminalViewportSnapshot CaptureViewport()
    {
        lock (_sync)
        {
            int cols = _screen.Columns;
            int rows = _screen.ViewportRows;
            var cells = new TerminalSnapshotCell[rows][];

            for (int r = 0; r < rows; r++)
            {
                TerminalRow row = _screen.GetViewportRow(r);
                ReadOnlySpan<TerminalCell> src = row.ReadOnlyCells;
                var dst = new TerminalSnapshotCell[cols];
                int limit = Math.Min(cols, src.Length);
                for (int c = 0; c < limit; c++)
                {
                    ref readonly TerminalCell cell = ref src[c];
                    dst[c] = new TerminalSnapshotCell(
                        Codepoint: cell.Codepoint,
                        Grapheme: cell.Grapheme,
                        Foreground: cell.Foreground,
                        Background: cell.Background,
                        Attributes: cell.Attributes,
                        HasBackground: cell.HasBackground,
                        IsWide: cell.Width == 2,
                        IsWideSpacerHead: cell.IsWideSpacerHead,
                        IsWideContinuation: cell.Width == 0 && !cell.IsWideSpacerHead,
                        UnderlineColor: cell.UnderlineColor,
                        HasUnderlineColor: cell.HasUnderlineColor,
                        HyperlinkId: cell.HyperlinkId);
                }
                cells[r] = dst;
            }

            return new TerminalViewportSnapshot
            {
                Columns = cols,
                Rows = rows,
                Cells = cells,
                CursorCol = _vt.CursorCol,
                CursorRow = _vt.CursorRow,
                CursorVisible = _vt.CursorVisible && _screen.ScrollOffset == 0,
                ScrollOffset = _screen.ScrollOffset,
                MaxScrollOffset = _screen.MaxScrollOffset,
                AlternateScreen = _vt.AlternateScreen,
                DefaultForeground = _screen.DefaultForeground,
                DefaultBackground = _screen.DefaultBackground,
                Title = _title,
            };
        }
    }

    /// <summary>
    /// Extracts trimmed plain text for the visible viewport (or a rectangular selection).
    /// </summary>
    public string GetVisibleText()
    {
        TerminalViewportSnapshot snap = CaptureViewport();
        return ExtractText(snap, 0, 0, snap.Columns - 1, snap.Rows - 1);
    }

    public static string ExtractText(
        TerminalViewportSnapshot snap,
        int startCol, int startRow,
        int endCol, int endRow)
    {
        if (snap.Rows == 0 || snap.Columns == 0) return string.Empty;

        // Normalize selection direction
        if (startRow > endRow || (startRow == endRow && startCol > endCol))
        {
            (startRow, endRow) = (endRow, startRow);
            (startCol, endCol) = (endCol, startCol);
        }

        startRow = Math.Clamp(startRow, 0, snap.Rows - 1);
        endRow = Math.Clamp(endRow, 0, snap.Rows - 1);
        startCol = Math.Clamp(startCol, 0, snap.Columns - 1);
        endCol = Math.Clamp(endCol, 0, snap.Columns - 1);

        var sb = new StringBuilder();
        for (int r = startRow; r <= endRow; r++)
        {
            int c0 = r == startRow ? startCol : 0;
            int c1 = r == endRow ? endCol : snap.Columns - 1;
            var line = new StringBuilder();
            for (int c = c0; c <= c1; c++)
            {
                TerminalSnapshotCell cell = snap.Cells[r][c];
                if (cell.IsWideContinuation) continue;
                line.Append(cell.GetDisplayText());
            }
            sb.Append(line.ToString().TrimEnd());
            if (r < endRow) sb.AppendLine();
        }
        return sb.ToString();
    }

    private void OnTransportDataReceived(byte[] buffer, int count)
    {
        if (_disposed || count <= 0) return;
        FeedOutput(buffer.AsSpan(0, count));
    }

    private void OnTransportExited(int exitCode)
    {
        _hasExited = true;
        _exitCode = exitCode;
        ProcessExited?.Invoke(exitCode);
    }

    private void OnVtResponse(byte[] response)
    {
        if (response is { Length: > 0 })
        {
            SendBytes(response);
        }
    }

    private void OnTitleChanged(string title)
    {
        lock (_sync)
        {
            _title = title ?? string.Empty;
        }
        TitleChanged?.Invoke(_title);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _pty?.Stop(); } catch { }
        try { _pty?.Dispose(); } catch { }
        try { _transport?.StopAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        try { _transport?.Dispose(); } catch { }

        lock (_sync)
        {
            _vt.Dispose();
        }
    }
}
