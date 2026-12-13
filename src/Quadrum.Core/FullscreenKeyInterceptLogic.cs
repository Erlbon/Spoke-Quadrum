namespace Quadrum.Core;

public enum FullscreenHookAction
{
    /// <summary>Let Windows / WPF process the key normally.</summary>
    PassThrough,

    /// <summary>Ctrl+Alt+Home pressed: suppress locally and hand keys + bars back to Roda (card 2564A).</summary>
    ReleaseToRoda,

    /// <summary>Suppress locally and forward this key event directly to the remote session.</summary>
    ForwardToRemote,
}

/// <summary>
/// Pure decision rules for the fullscreen low-level keyboard hook (card 2564A).
/// Tracks modifier state across key-down / key-up transitions so Windows shell shortcuts
/// (<c>Win</c>, <c>Win+D</c>, <c>Alt+Tab</c>, <c>Alt+Esc</c>, <c>Ctrl+Esc</c>, <c>Ctrl+Shift+Esc</c>)
/// are captured only while fullscreen is active, <c>Win+L</c> always stays local, and
/// <c>Ctrl+Alt+Home</c> always releases keys and bars back to Roda.
/// </summary>
public sealed class FullscreenKeyInterceptLogic
{
    public const uint VkTab = 0x09;
    public const uint VkShift = 0x10;
    public const uint VkControl = 0x11;
    public const uint VkMenu = 0x12;
    public const uint VkEscape = 0x1B;
    public const uint VkHome = 0x24;
    public const uint VkL = 0x4C;
    public const uint VkLWin = 0x5B;
    public const uint VkRWin = 0x5C;
    public const uint VkLShift = 0xA0;
    public const uint VkRShift = 0xA1;
    public const uint VkLControl = 0xA2;
    public const uint VkRControl = 0xA3;
    public const uint VkLMenu = 0xA4;
    public const uint VkRMenu = 0xA5;

    private bool _lCtrl;
    private bool _rCtrl;
    private bool _lAlt;
    private bool _rAlt;
    private bool _lWin;
    private bool _rWin;
    private readonly HashSet<uint> _forwardedDownKeys = [];

    public bool IsCtrlDown => _lCtrl || _rCtrl;
    public bool IsAltDown => _lAlt || _rAlt;
    public bool IsWinDown => _lWin || _rWin;

    /// <summary>
    /// Decides what the fullscreen hook should do with <paramref name="vkCode"/>.
    /// When <paramref name="captureSystemKeys"/> is false (e.g. native RDP whose own hook captures
    /// Windows keys in fullscreen), only <c>Ctrl+Alt+Home</c> is intercepted.
    /// </summary>
    public FullscreenHookAction ProcessKey(uint vkCode, bool isUp, bool captureSystemKeys)
    {
        UpdateModifierState(vkCode, isUp);

        // Card 2564A: Ctrl+Alt+Home always gives Roda back its keys and bars.
        if (vkCode == VkHome && IsCtrlDown && IsAltDown)
        {
            return isUp ? FullscreenHookAction.PassThrough : FullscreenHookAction.ReleaseToRoda;
        }

        if (!captureSystemKeys)
            return FullscreenHookAction.PassThrough;

        // Release any key whose down event was previously forwarded so nothing sticks remotely.
        if (isUp && _forwardedDownKeys.Remove(vkCode))
            return FullscreenHookAction.ForwardToRemote;

        // Never hijack Win+L (local workstation lock).
        if (vkCode == VkL && IsWinDown)
            return FullscreenHookAction.PassThrough;

        bool isShellCombo =
            vkCode is VkLWin or VkRWin
            || IsWinDown
            || (IsAltDown && vkCode is VkTab or VkEscape)
            || (IsCtrlDown && vkCode == VkEscape);

        if (!isShellCombo)
            return FullscreenHookAction.PassThrough;

        if (!isUp)
            _forwardedDownKeys.Add(vkCode);
        return FullscreenHookAction.ForwardToRemote;
    }

    /// <summary>Returns all currently forwarded keys that need synthetic key-up events on release, then clears state.</summary>
    public uint[] ResetAndDrainForwardedKeys()
    {
        uint[] held = _forwardedDownKeys.Count == 0 ? [] : [.. _forwardedDownKeys];
        _forwardedDownKeys.Clear();
        _lCtrl = _rCtrl = _lAlt = _rAlt = _lWin = _rWin = false;
        return held;
    }

    private void UpdateModifierState(uint vkCode, bool isUp)
    {
        bool down = !isUp;
        switch (vkCode)
        {
            case VkLControl: _lCtrl = down; break;
            case VkRControl: _rCtrl = down; break;
            case VkControl: _lCtrl = _rCtrl = down; break;
            case VkLMenu: _lAlt = down; break;
            case VkRMenu: _rAlt = down; break;
            case VkMenu: _lAlt = _rAlt = down; break;
            case VkLWin: _lWin = down; break;
            case VkRWin: _rWin = down; break;
        }
    }
}
