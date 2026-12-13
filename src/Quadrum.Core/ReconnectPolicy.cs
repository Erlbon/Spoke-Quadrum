namespace Quadrum.Core;

public enum ReconnectPhase
{
    Connected,
    Reconnecting,
    StoppedByUser,
    TimedOut,
}

/// <summary>
/// Quiet reconnect policy for dropped sessions (Roda cards 2565A, 2915A).
/// Retries for two minutes over the last picture with bounded backoff before yielding to Roda's status-panel alert.
/// </summary>
public sealed class ReconnectPolicy
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(2);
    private static readonly int[] BackoffSeconds = [2, 3, 5, 8, 10, 12, 15];

    private readonly TimeSpan _window;
    private DateTimeOffset? _droppedAt;

    public ReconnectPolicy(TimeSpan? window = null)
    {
        _window = window ?? DefaultWindow;
    }

    public ReconnectPhase Phase { get; private set; } = ReconnectPhase.Connected;
    public int AttemptCount { get; private set; }

    public void MarkConnected()
    {
        Phase = ReconnectPhase.Connected;
        AttemptCount = 0;
        _droppedAt = null;
    }

    public void StopByUser()
    {
        Phase = ReconnectPhase.StoppedByUser;
    }

    /// <summary>
    /// Records a disconnect or failed retry at <paramref name="now"/> and returns how long to wait
    /// before the next attempt, or <c>null</c> once the 2-minute window has elapsed or the user pressed Stop.
    /// </summary>
    public TimeSpan? NextDelay(DateTimeOffset now)
    {
        if (Phase == ReconnectPhase.StoppedByUser)
            return null;

        _droppedAt ??= now;
        TimeSpan elapsed = now - _droppedAt.Value;
        if (elapsed >= _window)
        {
            Phase = ReconnectPhase.TimedOut;
            return null;
        }

        Phase = ReconnectPhase.Reconnecting;
        int idx = Math.Min(AttemptCount, BackoffSeconds.Length - 1);
        TimeSpan delay = TimeSpan.FromSeconds(BackoffSeconds[idx]);
        TimeSpan remaining = _window - elapsed;
        AttemptCount++;
        return delay <= remaining ? delay : remaining;
    }

    public string BannerText(string machineName) => Phase switch
    {
        ReconnectPhase.Reconnecting => $"Reconnecting to {machineName}… try {Math.Max(1, AttemptCount)}",
        ReconnectPhase.StoppedByUser => $"Disconnected from {machineName}.",
        ReconnectPhase.TimedOut => $"Could not reconnect to {machineName}.",
        _ => "",
    };
}
