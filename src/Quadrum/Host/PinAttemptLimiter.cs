using System.Net;

namespace Quadrum.Host;

/// <summary>
/// Limits PIN guesses per remote address, so one computer's wrong guesses never lock out another.
/// Every fifth failure locks the address for 30 seconds, doubling each time up to 15 minutes.
/// </summary>
internal sealed class PinAttemptLimiter
{
    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset LastFailure;
        public DateTimeOffset LockedUntil;
    }

    private readonly Dictionary<IPAddress, Entry> _entries = [];

    /// <summary>Runs <paramref name="verify"/> unless the address is locked out. Returns null when it is.</summary>
    public bool? Check(IPAddress address, DateTimeOffset now, Func<bool> verify)
    {
        lock (_entries) // held while verifying, so parallel connections cannot slip past the limit
        {
            _entries.TryGetValue(address, out var entry);
            if (entry != null && now < entry.LockedUntil) return null;

            if (verify())
            {
                _entries.Remove(address);
                return true;
            }

            foreach (var old in _entries.Where(e => now - e.Value.LastFailure > TimeSpan.FromHours(1)).ToList())
                _entries.Remove(old.Key);

            if (!_entries.TryGetValue(address, out entry))
                _entries[address] = entry = new Entry();
            entry.LastFailure = now;
            entry.Failures++;
            if (entry.Failures % 5 == 0)
            {
                int doublings = Math.Min(entry.Failures / 5 - 1, 5);
                entry.LockedUntil = now.AddSeconds(Math.Min(30 << doublings, 900));
            }
            return false;
        }
    }
}
