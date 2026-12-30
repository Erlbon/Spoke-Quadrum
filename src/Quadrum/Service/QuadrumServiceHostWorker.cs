using System.IO;
using System.Net;
using System.Security.Principal;
using Quadrum.Core;
using Quadrum.Host;
using Quadrum.Win32;

namespace Quadrum.Service;

/// <summary>
/// Headless Session-1 worker launched by <see cref="QuadrumWindowsService"/> with a duplicated
/// <c>NT AUTHORITY\SYSTEM</c> token on <c>winsta0\default</c> (cards 2575D, 2911A, 2912A).
/// Hosts <see cref="QuadrumHostServer"/> on LAN/Tailscale and signals Session 0 for Software SAS (<c>Ctrl+Alt+Del</c>).
/// </summary>
public static class QuadrumServiceHostWorker
{
    public static int Run(SessionLaunchOptions options)
    {
        WindowsClipboard.OpenToSignedInUser();
        string cfgDir = !string.IsNullOrWhiteSpace(options.ConfigDir)
            ? options.ConfigDir.Trim()
            : QuadrumServiceConstants.ProgramDataDir;

        var cfg = QuadrumHostConfigStore.LoadOrCreate(Path.Combine(cfgDir, "host-config.json"));
        int port = options.Port is >= 1 and <= 65535 ? options.Port : cfg.HostPort;

        using var host = new QuadrumHostServer(IPAddress.Any, port, cfgDir)
        {
            OnRequestSas = () =>
            {
                try
                {
                    using var sasEv = EventWaitHandle.OpenExisting(QuadrumServiceConstants.TriggerSasEventName(options.ServiceEventId));
                    sasEv.Set();
                }
                catch
                {
                }
            },
            OnStatus = msg => QuadrumServiceConstants.AppendLog($"[HOST] {msg}"),
            SharesClipboard = true,
        };
        using var clipboard = new WindowsClipboard(() => host.SomeoneTakesClipboard, host.SendClipboard);
        host.OnClipboard = clipboard.Put;

        try
        {
            using var stopEvent = EventWaitHandle.OpenExisting(QuadrumServiceConstants.HostStopEventName(options.ServiceEventId));
            host.Start();
            using var pipe = SharingPipe.Open(SharingPipe.NameFor(service: true), host.Access, show: null, WellKnownSidType.InteractiveSid);
            QuadrumServiceConstants.AppendLog(
                $"Service host started on TCP {host.BoundPort}; TLS SHA-256={host.CertFingerprint}");
            stopEvent.WaitOne();
            QuadrumServiceConstants.AppendLog("Service host stop signal received; shutting down.");
            return 0;
        }
        catch (Exception ex)
        {
            QuadrumServiceConstants.AppendLog($"Service host crashed: {ex}");
            return 1;
        }
    }
}
