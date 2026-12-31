using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quadrum.Core;

public enum SessionProtocol
{
    Vnc,
    Rdp,
    Quadrum,
    Loopback,
    Ssh,
    Wsl,
}

public enum ViewerTheme
{
    MetalLight,
    Dark,
}

public enum ViewerScaleMode
{
    Fit,
    Actual,
}

public enum QuadrumRunMode
{
    Viewer,
    Host,
    Service,
    ServiceHost,
    InstallService,
    UninstallService,
    StartService,
    StopService,
    Start,
}

/// <summary>
/// Session launch specification passed from Roda (or standalone CLI) to Quadrum.exe (card 2560A).
/// Passwords are never written to session files or command lines (1810C).
/// </summary>
public sealed class SessionLaunchOptions
{
    public QuadrumRunMode RunMode { get; set; } = QuadrumRunMode.Viewer;
    public string Protocol { get; set; } = "vnc";
    public string MachineId { get; set; } = "";
    public string Title { get; set; } = "Remote session";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5900;
    public string? Username { get; set; }
    public string? Theme { get; set; }
    public bool FullScreen { get; set; }
    public string Scale { get; set; } = "fit";

    /// <summary>Single-app seamless remote window mode (card 2914A).</summary>
    public bool SingleApp { get; set; }

    /// <summary>Remote machine label shown in the single-app badge (card 2914A).</summary>
    public string? MachineBadge { get; set; }

    /// <summary>Per-app Windows AppUserModelID for independent window-bar buttons (2914A).</summary>
    public string? AppUserModelId { get; set; }

    /// <summary>Target remote window handle for Quadrum single-app streaming; 0 = full desktop.</summary>
    public uint RemoteWindowId { get; set; }

    /// <summary>Per-computer device redirection choices (card 2562A).</summary>
    public DeviceRedirectionOptions Devices { get; set; } = new();

    /// <summary>Per-computer screen selection (card 2563A).</summary>
    public ScreenSelectionOptions Screens { get; set; } = new();

    /// <summary>Optional RD Gateway configuration (card 2567A; never holds passwords).</summary>
    public GatewayOptions? Gateway { get; set; }

    /// <summary>Optional LAN/Tailscale browser viewer HTTPS+WebSocket port for host mode (0 = disabled, card 2912A).</summary>
    public int WebPort { get; set; }

    /// <summary>Optional config directory override (for Host/TrustedHostStore, card 2771B).</summary>
    public string? ConfigDir { get; set; }

    /// <summary>The folder for trusted computers and the host certificate when running as the signed-in user. The windows set the one in Roda's folder first.</summary>
    public string ResolveConfigDir() => !string.IsNullOrWhiteSpace(ConfigDir)
        ? ConfigDir.Trim()
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spoke-Quadrum");

    /// <summary>Names the events the service and its session host signal each other with.</summary>
    [JsonIgnore]
    public string ServiceEventId { get; set; } = "";

    /// <summary>Optional parent Roda PID so Quadrum can detect orphan/host metadata.</summary>
    public int ParentPid { get; set; }

    /// <summary>Optional SSH ProxyJump host (-J, card 2567A; never holds passwords, 1810C).</summary>
    public string? SshJumpHost { get; set; }

    /// <summary>Optional WSL distribution name for --protocol wsl (-d).</summary>
    public string? WslDistro { get; set; }

    /// <summary>Optional initial working directory for WSL/terminal sessions.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>For loopback self-test mode: optional HWND (decimal or 0x hex) to capture; 0 = primary desktop.</summary>
    public long LoopbackHwnd { get; set; }

    [JsonIgnore]
    public SessionProtocol ParsedProtocol => Protocol?.Trim().ToLowerInvariant() switch
    {
        "rdp" => SessionProtocol.Rdp,
        "quadrum" => SessionProtocol.Quadrum,
        "loopback" => SessionProtocol.Loopback,
        "ssh" => SessionProtocol.Ssh,
        "wsl" => SessionProtocol.Wsl,
        _ => SessionProtocol.Vnc,
    };

    /// <summary>Null when nobody named a theme: then Roda's settings decide, or Windows.</summary>
    [JsonIgnore]
    public ViewerTheme? ParsedTheme =>
        string.IsNullOrWhiteSpace(Theme) ? null
            : string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase) ? ViewerTheme.Dark
            : ViewerTheme.MetalLight;

    [JsonIgnore]
    public ViewerScaleMode ParsedScale =>
        string.Equals(Scale, "actual", StringComparison.OrdinalIgnoreCase)
            ? ViewerScaleMode.Actual
            : ViewerScaleMode.Fit;

    [JsonIgnore]
    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(Title) ? $"{Host}:{Port}" : Title.Trim();

    [JsonIgnore]
    public string EffectiveAppUserModelId =>
        !string.IsNullOrWhiteSpace(AppUserModelId)
            ? AppUserModelId.Trim()
            : !string.IsNullOrWhiteSpace(MachineId)
                ? $"Roda.Quadrum.{SanitizeId(MachineId)}"
                : $"Roda.Quadrum.{SanitizeId(Host)}_{Port}";

    public static int DefaultPortFor(SessionProtocol protocol) => protocol switch
    {
        SessionProtocol.Rdp => 3389,
        SessionProtocol.Quadrum => 39481,
        SessionProtocol.Ssh => 22,
        SessionProtocol.Wsl => 0,
        _ => 5900,
    };

    private static string SanitizeId(string raw)
    {
        var chars = raw.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_').ToArray();
        return chars.Length > 0 ? new string(chars) : "Session";
    }
}

public static class SessionLaunchParser
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static string Serialize(SessionLaunchOptions options) =>
        JsonSerializer.Serialize(options, JsonOpts);

    public static SessionLaunchOptions Deserialize(string json) =>
        JsonSerializer.Deserialize<SessionLaunchOptions>(json, JsonOpts) ?? new SessionLaunchOptions();

    /// <summary>
    /// Parses CLI flags and optional <c>--session-file</c> JSON (deleted automatically only if <c>--delete-session-file</c> is set).
    /// Returns null with an error message when required fields are missing or invalid.
    /// </summary>
    public static (SessionLaunchOptions? Options, string? Error) Parse(string[] args, Func<string, string>? readFile = null)
    {
        if (args.Length == 0) return (new SessionLaunchOptions { RunMode = QuadrumRunMode.Start }, null);

        readFile ??= File.ReadAllText;
        var opts = new SessionLaunchOptions();
        bool sawProtocol = false;
        bool sawHost = false;
        bool sawPort = false;
        bool sawShare = false;
        string? sessionFile = null;
        bool deleteFile = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => (i + 1 < args.Length) ? args[++i] : null;

            switch (a.ToLowerInvariant())
            {
                case "--host-mode":
                    opts.RunMode = QuadrumRunMode.Host;
                    break;
                case "--service":
                    opts.RunMode = QuadrumRunMode.Service;
                    break;
                case "--service-host":
                    opts.RunMode = QuadrumRunMode.ServiceHost;
                    break;
                case "--service-events":
                    opts.ServiceEventId = Next() ?? "";
                    break;
                case "--install-service":
                    opts.RunMode = QuadrumRunMode.InstallService;
                    break;
                case "--uninstall-service":
                    opts.RunMode = QuadrumRunMode.UninstallService;
                    break;
                case "--start-service":
                    opts.RunMode = QuadrumRunMode.StartService;
                    break;
                case "--stop-service":
                    opts.RunMode = QuadrumRunMode.StopService;
                    break;
                case "--session-file":
                    sessionFile = Next();
                    if (string.IsNullOrWhiteSpace(sessionFile))
                        return (null, "Missing path after --session-file.");
                    break;
                case "--delete-session-file":
                    deleteFile = true;
                    break;
                case "--protocol":
                    opts.Protocol = Next() ?? "";
                    sawProtocol = true;
                    break;
                case "--host":
                    opts.Host = Next() ?? "";
                    sawHost = true;
                    break;
                case "--port":
                    if (!int.TryParse(Next(), out int port) || port < 1 || port > 65535)
                        return (null, "Invalid --port value (must be 1..65535).");
                    opts.Port = port;
                    sawPort = true;
                    break;
                case "--user":
                case "--username":
                    opts.Username = Next();
                    break;
                case "--title":
                    opts.Title = Next() ?? "";
                    break;
                case "--machine-id":
                    opts.MachineId = Next() ?? "";
                    break;
                case "--theme":
                    opts.Theme = Next();
                    break;
                case "--scale":
                    opts.Scale = Next() ?? "fit";
                    break;
                case "--fullscreen":
                    opts.FullScreen = true;
                    break;
                case "--single-app":
                    opts.SingleApp = true;
                    break;
                case "--machine-badge":
                    opts.MachineBadge = Next();
                    break;
                case "--aumid":
                    opts.AppUserModelId = Next();
                    break;
                case "--window-id":
                    if (!uint.TryParse(Next(), out uint wid))
                        return (null, "Invalid --window-id value.");
                    opts.RemoteWindowId = wid;
                    break;
                case "--config-dir":
                    opts.ConfigDir = Next();
                    break;
                case "--web-port":
                    if (!int.TryParse(Next(), out int webPort) || webPort < 1 || webPort > 65535)
                        return (null, "Invalid --web-port value (must be 1..65535).");
                    opts.WebPort = webPort;
                    break;
                case "--screens":
                    string screensVal = (Next() ?? "this").Trim().ToLowerInvariant();
                    if (screensVal is "this" or "all")
                    {
                        opts.Screens = new ScreenSelectionOptions { Mode = screensVal };
                    }
                    else
                    {
                        var indices = new List<int>();
                        foreach (string tok in screensVal.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!int.TryParse(tok, out int idx) || idx < 0)
                                return (null, "Invalid --screens value (expected 'this', 'all', or comma-separated indices like '0,1').");
                            indices.Add(idx);
                        }
                        opts.Screens = new ScreenSelectionOptions { Mode = "selected", MonitorIndices = indices };
                    }
                    break;
                case "--share":
                    if (DeviceRedirectionOptions.ParseShared(Next()) is not { } shared)
                        return (null, "Invalid --share value (expected 'none', or names such as 'clipboard,sound,microphone,camera,printers,smart-cards,C:').");
                    opts.Devices = shared;
                    sawShare = true;
                    break;
                case "--rd-gateway":
                    string? gwHost = Next();
                    if (!string.IsNullOrWhiteSpace(gwHost))
                    {
                        opts.Gateway ??= new GatewayOptions { Kind = "rdg" };
                        opts.Gateway.Kind = "rdg";
                        opts.Gateway.Host = gwHost.Trim();
                    }
                    break;
                case "--rd-gateway-user":
                    string? gwUser = Next();
                    if (!string.IsNullOrWhiteSpace(gwUser))
                    {
                        opts.Gateway ??= new GatewayOptions { Kind = "rdg" };
                        opts.Gateway.User = gwUser.Trim();
                    }
                    break;
                case "--ssh-jump":
                case "--jump-host":
                    opts.SshJumpHost = Next();
                    break;
                case "--wsl-distro":
                case "--distro":
                    opts.WslDistro = Next();
                    break;
                case "--workdir":
                case "--cwd":
                    opts.WorkingDirectory = Next();
                    break;
                case "--parent-pid":
                    if (int.TryParse(Next(), out int ppid) && ppid > 0)
                        opts.ParentPid = ppid;
                    break;
                case "--hwnd":
                    string? rawHwnd = Next();
                    if (!TryParseHandle(rawHwnd, out long hwnd))
                        return (null, "Invalid --hwnd value.");
                    opts.LoopbackHwnd = hwnd;
                    break;
            }
        }

        if (opts.RunMode != QuadrumRunMode.Viewer)
        {
            // The service's host takes its port from HostPort in host-config.json, unless --port is given.
            // For the installation, 0 means that the port in that file stays as it is.
            if (!sawPort)
                opts.Port = opts.RunMode is QuadrumRunMode.ServiceHost or QuadrumRunMode.InstallService ? 0 : SessionLaunchOptions.DefaultPortFor(SessionProtocol.Quadrum);
            return (opts, null);
        }

        if (!string.IsNullOrWhiteSpace(sessionFile))
        {
            try
            {
                string json = readFile(sessionFile);
                var fromFile = Deserialize(json);
                if (!sawProtocol) opts.Protocol = fromFile.Protocol;
                if (!sawHost) opts.Host = fromFile.Host;
                if (!sawPort && fromFile.Port is >= 1 and <= 65535)
                {
                    opts.Port = fromFile.Port;
                    sawPort = true;
                }
                opts.Username ??= fromFile.Username;
                if (opts.Title == "Remote session" && !string.IsNullOrWhiteSpace(fromFile.Title)) opts.Title = fromFile.Title;
                if (string.IsNullOrWhiteSpace(opts.MachineId)) opts.MachineId = fromFile.MachineId;
                opts.Theme ??= fromFile.Theme;
                if (!opts.FullScreen) opts.FullScreen = fromFile.FullScreen;
                if (opts.Scale == "fit" && !string.IsNullOrWhiteSpace(fromFile.Scale)) opts.Scale = fromFile.Scale;
                if (!opts.SingleApp) opts.SingleApp = fromFile.SingleApp;
                opts.MachineBadge ??= fromFile.MachineBadge;
                opts.AppUserModelId ??= fromFile.AppUserModelId;
                if (opts.RemoteWindowId == 0) opts.RemoteWindowId = fromFile.RemoteWindowId;
                if (!sawShare && fromFile.Devices != null) opts.Devices = fromFile.Devices;
                if (fromFile.Screens != null) opts.Screens = fromFile.Screens;
                opts.Gateway ??= fromFile.Gateway;
                if (opts.WebPort == 0 && fromFile.WebPort is >= 1 and <= 65535) opts.WebPort = fromFile.WebPort;
                opts.ConfigDir ??= fromFile.ConfigDir;
                opts.SshJumpHost ??= fromFile.SshJumpHost;
                opts.WslDistro ??= fromFile.WslDistro;
                opts.WorkingDirectory ??= fromFile.WorkingDirectory;
                if (opts.ParentPid == 0) opts.ParentPid = fromFile.ParentPid;
                if (opts.LoopbackHwnd == 0) opts.LoopbackHwnd = fromFile.LoopbackHwnd;
            }
            catch (Exception ex)
            {
                return (null, $"Could not read session file: {ex.Message}");
            }
            finally
            {
                if (deleteFile)
                {
                    try { File.Delete(sessionFile); } catch { }
                }
            }
        }

        if (!sawPort)
            opts.Port = SessionLaunchOptions.DefaultPortFor(opts.ParsedProtocol);

        if (opts.ParsedProtocol is SessionProtocol.Vnc or SessionProtocol.Rdp or SessionProtocol.Quadrum or SessionProtocol.Ssh)
        {
            if (string.IsNullOrWhiteSpace(opts.Host))
                return (null, $"A {opts.ParsedProtocol} session requires a host address.");
            if (opts.Port < 1 || opts.Port > 65535)
                return (null, $"A {opts.ParsedProtocol} session requires a valid port (1..65535).");
        }

        return (opts, null);
    }

    private static bool TryParseHandle(string? raw, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(raw[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        return long.TryParse(raw, out value);
    }
}
