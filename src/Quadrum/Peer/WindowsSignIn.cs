using System.Net;
using System.Net.Security;
using System.Security.Authentication.ExtendedProtection;
using System.Security.Claims;
using System.Security.Principal;
using Quadrum.Core.Protocol;

namespace Quadrum.Peer;

/// <summary>How the person wants in: with a Windows user of the other PC, or (no account) by asking the person there.</summary>
public sealed record SignInChoice(NetworkCredential? Account);

/// <summary>
/// Windows' own sign-in between two PCs. The password itself is never sent, and the proof counts only for the
/// certificate of this connection, so a computer in between cannot use it.
/// </summary>
internal static class WindowsSignIn
{
    private const string Administrators = "S-1-5-32-544";

    public static NegotiateAuthentication Prove(SslStream ssl, NetworkCredential account) => new(new NegotiateAuthenticationClientOptions
    {
        Package = "Negotiate",
        Credential = account,
        // No TargetName: Kerberos would need a service name in the domain, which a shared PC does not have
        Binding = CertificateOf(ssl),
    });

    /// <summary>Checks the proof. Returns the user's name, or null and what to tell the other side.</summary>
    public static async Task<(string? User, string? Error)> CheckAsync(
        SslStream ssl, string token, string hostName, Func<ControlMessage, Task> send, Func<Task<ControlMessage?>> read)
    {
        using var check = new NegotiateAuthentication(new NegotiateAuthenticationServerOptions
        {
            Package = "Negotiate",
            Binding = CertificateOf(ssl),
            Policy = new ExtendedProtectionPolicy(PolicyEnforcement.Always),
            RequiredImpersonationLevel = TokenImpersonationLevel.Identification,
        });
        string? reply = check.GetOutgoingBlob(token, out var status);
        while (status == NegotiateAuthenticationStatusCode.ContinueNeeded)
        {
            await send(new ControlMessage { Type = "auth_token", Token = reply }).ConfigureAwait(false);
            if (await read().ConfigureAwait(false) is not { Type: "auth_token", Token: { } next }) return (null, "The sign-in was cut off.");
            reply = check.GetOutgoingBlob(next, out status);
        }
        if (status != NegotiateAuthenticationStatusCode.Completed)
            return (null, $"The user name or password is not right for {hostName}.");

        var who = (WindowsIdentity)check.RemoteIdentity;
        string user = who.Name[(who.Name.LastIndexOf('\\') + 1)..];
        return MayControl(who) ? (user, null) : (null, $"{user} may not control {hostName}. Use the user who is signed in there, or an administrator.");
    }

    /// <summary>The user who runs this Quadrum, or an administrator. Others get no control over someone else's session.</summary>
    private static bool MayControl(WindowsIdentity who)
    {
        using var own = WindowsIdentity.GetCurrent();
        // Over the network Windows marks the group as "deny only" for a local administrator
        return who.User == own.User
            || who.Claims.Any(c => c.Type is ClaimTypes.GroupSid or ClaimTypes.DenyOnlySid && c.Value == Administrators);
    }

    private static ChannelBinding CertificateOf(SslStream ssl) => ssl.TransportContext.GetChannelBinding(ChannelBindingKind.Endpoint)
        ?? throw new InvalidOperationException("This connection has no certificate to bind the sign-in to.");
}
