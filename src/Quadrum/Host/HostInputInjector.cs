// Adapted from onekb/OpenUU (MIT License, Copyright (c) 2026 onekb; see THIRD-PARTY-NOTICES.md).
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Quadrum.Core;
using Quadrum.Core.Protocol;
using Quadrum.Win32;

namespace Quadrum.Host;

/// <summary>
/// Dedicated input worker thread that syncs to the active Windows input desktop (<c>Default</c> / <c>Winlogon</c>
/// for Lock Screen &amp; UAC when running as SYSTEM) and injects mouse, scroll, keyboard, Unicode text, resize,
/// and Software SAS (<c>Ctrl+Alt+Del</c>) events.
/// </summary>
public sealed class HostInputInjector : IDisposable
{
    internal static readonly IntPtr RemoteInputMark = 0x51756164; // on every click and key sent here; also seen by another Quadrum on this PC

    /// <summary>The click or key that this window handles now came from the person who controls the PC.</summary>
    internal static bool CurrentInputIsRemote => GetMessageExtraInfo() == RemoteInputMark;

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern IntPtr GetMessageExtraInfo();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private readonly BlockingCollection<(object Session, ControlMessage? Message)> _queue = new(1024); // no message: the session ended
    private readonly HeldInputs _held = new();
    private readonly Queue<(object Session, int X, int Y)> _moves = new(); // the last places where the sessions put the pointer
    private readonly Thread _worker;
    private volatile bool _disposed;
    private long _lastDesktopSyncMs;

    public Action? OnRequestSas { get; set; }

    public HostInputInjector()
    {
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Quadrum-InputInjector" };
        _worker.Start();
    }

    /// <summary>The answer for a client that asks for Ctrl+Alt+Del where only the service may send it; otherwise null.</summary>
    internal ControlMessage? RefusalFor(ControlMessage msg)
    {
        if (OnRequestSas != null || msg.Type != "shortcut"
            || !string.Equals(msg.Shortcut, nameof(RemoteShortcut.CtrlAltDel), StringComparison.OrdinalIgnoreCase))
            return null;
        return new ControlMessage
        {
            Type = "shortcut_refused",
            Shortcut = nameof(RemoteShortcut.CtrlAltDel),
            Reason = "The other computer did not get Ctrl+Alt+Del. Windows accepts it only from the Quadrum service, "
                + "and that computer shares its screen from a window.",
        };
    }

    public void Enqueue(object session, ControlMessage msg)
    {
        if (_disposed) return;
        _queue.TryAdd((session, msg));
    }

    /// <summary>The session put the pointer there, and not the person at this PC or another session.</summary>
    internal bool PutPointerAt(object session, int x, int y)
    {
        lock (_moves) return _moves.Any(m => m.Session == session && Math.Abs(m.X - x) <= 1 && Math.Abs(m.Y - y) <= 1); // Windows rounds
    }

    /// <summary>Lets go of the keys and mouse buttons the session still holds down.</summary>
    public void EndSession(object session)
    {
        try { _queue.Add((session, null)); }
        catch (InvalidOperationException) { } // disposed: the worker lets go of everything
    }

    private void WorkerLoop()
    {
        DisplayMonitors.UseRealPixels();
        foreach (var (session, msg) in _queue.GetConsumingEnumerable())
        {
            if (_disposed) break;
            try
            {
                if (msg == null)
                {
                    Release(_held.TakeAll(session));
                    continue;
                }
                _held.Track(session, msg);
                Handle(session, msg);
            }
            catch { }
        }
        Release(_held.TakeAll());
    }

    private void Release(params ushort[] keys)
    {
        if (keys.Length == 0) return;
        SyncInputDesktop(force: true);
        foreach (ushort key in keys)
        {
            var (_, buttonUp, data) = ButtonEvents(key);
            if (buttonUp == 0)
            {
                SendVk(key, false);
                continue;
            }
            var inp = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { mouseData = data, dwFlags = buttonUp, dwExtraInfo = RemoteInputMark } } };
            SendInput(1, [inp], Marshal.SizeOf<INPUT>());
        }
    }

    private static (uint Down, uint Up, uint Data) ButtonEvents(ushort button) => button switch
    {
        HeldInputs.LeftButton => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP, 0),
        HeldInputs.RightButton => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP, 0),
        HeldInputs.MiddleButton => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP, 0),
        HeldInputs.BackButton => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 1),
        HeldInputs.ForwardButton => (MOUSEEVENTF_XDOWN, MOUSEEVENTF_XUP, 2),
        _ => default,
    };

    private unsafe void SyncInputDesktop(bool force)
    {
        long now = Environment.TickCount64;
        if (!force && now - _lastDesktopSyncMs < 80) return;
        _lastDesktopSyncMs = now;
        byte* nameBuf = stackalloc byte[64];
        _ = QuadrumMediaNative.openuu_sync_thread_to_input_desktop(nameBuf, 64);
    }

    private void Handle(object session, ControlMessage msg)
    {
        bool highPriority = !string.Equals(msg.MouseAction, "move", StringComparison.OrdinalIgnoreCase);
        SyncInputDesktop(highPriority);

        IntPtr hwnd = msg.WindowId != 0 ? new IntPtr(unchecked((int)msg.WindowId)) : IntPtr.Zero;
        if (hwnd != IntPtr.Zero && !IsWindow(hwnd))
        {
            if (HeldInputs.KeyOf(msg) is not 0 and var key && !HeldInputs.IsPress(msg)) Release(key); // Alt+F4 closes the window before its keys come up
            return;
        }

        switch (msg.Type)
        {
            case "mouse":
                HandleMouse(session, hwnd, msg);
                break;
            case "key":
                if (hwnd != IntPtr.Zero && msg.IsDown) FocusWindow(hwnd);
                SendVk(msg.VirtualKey, msg.IsDown);
                break;
            case "text":
                if (hwnd != IntPtr.Zero) FocusWindow(hwnd);
                if (!string.IsNullOrEmpty(msg.Text)) SendUnicodeText(msg.Text);
                break;
            case "resize":
                if (hwnd != IntPtr.Zero && msg.Width >= 120 && msg.Height >= 80)
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, msg.Width, msg.Height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
                break;
            case "shortcut":
                HandleShortcut(hwnd, msg.Shortcut);
                break;
        }
    }

    /// <summary>The place on the shared PC that belongs to a place in the picture.</summary>
    internal static (int X, int Y) PlaceIn(HostWindowCatalog.RECT area, ControlMessage msg) =>
        (area.Left + DisplayMath.ScalePixel(msg.X, msg.Width, area.Width), area.Top + DisplayMath.ScalePixel(msg.Y, msg.Height, area.Height));

    private void HandleMouse(object session, IntPtr hwnd, ControlMessage msg)
    {
        if (hwnd != IntPtr.Zero && string.Equals(msg.MouseAction, "down", StringComparison.OrdinalIgnoreCase))
            FocusWindow(hwnd);
        var (screenX, screenY) = PlaceIn(HostWindowCatalog.PictureArea(hwnd, msg.Screen, DisplayMonitors.Enumerate()), msg);

        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN); // all the screens together
        int width = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN)), height = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        screenX = Math.Clamp(screenX, left, left + width - 1);
        screenY = Math.Clamp(screenY, top, top + height - 1);
        lock (_moves)
        {
            _moves.Enqueue((session, screenX, screenY));
            if (_moves.Count > 32) _moves.Dequeue();
        }
        int absX = (int)Math.Round((screenX - left) * 65535.0 / Math.Max(1, width - 1));
        int absY = (int)Math.Round((screenY - top) * 65535.0 / Math.Max(1, height - 1));

        uint flags = MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | MOUSEEVENTF_MOVE;
        uint data = 0;

        switch (msg.MouseAction)
        {
            case "down":
            case "up":
                var button = ButtonEvents(HeldInputs.KeyOf(msg));
                flags |= HeldInputs.IsPress(msg) ? button.Down : button.Up;
                data = button.Data;
                break;
            case "wheel":
                flags |= MOUSEEVENTF_WHEEL;
                data = unchecked((uint)msg.WheelDelta);
                break;
        }

        var inp = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dx = absX, dy = absY, mouseData = data, dwFlags = flags, dwExtraInfo = RemoteInputMark } },
        };
        SendInput(1, [inp], Marshal.SizeOf<INPUT>());
    }

    private void HandleShortcut(IntPtr hwnd, string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return;
        if (string.Equals(shortcut, nameof(RemoteShortcut.CtrlAltDel), StringComparison.OrdinalIgnoreCase))
        {
            OnRequestSas?.Invoke();
            return;
        }

        if (hwnd != IntPtr.Zero) FocusWindow(hwnd);
        ushort[] chord = shortcut switch
        {
            nameof(RemoteShortcut.CtrlShiftEsc) => [0x11, 0x10, 0x1B],
            nameof(RemoteShortcut.AltTab) => [0x12, 0x09],
            nameof(RemoteShortcut.AltF4) => [0x12, 0x73],
            nameof(RemoteShortcut.WinD) => [0x5B, 0x44],
            nameof(RemoteShortcut.WinR) => [0x5B, 0x52],
            _ => [],
        };
        foreach (ushort vk in chord) SendVk(vk, true);
        for (int i = chord.Length - 1; i >= 0; i--) SendVk(chord[i], false);
    }

    private static void FocusWindow(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    private static void SendVk(ushort vk, bool down)
    {
        if (vk == 0) return;
        var inp = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = down ? 0 : KEYEVENTF_KEYUP, dwExtraInfo = RemoteInputMark } },
        };
        SendInput(1, [inp], Marshal.SizeOf<INPUT>());
    }

    private static void SendUnicodeText(string text)
    {
        var inputs = new INPUT[text.Length * 2];
        int n = 0;
        foreach (char ch in text)
        {
            inputs[n++] = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE, dwExtraInfo = RemoteInputMark } } };
            inputs[n++] = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP, dwExtraInfo = RemoteInputMark } } };
        }
        if (n > 0) SendInput((uint)n, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _worker.Join(1000); // the process may end right after this
    }
}
