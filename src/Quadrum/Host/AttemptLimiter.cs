using System.Net;

namespace Quadrum.Host;

/// <summary>
/// Limits wrong passwords, and questions to the person at this PC, per remote address, so one computer never locks out another.
/// Every fifth failure locks the address for 30 seconds, doubling each time up to 15 minutes.
/// </summary>
internal sealed class AttemptLimiter
{
    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset LastFailure;
        public DateTimeOffset LockedUntil;
    }

    private readonly Dictionary<IPAddress, Entry> _entries = [];

    public bool IsLockedOut(IPAddress address, DateTimeOffset now)
    {
        lock (_entries) return _entries.TryGetValue(address, out var entry) && now < entry.LockedUntil;
    }

    public void Forget(IPAddress address)
    {
        lock (_entries) _entries.Remove(address);
    }

    public void Failed(IPAddress address, DateTimeOffset now)
    {
        lock (_entries)
        {
            foreach (var old in _entries.Where(e => now - e.Value.LastFailure > TimeSpan.FromHours(1)).ToList())
                _entries.Remove(old.Key);

            if (!_entries.TryGetValue(address, out var entry))
                _entries[address] = entry = new Entry();
            entry.LastFailure = now;
            entry.Failures++;
            if (entry.Failures % 5 == 0)
            {
                int doublings = Math.Min(entry.Failures / 5 - 1, 5);
                entry.LockedUntil = now.AddSeconds(Math.Min(30 << doublings, 900));
            }
        }
    }
}
