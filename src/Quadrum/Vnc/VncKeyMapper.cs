using System.Windows.Input;
using MarcusW.VncClient;
using Quadrum.Core;

namespace Quadrum.Vnc;

/// <summary>Maps WPF keys, Unicode characters, and Roda shortcuts onto X11 KeySyms for RFB/VNC.</summary>
public static class VncKeyMapper
{
    public static KeySymbol? FromWpfKey(Key key, ModifierKeys modifiers)
    {
        bool shift = (modifiers & ModifierKeys.Shift) != 0;

        if (key is >= Key.A and <= Key.Z)
        {
            int offset = key - Key.A;
            return (KeySymbol)((shift ? 'A' : 'a') + offset);
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            if (!shift) return (KeySymbol)('0' + (key - Key.D0));
            return (key - Key.D0) switch
            {
                0 => (KeySymbol)')',
                1 => (KeySymbol)'!',
                2 => (KeySymbol)'@',
                3 => (KeySymbol)'#',
                4 => (KeySymbol)'$',
                5 => (KeySymbol)'%',
                6 => (KeySymbol)'^',
                7 => (KeySymbol)'&',
                8 => (KeySymbol)'*',
                9 => (KeySymbol)'(',
                _ => null,
            };
        }

        if (key is >= Key.F1 and <= Key.F12)
            return (KeySymbol)(0xFFBE + (key - Key.F1));

        return key switch
        {
            Key.Back => (KeySymbol)0xFF08,
            Key.Tab => (KeySymbol)0xFF09,
            Key.Return => (KeySymbol)0xFF0D,
            Key.Escape => (KeySymbol)0xFF1B,
            Key.Space => (KeySymbol)0x0020,
            Key.Home => (KeySymbol)0xFF50,
            Key.Left => (KeySymbol)0xFF51,
            Key.Up => (KeySymbol)0xFF52,
            Key.Right => (KeySymbol)0xFF53,
            Key.Down => (KeySymbol)0xFF54,
            Key.PageUp => (KeySymbol)0xFF55,
            Key.PageDown => (KeySymbol)0xFF56,
            Key.End => (KeySymbol)0xFF57,
            Key.Insert => (KeySymbol)0xFF63,
            Key.Delete => (KeySymbol)0xFFFF,
            Key.LeftShift => (KeySymbol)0xFFE1,
            Key.RightShift => (KeySymbol)0xFFE2,
            Key.LeftCtrl => (KeySymbol)0xFFE3,
            Key.RightCtrl => (KeySymbol)0xFFE4,
            Key.CapsLock => (KeySymbol)0xFFE5,
            Key.LeftAlt => (KeySymbol)0xFFE9,
            Key.RightAlt => (KeySymbol)0xFFEA,
            Key.LWin => (KeySymbol)0xFFEB,
            Key.RWin => (KeySymbol)0xFFEC,
            Key.OemMinus => (KeySymbol)(shift ? '_' : '-'),
            Key.OemPlus => (KeySymbol)(shift ? '+' : '='),
            Key.OemOpenBrackets => (KeySymbol)(shift ? '{' : '['),
            Key.OemCloseBrackets => (KeySymbol)(shift ? '}' : ']'),
            Key.OemPipe => (KeySymbol)(shift ? '|' : '\\'),
            Key.OemSemicolon => (KeySymbol)(shift ? ':' : ';'),
            Key.OemQuotes => (KeySymbol)(shift ? '"' : '\''),
            Key.OemComma => (KeySymbol)(shift ? '<' : ','),
            Key.OemPeriod => (KeySymbol)(shift ? '>' : '.'),
            Key.OemQuestion => (KeySymbol)(shift ? '?' : '/'),
            Key.OemTilde => (KeySymbol)(shift ? '~' : '`'),
            _ => null,
        };
    }

    public static KeySymbol FromChar(char ch) =>
        ch < 0x100 ? (KeySymbol)ch : (KeySymbol)(0x01000000 | ch);

    public static KeySymbol[] ShortcutChord(RemoteShortcut shortcut) => shortcut switch
    {
        RemoteShortcut.CtrlAltDel => [(KeySymbol)0xFFE3, (KeySymbol)0xFFE9, (KeySymbol)0xFFFF],
        RemoteShortcut.CtrlShiftEsc => [(KeySymbol)0xFFE3, (KeySymbol)0xFFE1, (KeySymbol)0xFF1B],
        RemoteShortcut.AltTab => [(KeySymbol)0xFFE9, (KeySymbol)0xFF09],
        RemoteShortcut.AltF4 => [(KeySymbol)0xFFE9, (KeySymbol)0xFFC1],
        RemoteShortcut.WinD => [(KeySymbol)0xFFEB, (KeySymbol)'d'],
        RemoteShortcut.WinR => [(KeySymbol)0xFFEB, (KeySymbol)'r'],
        _ => [],
    };
}
