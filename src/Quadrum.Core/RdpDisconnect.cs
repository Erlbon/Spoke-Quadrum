namespace Quadrum.Core;

/// <summary>Why Remote Desktop's control says a session ended (its discReason).</summary>
public static class RdpDisconnect
{
    /// <summary>True when the network failed, so trying again can help (2565A): name lookup (260, 520, 1288, 1540),
    /// timeout (264, 1796), socket (516, 772, 1028, 2308). A refused or cancelled sign-in is not.</summary>
    public static bool IsNetworkDrop(int reason) =>
        reason is 260 or 264 or 516 or 520 or 772 or 1028 or 1288 or 1540 or 1796 or 2308;
}
