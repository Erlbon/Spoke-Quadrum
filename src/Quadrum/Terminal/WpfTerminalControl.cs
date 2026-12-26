// Licensed under the Apache License 2.0.
// Lightweight, self-contained WPF renderer over Roda.TerminalCore.TerminalEngineSession.
// All VT parsing, Unicode width, key encoding, and ConPTY I/O stay in Roda.TerminalCore
// so a future Route A Avalonia control can swap in cleanly without touching the engine.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Roda.TerminalCore;
using RoyalTerminal.Avalonia.Rendering;
using RoyalTerminal.Terminal;

namespace Quadrum.Terminal;

/// <summary>How a terminal looks: its font, the selection and cursor colours (ARGB, the cursor's alpha is ignored),
/// and colours that replace others when drawn (the standard ANSI colours a tool asks for, swapped for a theme's).</summary>
public sealed record TerminalLook(
    string FontFamily,
    uint Selection,
    uint Cursor,
    IReadOnlyDictionary<uint, uint> Replace);

public sealed class WpfTerminalControl : FrameworkElement, IDisposable
{
    public static readonly TerminalLook DefaultLook = new(
        "Cascadia Mono, Consolas, Lucida Console, Courier New", 0x663C5F86u, 0xFFE8A33Du, new Dictionary<uint, uint>());

    private readonly TerminalEngineSession _session;
    private readonly Dictionary<uint, SolidColorBrush> _brushCache = new();
    private TerminalLook _look = DefaultLook;
    private Typeface _normalTypeface;
    private Typeface _boldTypeface;
    private Typeface _italicTypeface;
    private Typeface _boldItalicTypeface;

    private double _fontSize = 13.5;
    private double _cellWidth = 8.0;
    private double _cellHeight = 17.0;
    private double _dpiScale = 1.0;
    private TerminalViewportSnapshot? _snapshot;
    private int _renderScheduled;
    private bool _disposed;
    private readonly WheelSteps _wheel = new();

    // Mouse selection state (viewport cell coordinates)
    private bool _selecting;
    private (int Col, int Row)? _selStart;
    private (int Col, int Row)? _selEnd;

    public WpfTerminalControl(TerminalEngineSession session, double fontSize = 13.5)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _fontSize = Math.Clamp(fontSize, 9.0, 28.0);

        (_normalTypeface, _boldTypeface, _italicTypeface, _boldItalicTypeface) = BuildTypefaces(_look.FontFamily);

        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        Cursor = Cursors.IBeam;

        _session.ScreenChanged += OnSessionScreenChanged;
        Loaded += (_, _) =>
        {
            UpdateMetrics();
            SyncGridSizeToBounds();
            ScheduleRender();
        };
    }

    public TerminalEngineSession Session => _session;

    /// <summary>Another program holds the clipboard: a copy (false) or a paste (true) did not happen.</summary>
    public event Action<bool>? ClipboardBusy;

    /// <summary>What to type when files are dropped here. Null: files cannot be dropped.</summary>
    public Func<string[], string>? TextForFiles
    {
        get => _textForFiles;
        set { _textForFiles = value; AllowDrop = value is not null; }
    }
    private Func<string[], string>? _textForFiles;

    /// <summary>True once the user has typed or pasted something here.</summary>
    public bool HadInput { get; private set; }

    public void ApplyLook(TerminalLook look)
    {
        _look = look ?? throw new ArgumentNullException(nameof(look));
        (_normalTypeface, _boldTypeface, _italicTypeface, _boldItalicTypeface) = BuildTypefaces(look.FontFamily);
        _brushCache.Clear();
        UpdateMetrics();
        SyncGridSizeToBounds();
        ScheduleRender();
    }

    private static (Typeface Normal, Typeface Bold, Typeface Italic, Typeface BoldItalic) BuildTypefaces(string familyName)
    {
        var family = new FontFamily(familyName);
        return (
            new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            new Typeface(family, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal),
            new Typeface(family, FontStyles.Italic, FontWeights.Bold, FontStretches.Normal));
    }

    private uint Replaced(uint argb) => _look.Replace.TryGetValue(argb, out uint themed) ? themed : argb;

    public double FontSize
    {
        get => _fontSize;
        set
        {
            double clamped = Math.Clamp(value, 9.0, 28.0);
            if (Math.Abs(clamped - _fontSize) < 0.01) return;
            _fontSize = clamped;
            UpdateMetrics();
            SyncGridSizeToBounds();
            ScheduleRender();
        }
    }

    public bool HasSelection => _selStart.HasValue && _selEnd.HasValue && _selStart.Value != _selEnd.Value;

    public void CopySelection()
    {
        TerminalViewportSnapshot? snap = _snapshot ?? _session.CaptureViewport();
        string text = HasSelection
            ? TerminalEngineSession.ExtractText(snap, _selStart!.Value.Col, _selStart.Value.Row, _selEnd!.Value.Col, _selEnd.Value.Row)
            : _session.GetVisibleText();
        if (!string.IsNullOrEmpty(text))
        {
            try { Clipboard.SetText(text); }
            catch (COMException) { ClipboardBusy?.Invoke(false); }
        }
    }

    public void PasteClipboard()
    {
        string? text = null;
        try
        {
            if (Clipboard.ContainsText()) text = Clipboard.GetText();
        }
        catch (COMException)
        {
            ClipboardBusy?.Invoke(true);
            return;
        }

        if (!string.IsNullOrEmpty(text))
        {
            ClearSelection();
            HadInput = true;
            _session.SendPaste(text);
        }
    }

    public void ClearSelection()
    {
        if (_selStart.HasValue || _selEnd.HasValue)
        {
            _selStart = null;
            _selEnd = null;
            InvalidateVisual();
        }
    }

    private void OnSessionScreenChanged()
    {
        if (_disposed) return;
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _renderScheduled, 1) != 0) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            Interlocked.Exchange(ref _renderScheduled, 0);
            if (_disposed) return;
            _snapshot = _session.CaptureViewport();
            InvalidateVisual();
        });
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateMetrics();
        SyncGridSizeToBounds();
        ScheduleRender();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        SyncGridSizeToBounds();
        ScheduleRender();
    }

    private void UpdateMetrics()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        _dpiScale = dpi.PixelsPerDip > 0 ? dpi.PixelsPerDip : 1.0;

        var sample = new FormattedText(
            "MMMMMMMMMM",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _normalTypeface,
            _fontSize,
            Brushes.White,
            _dpiScale);

        _cellWidth = Math.Max(4.0, sample.WidthIncludingTrailingWhitespace / 10.0);
        _cellHeight = Math.Max(10.0, Math.Ceiling(sample.Height));
    }

    private void SyncGridSizeToBounds()
    {
        if (ActualWidth < _cellWidth * 2 || ActualHeight < _cellHeight) return;
        int cols = Math.Max(2, (int)Math.Floor((ActualWidth - 8) / _cellWidth));
        int rows = Math.Max(1, (int)Math.Floor((ActualHeight - 8) / _cellHeight));
        int wPx = (int)Math.Round(ActualWidth * _dpiScale);
        int hPx = (int)Math.Round(ActualHeight * _dpiScale);
        _session.Resize(cols, rows, wPx, hPx);
    }

    protected override void OnRender(DrawingContext dc)
    {
        TerminalViewportSnapshot snap = _snapshot ?? _session.CaptureViewport();
        _snapshot = snap;

        SolidColorBrush defaultBg = GetBrush(snap.DefaultBackground);
        dc.DrawRectangle(defaultBg, null, new Rect(0, 0, ActualWidth, ActualHeight));

        const double padX = 4.0;
        const double padY = 4.0;

        (int sCol, int sRow, int eCol, int eRow)? sel = GetNormalizedSelection();
        SolidColorBrush selBrush = GetBrush(_look.Selection);

        for (int r = 0; r < snap.Rows; r++)
        {
            TerminalSnapshotCell[] row = snap.Cells[r];
            double y = padY + r * _cellHeight;

            for (int c = 0; c < snap.Columns; c++)
            {
                TerminalSnapshotCell cell = row[c];
                if (cell.IsWideContinuation) continue;

                int spanCols = cell.IsWide ? 2 : 1;
                double x = padX + c * _cellWidth;
                double w = _cellWidth * spanCols;

                bool inverse = (cell.Attributes & CellAttributes.Inverse) != 0;
                uint fg = inverse ? (cell.HasBackground ? cell.Background : snap.DefaultBackground) : (cell.Foreground != 0 ? cell.Foreground : snap.DefaultForeground);
                uint bg = inverse ? (cell.Foreground != 0 ? cell.Foreground : snap.DefaultForeground) : cell.Background;
                fg = Replaced(fg);
                bg = Replaced(bg);

                if (inverse || (cell.HasBackground && bg != snap.DefaultBackground))
                {
                    dc.DrawRectangle(GetBrush(bg), null, new Rect(x, y, w + 0.5, _cellHeight + 0.5));
                }

                if (sel.HasValue && IsCellSelected(c, r, sel.Value))
                {
                    dc.DrawRectangle(selBrush, null, new Rect(x, y, w + 0.5, _cellHeight));
                }

                if (!cell.IsSpace && (cell.Attributes & CellAttributes.Hidden) == 0)
                {
                    uint drawFg = (cell.Attributes & CellAttributes.Dim) != 0 ? DimColor(fg) : fg;
                    Typeface tf = ResolveTypeface(cell.Attributes);
                    var ft = new FormattedText(
                        cell.GetDisplayText(),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        tf,
                        _fontSize,
                        GetBrush(drawFg),
                        _dpiScale);
                    dc.DrawText(ft, new Point(x, y));
                }

                if ((cell.Attributes & CellAttributes.Underline) != 0)
                {
                    uint ulColor = cell.HasUnderlineColor ? cell.UnderlineColor : fg;
                    var pen = new Pen(GetBrush(ulColor), 1.0);
                    dc.DrawLine(pen, new Point(x, y + _cellHeight - 1.5), new Point(x + w, y + _cellHeight - 1.5));
                }

                if ((cell.Attributes & CellAttributes.Strikethrough) != 0)
                {
                    var pen = new Pen(GetBrush(fg), 1.0);
                    double midY = y + _cellHeight * 0.52;
                    dc.DrawLine(pen, new Point(x, midY), new Point(x + w, midY));
                }
            }
        }

        // Cursor
        if (snap.CursorVisible && snap.CursorRow >= 0 && snap.CursorRow < snap.Rows && snap.CursorCol >= 0 && snap.CursorCol < snap.Columns)
        {
            double cx = padX + snap.CursorCol * _cellWidth;
            double cy = padY + snap.CursorRow * _cellHeight;
            var cursorRect = new Rect(cx, cy, _cellWidth, _cellHeight);
            uint cursorRgb = _look.Cursor & 0x00FFFFFFu;
            if (IsKeyboardFocused)
            {
                dc.DrawRectangle(GetBrush(0x88000000u | cursorRgb), null, cursorRect);
            }
            else
            {
                dc.DrawRectangle(null, new Pen(GetBrush(0xAA000000u | cursorRgb), 1.0), cursorRect);
            }
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;

        // Copy / Paste / Zoom shortcuts
        if ((mods & ModifierKeys.Control) != 0 && (mods & ModifierKeys.Shift) != 0)
        {
            if (key == Key.C) { CopySelection(); e.Handled = true; return; }
            if (key == Key.V) { PasteClipboard(); e.Handled = true; return; }
        }
        if ((mods & ModifierKeys.Control) != 0 && (mods & ModifierKeys.Alt) == 0)
        {
            if (key is Key.OemPlus or Key.Add) { FontSize += 1.0; e.Handled = true; return; }
            if (key is Key.OemMinus or Key.Subtract) { FontSize -= 1.0; e.Handled = true; return; }
            if (key is Key.D0 or Key.NumPad0) { FontSize = 13.5; e.Handled = true; return; }
        }

        // Let plain printable text flow through OnTextInput so dead keys and IME work naturally.
        bool hasCtrlOrAlt = (mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;
        // Windows reports AltGr as Ctrl+Alt together; those keys type characters such as @ { [ ] } \ $.
        bool isAltGr = (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt);
        if ((!hasCtrlOrAlt || isAltGr) && !IsSpecialKey(key))
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        string? keyId = MapWpfKeyToKeyId(key, out uint unshiftedCodepoint);
        if (keyId is not null)
        {
            TerminalModifiers termMods = MapModifiers(mods);
            if (_session.SendKey(keyId, termMods, text: null, unshiftedCodepoint: unshiftedCodepoint))
            {
                HadInput = true;
                ClearSelection();
                e.Handled = true;
                return;
            }
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text))
        {
            // Control characters already handled in OnPreviewKeyDown
            if (e.Text.Length == 1 && e.Text[0] < 0x20)
            {
                e.Handled = true;
                return;
            }
            HadInput = true;
            ClearSelection();
            _session.SendText(e.Text);
            e.Handled = true;
            return;
        }
        base.OnTextInput(e);
    }

    /// <summary>A file can be dropped here while the program runs; anything else cannot.</summary>
    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = _textForFiles is not null && _session.IsRunning && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Types the text for the dropped files. It does not press Enter.</summary>
    protected override void OnDrop(DragEventArgs e)
    {
        e.Handled = true;
        if (_textForFiles is null || !_session.IsRunning || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        ClearSelection();
        HadInput = true;
        _session.SendPaste(_textForFiles(files));
        Window.GetWindow(this)?.Activate();
        Focus();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        Keyboard.Focus(this);

        if (e.ChangedButton == MouseButton.Right)
        {
            if (HasSelection) { CopySelection(); ClearSelection(); }
            else PasteClipboard();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left)
        {
            Point p = e.GetPosition(this);
            var cell = HitTestCell(p);
            _selecting = true;
            _selStart = cell;
            _selEnd = cell;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_selecting && e.LeftButton == MouseButtonState.Pressed)
        {
            _selEnd = HitTestCell(e.GetPosition(this));
            InvalidateVisual();
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_selecting && e.ChangedButton == MouseButton.Left)
        {
            _selecting = false;
            ReleaseMouseCapture();
            _selEnd = HitTestCell(e.GetPosition(this));
            InvalidateVisual();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        int lines = _wheel.Lines(e.Delta);
        if (lines != 0) _session.ScrollBy(lines);
        e.Handled = true;
    }

    private (int Col, int Row) HitTestCell(Point p)
    {
        int col = Math.Clamp((int)Math.Floor((p.X - 4.0) / _cellWidth), 0, Math.Max(0, _session.Columns - 1));
        int row = Math.Clamp((int)Math.Floor((p.Y - 4.0) / _cellHeight), 0, Math.Max(0, _session.Rows - 1));
        return (col, row);
    }

    private (int SCol, int SRow, int ECol, int ERow)? GetNormalizedSelection()
    {
        if (!_selStart.HasValue || !_selEnd.HasValue || _selStart.Value == _selEnd.Value) return null;
        var a = _selStart.Value;
        var b = _selEnd.Value;
        if (a.Row > b.Row || (a.Row == b.Row && a.Col > b.Col)) (a, b) = (b, a);
        return (a.Col, a.Row, b.Col, b.Row);
    }

    private static bool IsCellSelected(int col, int row, (int SCol, int SRow, int ECol, int ERow) s)
    {
        if (row < s.SRow || row > s.ERow) return false;
        if (row == s.SRow && col < s.SCol) return false;
        if (row == s.ERow && col > s.ECol) return false;
        return true;
    }

    private Typeface ResolveTypeface(CellAttributes attrs)
    {
        bool bold = (attrs & CellAttributes.Bold) != 0;
        bool italic = (attrs & CellAttributes.Italic) != 0;
        if (bold && italic) return _boldItalicTypeface;
        if (bold) return _boldTypeface;
        if (italic) return _italicTypeface;
        return _normalTypeface;
    }

    private SolidColorBrush GetBrush(uint argb)
    {
        if (_brushCache.TryGetValue(argb, out SolidColorBrush? b)) return b;
        byte a = (byte)((argb >> 24) & 0xFF);
        byte r = (byte)((argb >> 16) & 0xFF);
        byte g = (byte)((argb >> 8) & 0xFF);
        byte bl = (byte)(argb & 0xFF);
        b = new SolidColorBrush(Color.FromArgb(a == 0 ? (byte)0xFF : a, r, g, bl));
        b.Freeze();
        if (_brushCache.Count > 512) _brushCache.Clear();
        _brushCache[argb] = b;
        return b;
    }

    private static uint DimColor(uint argb)
    {
        byte a = (byte)((argb >> 24) & 0xFF);
        byte r = (byte)(((argb >> 16) & 0xFF) * 2 / 3);
        byte g = (byte)(((argb >> 8) & 0xFF) * 2 / 3);
        byte b = (byte)((argb & 0xFF) * 2 / 3);
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    private static bool IsSpecialKey(Key key) => key is
        Key.Return or Key.Enter or Key.Back or Key.Tab or Key.Escape or
        Key.Up or Key.Down or Key.Left or Key.Right or
        Key.Home or Key.End or Key.PageUp or Key.PageDown or
        Key.Insert or Key.Delete or
        >= Key.F1 and <= Key.F24;

    private static TerminalModifiers MapModifiers(ModifierKeys mods)
    {
        TerminalModifiers m = TerminalModifiers.None;
        if ((mods & ModifierKeys.Shift) != 0) m |= TerminalModifiers.Shift;
        if ((mods & ModifierKeys.Control) != 0) m |= TerminalModifiers.Control;
        if ((mods & ModifierKeys.Alt) != 0) m |= TerminalModifiers.Alt;
        if ((mods & ModifierKeys.Windows) != 0) m |= TerminalModifiers.Meta;
        return m;
    }

    private static string? MapWpfKeyToKeyId(Key key, out uint unshiftedCodepoint)
    {
        unshiftedCodepoint = 0;
        if (key is >= Key.A and <= Key.Z)
        {
            char c = (char)('a' + (key - Key.A));
            unshiftedCodepoint = c;
            return ((char)('A' + (key - Key.A))).ToString();
        }
        if (key is >= Key.D0 and <= Key.D9)
        {
            char c = (char)('0' + (key - Key.D0));
            unshiftedCodepoint = c;
            return "D" + c;
        }
        if (key is >= Key.F1 and <= Key.F24)
        {
            return "F" + (1 + (key - Key.F1));
        }

        return key switch
        {
            Key.Return => "Return",
            Key.Back => "Back",
            Key.Tab => "Tab",
            Key.Escape => "Escape",
            Key.Space => "Space",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            Key.OemOpenBrackets => SetCp("[", '[', out unshiftedCodepoint),
            Key.OemCloseBrackets => SetCp("]", ']', out unshiftedCodepoint),
            Key.Oem5 => SetCp("OemBackslash", '\\', out unshiftedCodepoint),
            Key.OemMinus => SetCp("OemMinus", '-', out unshiftedCodepoint),
            Key.OemPlus => SetCp("OemPlus", '=', out unshiftedCodepoint),
            _ => null,
        };
    }

    private static string SetCp(string id, char cp, out uint codepoint)
    {
        codepoint = cp;
        return id;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.ScreenChanged -= OnSessionScreenChanged;
    }
}
