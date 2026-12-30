using Quadrum.Core.Protocol;
using Quadrum.Win32;

namespace Quadrum.Host;

/// <summary>
/// Tells one viewer what the pointer of this PC looks like, and where it is while somebody else moves it (card 4445A).
/// </summary>
/// <param name="putThere">Says whether the viewer itself moved the pointer to this place.</param>
internal sealed class PointerReporter(Func<int, int, bool> putThere, Func<IntPtr, (byte[] Png, int HotX, int HotY)?> pictureOf)
{
    private PointerState? _last;
    private bool _othersMove;

    /// <param name="area">The part of the screen that the viewer sees.</param>
    /// <returns>Null when there is nothing new.</returns>
    public ControlMessage? Next(PointerState now, HostWindowCatalog.RECT area)
    {
        bool first = _last == null;
        bool newShape = first || _last!.Value.Shape != now.Shape;
        bool moved = !first && (_last!.Value.X, _last.Value.Y) != (now.X, now.Y);
        bool othersMoved = _othersMove;
        if (moved)
        {
            bool inside = now.X >= area.Left && now.X < area.Right && now.Y >= area.Top && now.Y < area.Bottom;
            _othersMove = inside && !putThere(now.X, now.Y);
        }
        _last = now;
        if (!newShape && _othersMove == othersMoved && !(moved && _othersMove)) return null;

        var message = new ControlMessage
        {
            Type = "pointer",
            OthersMove = _othersMove,
            X = now.X - area.Left,
            Y = now.Y - area.Top,
            Width = area.Width,
            Height = area.Height,
        };
        if (newShape)
        {
            var picture = now.Shape != IntPtr.Zero ? pictureOf(now.Shape) : null;
            message.Shape = picture is { } shape ? Convert.ToBase64String(shape.Png) : "";
            message.HotX = picture?.HotX ?? 0;
            message.HotY = picture?.HotY ?? 0;
        }
        return message;
    }
}
