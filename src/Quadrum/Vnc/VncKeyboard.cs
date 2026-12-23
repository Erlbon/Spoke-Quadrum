using System.Runtime.InteropServices;
using System.Windows.Input;
using MarcusW.VncClient;

namespace Quadrum.Vnc;

/// <summary>
/// Turns key presses into what a VNC server needs: the character this PC's keyboard layout gives, and the key's position.
/// Remembers what it sent, so the release matches the press even when Shift was let go first.
/// </summary>
internal sealed class VncKeyboard(Action<KeySymbol, uint, bool> send, Func<bool> sendsKeyPositions)
{
    private const KeySymbol AltGr = (KeySymbol)0xFE03; // ISO_Level3_Shift
    private const uint MAPVK_VK_TO_VSC_EX = 4;
    private const uint KeepKeyboardState = 4;

    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyExW(uint code, uint mapType, IntPtr layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint vk, uint scanCode, byte[] state, [Out] char[] buffer, int bufferLength, uint flags, IntPtr layout);

    private readonly Dictionary<Key, (KeySymbol Symbol, uint Position)> _pressed = [];
    private int _leftCtrlTime;
    private bool _composing;

    /// <summary>Returns false when Windows should turn the key into text instead, as for an accent waiting for its letter.</summary>
    public bool Press(Key key, int timestamp, bool isRepeat)
    {
        // Windows reports AltGr as Ctrl and Alt pressed at the same moment. The Ctrl must not reach the server.
        bool altGrHeld = _pressed.TryGetValue(Key.RightAlt, out var rightAlt) && rightAlt.Symbol == AltGr;
        if (key == Key.LeftCtrl)
        {
            if (altGrHeld && isRepeat) return true;
            _leftCtrlTime = timestamp;
        }
        bool isAltGr = key == Key.RightAlt
            && (altGrHeld || (_pressed.ContainsKey(Key.LeftCtrl) && _leftCtrlTime == timestamp));
        if (isAltGr) Release(Key.LeftCtrl);

        IntPtr layout = GetKeyboardLayout(0);
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        uint position = PositionOf(vk, layout);
        KeySymbol? symbol = isAltGr ? AltGr : VncKeyMapper.FromControlKey(key);
        if (symbol == null)
        {
            var state = new byte[256];
            GetKeyboardState(state);
            char? typed = CharacterOf(vk, state, layout, out bool isAccent);
            if (typed is { } ch) symbol = VncKeyMapper.FromChar(ch);

            if (!sendsKeyPositions())
            {
                bool wasComposing = _composing;
                if (isAccent || typed != null) _composing = isAccent;
                if (wasComposing) return false;
            }
        }

        if (symbol == null && !(sendsKeyPositions() && position != 0)) return false;
        var sent = (symbol ?? default, position);
        _pressed[key] = sent;
        send(sent.Item1, position, true);
        return true;
    }

    public bool Release(Key key)
    {
        if (!_pressed.Remove(key, out var sent)) return false;
        send(sent.Symbol, sent.Position, false);
        return true;
    }

    public void ReleaseAll()
    {
        foreach (var key in _pressed.Keys.ToList()) Release(key);
        _composing = false;
    }

    /// <summary>The key's position as a PC scan code, with the high bit set for the extended keys.</summary>
    internal static uint PositionOf(uint vk, IntPtr layout)
    {
        uint code = MapVirtualKeyExW(vk, MAPVK_VK_TO_VSC_EX, layout);
        // Windows leaves the extended mark off these: Page Up to Down, Insert, Delete and the number pad's divide
        if (vk is (>= 0x21 and <= 0x28) or 0x2D or 0x2E or 0x6F) code |= 0xE000;
        return (code >> 8) switch
        {
            0 => code,
            0xE0 => (code & 0xFF) | 0x80,
            _ => 0,
        };
    }

    internal static char? CharacterOf(uint vk, byte[] state, IntPtr layout, out bool isAccent)
    {
        var buffer = new char[8];
        uint scanCode = MapVirtualKeyExW(vk, MAPVK_VK_TO_VSC_EX, layout) & 0xFF;
        int count = ToUnicodeEx(vk, scanCode, state, buffer, buffer.Length, KeepKeyboardState, layout);
        if (count == 0 || (count > 0 && buffer[0] < ' '))
        {
            // Ctrl+C types a control character: the server wants the C, and gets the Ctrl by itself.
            state = [.. state];
            foreach (int modifier in new[] { 0x11, 0x12, 0xA2, 0xA3, 0xA4, 0xA5 }) state[modifier] = 0;
            count = ToUnicodeEx(vk, scanCode, state, buffer, buffer.Length, KeepKeyboardState, layout);
        }
        isAccent = count < 0;
        return count > 0 && buffer[0] >= ' ' ? buffer[0] : null;
    }
}
