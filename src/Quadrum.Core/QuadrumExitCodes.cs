namespace Quadrum.Core;

/// <summary>
/// Process exit codes shared between Quadrum.exe and Roda.Machines (card 2560A).
/// Roda treats non-zero unexpected exits (including <see cref="ConnectionLost"/>) as a dropped session
/// and posts a status-panel alert with a Reconnect action (1936B, 2565A).
/// </summary>
public static class QuadrumExitCodes
{
    /// <summary>Closed normally by the user or disconnected intentionally.</summary>
    public const int NormalClose = 0;

    /// <summary>Invalid launch arguments or missing session descriptor.</summary>
    public const int InvalidArguments = 1;

    /// <summary>Connection dropped and the quiet reconnect window expired without recovering (2565A).</summary>
    public const int ConnectionLost = 2;

    /// <summary>Initial connection refused or failed before a session was established.</summary>
    public const int ConnectFailed = 3;

    /// <summary>True when Roda should offer Reconnect in the status panel (1936B, 2560A).</summary>
    public static bool ShouldAlertReconnect(int exitCode) => exitCode != NormalClose;
}
