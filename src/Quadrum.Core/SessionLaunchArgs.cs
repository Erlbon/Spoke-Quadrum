using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quadrum.Core;

public enum SessionProtocol
{
    Vnc,
    Loopback,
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

/// <summary>
/// Session launch specification passed from Roda (or standalone CLI) to Quadrum.exe (card 2560A).
/// Passwords are never written to session files or command lines (1810C).
/// </summary>
public sealed class SessionLaunchOptions
{
    public string Protocol { get; set; } = "vnc";
    public string MachineId { get; set; } = "";
    public string Title { get; set; } = "Remote session";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5900;
    public string Theme { get; set; } = "metal-light";
    public bool FullScreen { get; set; }
    public string Scale { get; set; } = "fit";

    /// <summary>Single-app seamless remote window mode (card 2914A).</summary>
    public bool SingleApp { get; set; }

    /// <summary>Remote machine label shown in the single-app badge (card 2914A).</summary>
    public string? MachineBadge { get; set; }

    /// <summary>Per-app Windows AppUserModelID for independent window-bar buttons (2914A).</summary>
    public string? AppUserModelId { get; set; }

    /// <summary>Optional parent Roda PID so Quadrum can detect orphan/host metadata.</summary>
    public int ParentPid { get; set; }

    /// <summary>For loopback self-test mode: optional HWND (decimal or 0x hex) to capture; 0 = primary desktop.</summary>
    public long LoopbackHwnd { get; set; }

    [JsonIgnore]
    public SessionProtocol ParsedProtocol =>
        string.Equals(Protocol, "loopback", StringComparison.OrdinalIgnoreCase)
            ? SessionProtocol.Loopback
            : SessionProtocol.Vnc;

    [JsonIgnore]
    public ViewerTheme ParsedTheme =>
        string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase)
            ? ViewerTheme.Dark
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
        readFile ??= File.ReadAllText;
        var opts = new SessionLaunchOptions();
        bool sawProtocol = false;
        bool sawHost = false;
        string? sessionFile = null;
        bool deleteFile = false;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => (i + 1 < args.Length) ? args[++i] : null;

            switch (a.ToLowerInvariant())
            {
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
                    break;
                case "--title":
                    opts.Title = Next() ?? "";
                    break;
                case "--machine-id":
                    opts.MachineId = Next() ?? "";
                    break;
                case "--theme":
                    opts.Theme = Next() ?? "metal-light";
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

        if (!string.IsNullOrWhiteSpace(sessionFile))
        {
            try
            {
                string json = readFile(sessionFile);
                var fromFile = Deserialize(json);
                // Preserve any explicit CLI overrides on top of the session file
                if (!sawProtocol) opts.Protocol = fromFile.Protocol;
                if (!sawHost) opts.Host = fromFile.Host;
                if (opts.Port == 5900 && fromFile.Port is >= 1 and <= 65535) opts.Port = fromFile.Port;
                if (opts.Title == "Remote session" && !string.IsNullOrWhiteSpace(fromFile.Title)) opts.Title = fromFile.Title;
                if (string.IsNullOrWhiteSpace(opts.MachineId)) opts.MachineId = fromFile.MachineId;
                if (opts.Theme == "metal-light" && !string.IsNullOrWhiteSpace(fromFile.Theme)) opts.Theme = fromFile.Theme;
                if (!opts.FullScreen) opts.FullScreen = fromFile.FullScreen;
                if (opts.Scale == "fit" && !string.IsNullOrWhiteSpace(fromFile.Scale)) opts.Scale = fromFile.Scale;
                if (!opts.SingleApp) opts.SingleApp = fromFile.SingleApp;
                opts.MachineBadge ??= fromFile.MachineBadge;
                opts.AppUserModelId ??= fromFile.AppUserModelId;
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

        if (opts.ParsedProtocol == SessionProtocol.Vnc)
        {
            if (string.IsNullOrWhiteSpace(opts.Host))
                return (null, "A VNC session requires a host address.");
            if (opts.Port < 1 || opts.Port > 65535)
                return (null, "A VNC session requires a valid port (1..65535).");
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
