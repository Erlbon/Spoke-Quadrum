using System.IO;
using System.Net;
using Quadrum.Core;
using Quadrum.Host;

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
        string cfgDir = !string.IsNullOrWhiteSpace(options.ConfigDir)
            ? options.ConfigDir.Trim()
            : QuadrumServiceConstants.ProgramDataDir;

        var cfg = QuadrumHostConfigStore.LoadOrCreate(Path.Combine(cfgDir, "host-config.json"));
        int port = options.Port is >= 1 and <= 65535 ? options.Port : cfg.HostPort;
        string pin = !string.IsNullOrWhiteSpace(options.HostPin) ? options.HostPin.Trim() : cfg.HostPin;

        using var stopEvent = QuadrumWindowsService.CreateSystemAdminAutoResetEvent(QuadrumServiceConstants.HostStopEventName)
                              ?? new EventWaitHandle(false, EventResetMode.AutoReset);

        using var host = new QuadrumHostServer(IPAddress.Any, port, pin, cfgDir)
        {
            OnRequestSas = () =>
            {
                try
                {
                    using var sasEv = EventWaitHandle.OpenExisting(QuadrumServiceConstants.TriggerSasEventName);
                    sasEv.Set();
                }
                catch
                {
                }
            },
            OnStatus = msg => QuadrumServiceConstants.AppendLog($"[HOST] {msg}"),
        };

        try
        {
            host.Start();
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
