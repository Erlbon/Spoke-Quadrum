namespace Quadrum.Core;

/// <summary>
/// Push-to-talk. The microphone is on while the button or the key is held. A short click leaves it on until the next one.
/// </summary>
public sealed class TalkSwitch
{
    private const long ShortClickMs = 300;

    private bool _leftOn;
    private bool _wasLeftOn;
    private bool _buttonHeld;
    private bool _keyHeld;
    private long _pressedAtMs;

    public bool IsOn => _leftOn || _buttonHeld || _keyHeld;

    public void PressButton(long nowMs)
    {
        _wasLeftOn = _leftOn;
        _leftOn = false;
        _buttonHeld = true;
        _pressedAtMs = nowMs;
    }

    public void ReleaseButton(long nowMs)
    {
        if (!_buttonHeld) return;
        _buttonHeld = false;
        _leftOn = !_wasLeftOn && nowMs - _pressedAtMs < ShortClickMs;
    }

    public void CancelButton() => _buttonHeld = false;

    public void HoldKey(bool held) => _keyHeld = held;

    public void Toggle() => _leftOn = !_leftOn;

    public void TurnOff() => _leftOn = _buttonHeld = _keyHeld = false;
}
