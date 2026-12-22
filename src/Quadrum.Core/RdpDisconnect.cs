namespace Quadrum.Core;

/// <summary>Why Remote Desktop's control says a session ended (its discReason).</summary>
public static class RdpDisconnect
{
    /// <summary>True when the network failed, so trying again can help (2565A): name lookup (260, 520, 1288, 1540),
    /// timeout (264, 1796), socket (516, 772, 1028, 2308). A refused or cancelled sign-in is not.</summary>
    public static bool IsNetworkDrop(int reason) =>
        reason is 260 or 264 or 516 or 520 or 772 or 1028 or 1288 or 1540 or 1796 or 2308;

    /// <summary>What to tell the user, and whether this was a normal end. A sign-out arrives as reason 3, like a
    /// server's own cut: only the extended reason (12, exDiscReasonLogoffByUser) tells them apart.</summary>
    public static (string Message, bool Normal) Describe(int reason, int extendedReason, bool userClosed, string title)
    {
        if (extendedReason == 12) return ($"Signed out of {title}.", true);
        if (userClosed || reason is 1 or 2) return ($"Disconnected from {title}.", true);
        return ($"Remote Desktop disconnected (code {reason}).", false);
    }
}
