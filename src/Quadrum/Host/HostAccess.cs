using System.Net;
using Quadrum.Core.Protocol;

namespace Quadrum.Host;

public enum VisitorAccess { Refused, Look, Control }

/// <summary>Someone who wants in. <paramref name="User"/> is the Windows user of this PC whose password they proved, or null.</summary>
/// <param name="GetsControl">What happens when nobody at this PC answers.</param>
public sealed record VisitorRequest(string Name, string Address, string? User, bool GetsControl)
{
    /// <summary>How long the person at this PC has to answer.</summary>
    public int Seconds => GetsControl ? 5 : 30;
}

/// <summary>Someone who is connected to this PC.</summary>
public sealed class HostVisitor(string name, string address, bool canControl, Func<ControlMessage, Task> send, Action letGoOfInput, Action end)
{
    private static int _lastId;
    private readonly object _gate = new();

    public int Id { get; } = Interlocked.Increment(ref _lastId);
    public string Name => name;
    public string Address => address;
    public DateTime Since { get; } = DateTime.Now;
    public bool CanControl { get; private set; } = canControl;

    /// <summary>Null when the other side does not share its clipboard. Someone who may only look gets nothing of it.</summary>
    internal ClipboardLane? Clipboard { get; init; }

    internal void TellClipboard(bool shared) => _ = send(new ControlMessage { Type = "clipboard", Clipboard = shared });

    /// <summary>Runs <paramref name="pass"/> only for someone who may control this PC.</summary>
    internal void PassInput(Action pass)
    {
        lock (_gate) // no key can go down after SetControl let go of the held ones
        {
            if (CanControl) pass();
        }
    }

    internal void SetControl(bool canControl)
    {
        lock (_gate)
        {
            CanControl = canControl;
            if (!canControl) letGoOfInput();
        }
        _ = send(new ControlMessage { Type = "access", ViewOnly = !canControl });
    }

    internal async Task EndAsync(string reason)
    {
        lock (_gate) CanControl = false;
        await Task.WhenAny(send(new ControlMessage { Type = "ended", Reason = reason }), Task.Delay(1000)).ConfigureAwait(false);
        end();
    }
}

/// <summary>Who may come in and who is in, for both the Quadrum viewer and the browser viewer (cards 4446B, 4447A, 4448B).</summary>
public sealed class HostAccess
{
    private const int MaxOpenQuestions = 3; // anyone on the network can make one open

    private readonly List<HostVisitor> _visitors = [];
    private readonly HashSet<string> _turnedAway = [];
    private readonly AttemptLimiter _failures = new();
    private int _openQuestions;

    /// <summary>Asks the person at this PC. Null for the service: nobody is asked, and the password is the only way in.</summary>
    public Func<VisitorRequest, CancellationToken, Task<VisitorAccess>>? Ask { get; set; }

    public Action? OnChanged { get; set; }

    public HostVisitor[] Visitors
    {
        get { lock (_visitors) return [.. _visitors]; }
    }

    internal bool IsLockedOut(IPAddress address) => _failures.IsLockedOut(address, DateTimeOffset.UtcNow);

    internal void CountWrongPassword(IPAddress address) => _failures.Failed(address, DateTimeOffset.UtcNow);

    /// <param name="user">The Windows user of this PC whose password they proved, or null.</param>
    /// <param name="tellToWait">Tells the other side what it waits for.</param>
    /// <param name="otherSideActs">Ends when the other side goes away before there is an answer.</param>
    internal async Task<VisitorAccess> AdmitAsync(
        string name, IPAddress address, string? user, Func<VisitorRequest, Task> tellToWait, Task otherSideActs, CancellationToken ct)
    {
        if (Ask is not { } ask) return user != null ? VisitorAccess.Control : VisitorAccess.Refused;
        bool turnedAway;
        lock (_turnedAway) turnedAway = _turnedAway.Contains(address.ToString());
        var request = new VisitorRequest(name, address.ToString(), user, GetsControl: user != null && !turnedAway);
        try
        {
            if (Interlocked.Increment(ref _openQuestions) > MaxOpenQuestions) return VisitorAccess.Refused;
            await tellToWait(request).ConfigureAwait(false);
            using var askCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var asked = ask(request, askCts.Token);
            var answer = VisitorAccess.Refused;
            if (await Task.WhenAny(asked, otherSideActs).ConfigureAwait(false) == asked)
            {
                answer = await asked.ConfigureAwait(false);
                if (answer != VisitorAccess.Refused) LetBack(request.Address);
                else if (request.GetsControl) TurnAway(request.Address); // somebody pressed Refuse: no answer gives control
            }
            else askCts.Cancel();

            if (answer == VisitorAccess.Refused) _failures.Failed(address, DateTimeOffset.UtcNow);
            else _failures.Forget(address);
            return answer;
        }
        finally
        {
            Interlocked.Decrement(ref _openQuestions);
        }
    }

    /// <summary>From now on, somebody here has to press a button to let this address in, also with the right password.</summary>
    private void TurnAway(string address)
    {
        lock (_turnedAway) _turnedAway.Add(address);
    }

    private void LetBack(string address)
    {
        lock (_turnedAway) _turnedAway.Remove(address);
    }

    internal void Enter(HostVisitor visitor)
    {
        lock (_visitors) _visitors.Add(visitor);
        OnChanged?.Invoke();
    }

    internal void Leave(HostVisitor visitor)
    {
        bool left;
        lock (_visitors) left = _visitors.Remove(visitor);
        if (left) OnChanged?.Invoke();
    }

    public void SetControl(HostVisitor visitor, bool canControl)
    {
        visitor.SetControl(canControl);
        OnChanged?.Invoke();
    }

    /// <summary>Ends it for one person, who has to be let in again to come back. The others stay.</summary>
    public void Disconnect(HostVisitor visitor)
    {
        TurnAway(visitor.Address);
        _ = visitor.EndAsync("The person at the other computer ended your connection. To come back, they have to let you in again.");
        Leave(visitor);
    }

    /// <summary>The name the other computer gives itself: only what a computer name can have, so it cannot pose as other text.</summary>
    internal static string CleanName(string? name)
    {
        string clean = new((name ?? "").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').Take(40).ToArray());
        return clean.Length > 0 ? clean : "Someone";
    }
}
