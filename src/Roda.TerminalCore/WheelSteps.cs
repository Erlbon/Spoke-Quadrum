// Licensed under the Apache License 2.0.
namespace Roda.TerminalCore;

/// <summary>Turns mouse-wheel movement into lines: three for a notch of 120. A touchpad sends many smaller movements;
/// they are added up until they make a line.</summary>
public sealed class WheelSteps
{
    private const int PerLine = 120 / 3;
    private int _rest;

    public int Lines(int delta)
    {
        if ((delta < 0) != (_rest < 0)) _rest = 0; // the other way: start again
        _rest += delta;
        int lines = _rest / PerLine;
        _rest -= lines * PerLine;
        return lines;
    }
}
