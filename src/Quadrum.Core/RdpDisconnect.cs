namespace Quadrum.Core;

/// <summary>Why Remote Desktop's control says a session ended (its discReason).</summary>
public static class RdpDisconnect
{
    /// <summary>True when the network failed, so trying again can help (2565A): name lookup (260, 520, 1288, 1540),
    /// timeout (264, 1796), socket (516, 772, 1028, 2308). A refused or cancelled sign-in is not.</summary>
    public static bool IsNetworkDrop(int reason) =>
        reason is 260 or 264 or 516 or 520 or 772 or 1028 or 1288 or 1540 or 1796 or 2308;

    /// <summary>True when the other computer did not accept the name or password. IronRDP gives no code for it, only these texts.</summary>
    public static bool IsRefusedSignIn(string description) =>
        description is "CredSSP authentication failed." or "The RDP server denied access.";

    /// <summary>True when the session was signed out. That arrives as discReason 3, like a server's own cut: only the
    /// extended reason tells them apart (2 exDiscReasonAPIInitiatedLogoff, 12 exDiscReasonLogoffByUser).</summary>
    public static bool IsSignOut(int extendedReason) => extendedReason is 2 or 12;
}
