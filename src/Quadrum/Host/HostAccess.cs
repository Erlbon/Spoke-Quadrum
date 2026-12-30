using Quadrum.Core.Protocol;

namespace Quadrum.Host;

public enum VisitorAccess { Refused, Look, Control }

/// <summary>Someone who is connected to this PC.</summary>
public sealed class HostVisitor(string name, string address, bool canControl, Func<ControlMessage, Task> send, Action letGoOfInput, Action end)
{
    private readonly object _gate = new();

    public string Name => name;
    public string Address => address;
    public DateTime Since { get; } = DateTime.Now;
    public bool CanControl { get; private set; } = canControl;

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
public sealed class HostAccess(string? pin = null)
{
    private readonly List<HostVisitor> _visitors = [];

    public string Pin { get; private set; } = string.IsNullOrWhiteSpace(pin) ? QuadrumTlsIdentity.GeneratePin() : pin.Trim();

    /// <summary>Asks the person at this PC, with the name and the address. Null: the PIN is enough, and gives control.</summary>
    public Func<string, string, CancellationToken, Task<VisitorAccess>>? Ask { get; set; }

    public Action? OnChanged { get; set; }

    public HostVisitor[] Visitors
    {
        get { lock (_visitors) return [.. _visitors]; }
    }

    /// <param name="otherSideActs">Ends when the other side goes away before there is an answer.</param>
    internal async Task<VisitorAccess> AdmitAsync(string name, string address, Func<Task> tellToWait, Task otherSideActs, CancellationToken ct)
    {
        if (Ask is not { } ask) return VisitorAccess.Control;
        await tellToWait().ConfigureAwait(false);
        using var askCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var answer = ask(name, address, askCts.Token);
        if (await Task.WhenAny(answer, otherSideActs).ConfigureAwait(false) == answer) return await answer.ConfigureAwait(false);
        askCts.Cancel();
        return VisitorAccess.Refused;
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

    /// <summary>Ends it for one person, who needs the new PIN to come back. The others stay.</summary>
    public void Disconnect(HostVisitor visitor)
    {
        Pin = QuadrumTlsIdentity.GeneratePin();
        _ = visitor.EndAsync("The person at the other computer ended your connection. To come back, you need a new PIN.");
        Leave(visitor);
    }

    /// <summary>The name the other computer gives itself: only what a computer name can have, so it cannot pose as other text.</summary>
    internal static string CleanName(string? name)
    {
        string clean = new((name ?? "").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').Take(40).ToArray());
        return clean.Length > 0 ? clean : "Someone";
    }
}
