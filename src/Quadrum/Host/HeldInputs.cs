using Quadrum.Core.Protocol;

namespace Quadrum.Host;

/// <summary>Remembers which keys and mouse buttons each session holds down, so they can be let go when it ends.</summary>
public sealed class HeldInputs
{
    public const ushort LeftButton = 0x01, RightButton = 0x02, MiddleButton = 0x04, BackButton = 0x05, ForwardButton = 0x06;

    private readonly HashSet<(object Session, ushort Key)> _held = [];

    /// <summary>The virtual key or mouse button a message presses or releases; 0 when it does neither.</summary>
    public static ushort KeyOf(ControlMessage msg) => msg switch
    {
        { Type: "key" } => msg.VirtualKey,
        { Type: "mouse", MouseAction: "down" or "up" } => msg.Button switch
        {
            0 => LeftButton,
            1 => RightButton,
            2 => MiddleButton,
            3 => BackButton,
            4 => ForwardButton,
            _ => 0,
        },
        _ => 0,
    };

    public static bool IsPress(ControlMessage msg) => msg.Type == "key" ? msg.IsDown : msg.MouseAction == "down";

    public void Track(object session, ControlMessage msg)
    {
        ushort key = KeyOf(msg);
        if (key == 0) return;
        if (IsPress(msg)) _held.Add((session, key));
        else _held.Remove((session, key));
    }

    /// <summary>Forgets what the session holds, or what every session holds, and returns it.</summary>
    public ushort[] TakeAll(object? session = null)
    {
        var taken = _held.Where(h => session == null || h.Session == session).ToList();
        _held.ExceptWith(taken);
        return taken.Select(h => h.Key).Distinct().ToArray();
    }
}
