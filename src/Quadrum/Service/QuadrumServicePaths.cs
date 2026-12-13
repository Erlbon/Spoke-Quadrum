using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Quadrum.Core;
using Quadrum.Core.Protocol;

namespace Quadrum.Service;

/// <summary>
/// Paths, event names, and persisted host configuration for the Quadrum Session-0 Windows Service
/// (cards 2575D, 2911A, 2912A). Adapted from MIT-licensed OpenUU's <c>ServicePathsAndConfig.cs</c>
/// with all public relay/coordination config removed.
/// </summary>
public static class QuadrumServiceConstants
{
    public const string ServiceName = "QuadrumService";
    public const string ServiceDisplayName = "Spoke-Quadrum Remote Desktop Host";
    public const string ServiceDescription =
        "Provides LAN/Tailscale remote desktop and single-app streaming, lock screen unlock (Winlogon), and UAC secure desktop control for Spoke-Quadrum.";

    public const string HostStopEventName = @"Global\Quadrum.ServiceHost.Stop.v1";
    public const string TriggerSasEventName = @"Global\Quadrum.Service.TriggerSAS.v1";

    public static string ProgramDataDir
    {
        get
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData";
            return Path.Combine(baseDir, "Spoke-Quadrum");
        }
    }

    public static string ProgramDataLogDir => Path.Combine(ProgramDataDir, "Logs");
    public static string HostConfigPath => Path.Combine(ProgramDataDir, "host-config.json");
    public static string SupervisorLogPath => Path.Combine(ProgramDataLogDir, "service.log");

    public static void EnsureProgramDataDirectories()
    {
        Directory.CreateDirectory(ProgramDataDir);
        Directory.CreateDirectory(ProgramDataLogDir);

        try
        {
            var dirInfo = new DirectoryInfo(ProgramDataDir);
            var sec = dirInfo.GetAccessControl();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(sec);
        }
        catch
        {
            // Keep existing ACL when running without admin privilege.
        }
    }

    public static void AppendLog(string message)
    {
        try
        {
            Directory.CreateDirectory(ProgramDataLogDir);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [SVC] {message}{Environment.NewLine}";
            File.AppendAllText(SupervisorLogPath, line, Encoding.UTF8);
        }
        catch
        {
        }
    }
}

public sealed class QuadrumHostConfig
{
    public int HostPort { get; set; } = SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
    public string HostPin { get; set; } = "";
}

public static class QuadrumHostConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static QuadrumHostConfig LoadOrCreate(string path)
    {
        QuadrumHostConfig cfg = new();
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<QuadrumHostConfig>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded != null) cfg = loaded;
            }
        }
        catch
        {
        }

        bool dirty = false;
        if (string.IsNullOrWhiteSpace(cfg.HostPin))
        {
            cfg.HostPin = QuadrumTlsIdentity.GeneratePin(6);
            dirty = true;
        }
        if (cfg.HostPort is < 1 or > 65535)
        {
            cfg.HostPort = SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
            dirty = true;
        }

        if (dirty || !File.Exists(path))
            Save(path, cfg);

        return cfg;
    }

    public static void Save(string path, QuadrumHostConfig cfg)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, JsonOpts), Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
        }
    }
}
