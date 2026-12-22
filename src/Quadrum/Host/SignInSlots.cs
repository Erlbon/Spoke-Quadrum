using System.Net;

namespace Quadrum.Host;

/// <summary>
/// Limits connections that have not signed in yet, so a stranger cannot fill the host with idle ones.
/// The limit per address keeps one computer from using up the total.
/// </summary>
internal sealed class SignInSlots
{
    private const int MaxPerAddress = 8;
    private const int MaxTotal = 64;

    private readonly Dictionary<IPAddress, int> _perAddress = [];
    private int _total;

    /// <summary>Takes a slot until it is disposed, or returns null when none is free for this address.</summary>
    public IDisposable? TryTake(IPAddress address)
    {
        lock (_perAddress)
        {
            int used = _perAddress.GetValueOrDefault(address);
            if (used >= MaxPerAddress || _total >= MaxTotal) return null;
            _perAddress[address] = used + 1;
            _total++;
            return new Slot(this, address);
        }
    }

    private void Release(IPAddress address)
    {
        lock (_perAddress)
        {
            _total--;
            if (--_perAddress[address] == 0) _perAddress.Remove(address);
        }
    }

    private sealed class Slot(SignInSlots owner, IPAddress address) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(address);
        }
    }
}
