using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Quadrum.Host;

public sealed record SharingVisitor(int Id, string Name, string Address, DateTime Since, bool Controls);

/// <param name="HasWindow">False for the Windows service, which shows nothing.</param>
public sealed record SharingState(bool HasWindow, SharingVisitor[] Visitors);

/// <summary>
/// Tells other programs of the person at this PC who is connected, and does as they ask (card 4450B: Roda's Machines panel).
/// One question for each connection: "list", "show" (the window comes to the front) or "disconnect 7". Each gets the state as a line of JSON.
/// </summary>
public sealed partial class SharingPipe : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly HostAccess _access;
    private readonly Action? _show;
    private readonly CancellationTokenSource _cts = new();

    /// <summary>The sharing window and the service can both be there, each with a pipe of its own.</summary>
    public static string NameFor(bool service) => $"Spoke-Quadrum-sharing-{System.Diagnostics.Process.GetCurrentProcess().SessionId}{(service ? "-service" : "")}";

    private SharingPipe(NamedPipeServerStream pipe, HostAccess access, Action? show)
    {
        _pipe = pipe;
        _access = access;
        _show = show;
        _ = Task.Run(RunAsync);
    }

    /// <summary>Null when another Quadrum here has the pipe already.</summary>
    /// <param name="who">Who may ask, besides the user this program runs as.</param>
    public static SharingPipe? Open(string name, HostAccess access, Action? show, WellKnownSidType? who = null)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (who is { } group)
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(group, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        try
        {
            var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
            return new SharingPipe(pipe, access, show);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task RunAsync()
    {
        var question = new byte[64];
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await _pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                if (GetNamedPipeClientSessionId(_pipe.SafePipeHandle, out int session) && session == System.Diagnostics.Process.GetCurrentProcess().SessionId)
                {
                    using var patience = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    patience.CancelAfter(2000); // one that asks nothing must not keep the others waiting
                    int length = await _pipe.ReadAsync(question, patience.Token).ConfigureAwait(false);
                    await _pipe.WriteAsync(Answer(Encoding.ASCII.GetString(question, 0, length)), patience.Token).ConfigureAwait(false);
                    await _pipe.ReadAsync(question, patience.Token).ConfigureAwait(false); // until they have read it and hang up
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
            }
            try { _pipe.Disconnect(); }
            catch (InvalidOperationException) { } // they were gone already
        }
        _pipe.Dispose();
    }

    private byte[] Answer(string question)
    {
        if (question == "show") _show?.Invoke();
        else if (question.StartsWith("disconnect ", StringComparison.Ordinal)
            && int.TryParse(question["disconnect ".Length..], out int id)
            && Array.Find(_access.Visitors, v => v.Id == id) is { } visitor)
            _access.Disconnect(visitor);

        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new SharingState(_show != null,
            [.. _access.Visitors.Select(v => new SharingVisitor(v.Id, v.Name, v.Address, v.Since, v.CanControl))])) + "\n");
    }

    /// <summary>Null when nobody answers.</summary>
    public static SharingState? Ask(string name, string question)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
            pipe.Connect(300);
            pipe.Write(Encoding.ASCII.GetBytes(question));
            return JsonSerializer.Deserialize<SharingState>(new StreamReader(pipe).ReadLine() ?? "");
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Dispose() => _cts.Cancel();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out int session);
}
