using System.IO;
using System.Security.AccessControl;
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

    // The id is new each time the service starts: another user could create an event with a known name first and control it.
    public static string HostStopEventName(string id) => $@"Global\Quadrum.ServiceHost.Stop.{id}";
    public static string TriggerSasEventName(string id) => $@"Global\Quadrum.Service.TriggerSAS.{id}";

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
    public static string PreviousSasPolicyPath => Path.Combine(ProgramDataDir, "sas-policy-before.txt");
    public static string SupervisorLogPath => Path.Combine(ProgramDataLogDir, "service.log");

    /// <summary>
    /// Creates the data folder for SYSTEM and administrators only. A folder that anyone else owns or put something in
    /// is set aside under another name, because its PIN and key may be known to them.
    /// </summary>
    public static void EnsureProgramDataDirectories()
    {
        var dir = new DirectoryInfo(ProgramDataDir);
        if (dir.Exists && !IsProgramDataPrivate())
            Directory.Move(dir.FullName, $"{dir.FullName}.untrusted-{DateTime.UtcNow:yyyyMMddHHmmssfff}");

        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", AccessControlSections.Owner | AccessControlSections.Access);
        security.CreateDirectory(ProgramDataDir);
        if (!IsProgramDataPrivate())
            throw new InvalidOperationException("another user created the folder at the same moment.");
        Directory.CreateDirectory(ProgramDataLogDir);
    }

    internal static bool IsProgramDataPrivate() => ServiceFolderSecurity.IsPrivateTo(
        new DirectoryInfo(ProgramDataDir), ServiceFolderSecurity.System, ServiceFolderSecurity.Administrators);

    public static void AppendLog(string message)
    {
        try
        {
            if (!IsProgramDataPrivate()) return;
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
        bool mayWrite = true;
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<QuadrumHostConfig>(File.ReadAllText(path, Encoding.UTF8));
                if (loaded != null) cfg = loaded;
            }
        }
        catch (JsonException ex)
        {
            // Keep the damaged file: the PIN and port that the user chose are still in it.
            string kept = path + ".bad";
            try
            {
                File.Move(path, kept, overwrite: true);
                QuadrumServiceConstants.AppendLog($"host-config.json is damaged ({ex.Message}). It is kept as {kept}. A new file has a new PIN and the usual port.");
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                mayWrite = false;
                QuadrumServiceConstants.AppendLog($"host-config.json is damaged ({ex.Message}) and was left as it is. This run uses a new PIN and the usual port.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            mayWrite = false;
            QuadrumServiceConstants.AppendLog($"host-config.json could not be read ({ex.Message}) and was left as it is. This run uses a new PIN and the usual port.");
        }

        bool dirty = false;
        bool isOldSixDigitPin = cfg.HostPin?.Length == 6 && cfg.HostPin.All(char.IsAsciiDigit);
        if (string.IsNullOrWhiteSpace(cfg.HostPin) || isOldSixDigitPin)
        {
            cfg.HostPin = QuadrumTlsIdentity.GeneratePin();
            dirty = true;
        }
        if (cfg.HostPort is < 1 or > 65535)
        {
            cfg.HostPort = SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
            dirty = true;
        }

        if (mayWrite && (dirty || !File.Exists(path)))
            Save(path, cfg);

        return cfg;
    }

    /// <summary>Saves the port and keeps the PIN. Returns true if the port changed.</summary>
    /// <exception cref="IOException">The file could not be read or written. An existing file is then left as it is.</exception>
    public static bool SetPort(string path, int port)
    {
        // LoadOrCreate goes on with a new PIN when it cannot read the file. That PIN must not replace the user's.
        if (File.Exists(path)) File.ReadAllText(path);
        var cfg = LoadOrCreate(path);
        if (cfg.HostPort == port) return false;
        cfg.HostPort = port;
        Save(path, cfg);
        if (LoadOrCreate(path).HostPort != port) throw new IOException("the file could not be written.");
        return true;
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
