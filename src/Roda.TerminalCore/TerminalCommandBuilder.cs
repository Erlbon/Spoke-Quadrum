// Licensed under the Apache License 2.0.
// Pure command-line builders for Spoke-Struo (interactive CLI/agent sessions)
// and Spoke-Quadrum (embedded SSH and WSL sessions over ConPTY).

namespace Roda.TerminalCore;

/// <summary>
/// Immutable launch specification for starting a local or remote ConPTY/POSIX PTY process.
/// Passwords are never included in command lines or environment variables (Roda card 1810C).
/// </summary>
public sealed record TerminalLaunchSpec(
    string DisplayName,
    string Executable,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>
/// Built-in launch presets for Spoke-Struo interactive CLI sessions.
/// </summary>
public enum StruoTerminalPreset
{
    ClaudeCode,
    AntigravityCli,
    PowerShell,
    CommandPrompt,
}

public static class TerminalCommandBuilder
{
    /// <summary>
    /// Builds a launch spec for a Spoke-Struo interactive CLI/agent session.
    /// Running Claude Code CLI inside a real ConPTY triggers its status-line script,
    /// keeping the 2751A quota file fresh while the session is open.
    /// </summary>
    public static TerminalLaunchSpec ForStruoPreset(
        StruoTerminalPreset preset,
        string? workingDirectory = null,
        Func<string, bool>? commandExists = null)
    {
        commandExists ??= CommandExistsOnPath;
        string? wd = NormalizeDirectory(workingDirectory);

        return preset switch
        {
            StruoTerminalPreset.ClaudeCode => new TerminalLaunchSpec(
                DisplayName: "Claude Code CLI",
                Executable: ResolveInteractiveTool("claude", commandExists),
                Arguments: Array.Empty<string>(),
                WorkingDirectory: wd),

            StruoTerminalPreset.AntigravityCli => new TerminalLaunchSpec(
                DisplayName: "Antigravity CLI (agy)",
                Executable: ResolveInteractiveTool("agy", commandExists),
                Arguments: Array.Empty<string>(),
                WorkingDirectory: wd),

            StruoTerminalPreset.PowerShell => new TerminalLaunchSpec(
                DisplayName: "PowerShell",
                Executable: commandExists("pwsh.exe") ? "pwsh.exe" : "powershell.exe",
                Arguments: new[] { "-NoLogo" },
                WorkingDirectory: wd),

            StruoTerminalPreset.CommandPrompt => new TerminalLaunchSpec(
                DisplayName: "Command Prompt",
                Executable: "cmd.exe",
                Arguments: Array.Empty<string>(),
                WorkingDirectory: wd),

            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null),
        };
    }

    /// <summary>
    /// Builds a launch spec for Windows' built-in OpenSSH client (<c>ssh.exe</c>) inside ConPTY.
    /// Reuses <c>~/.ssh/config</c>, OpenSSH agent, host-key verification, and optional
    /// <c>-J</c> jump host (Roda card 2567A). Never accepts or passes passwords (card 1810C).
    /// </summary>
    public static TerminalLaunchSpec ForSsh(
        string host,
        int port = 22,
        string? username = null,
        string? jumpHost = null,
        string? title = null,
        IReadOnlyList<string>? extraArgs = null)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("SSH host is required.", nameof(host));
        }

        string trimmedHost = host.Trim();
        var args = new List<string>();

        if (port > 0 && port != 22)
        {
            args.Add("-p");
            args.Add(port.ToString());
        }

        if (!string.IsNullOrWhiteSpace(jumpHost))
        {
            args.Add("-J");
            args.Add(jumpHost.Trim());
        }

        if (extraArgs is not null)
        {
            foreach (string arg in extraArgs)
            {
                if (!string.IsNullOrWhiteSpace(arg))
                {
                    args.Add(arg.Trim());
                }
            }
        }

        string target = string.IsNullOrWhiteSpace(username)
            ? trimmedHost
            : $"{username.Trim()}@{trimmedHost}";
        args.Add(target);

        string display = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : (port > 0 && port != 22 ? $"{target}:{port}" : target);

        return new TerminalLaunchSpec(
            DisplayName: display,
            Executable: "ssh.exe",
            Arguments: args);
    }

    /// <summary>
    /// Builds a launch spec for Windows Subsystem for Linux (<c>wsl.exe</c>) inside ConPTY.
    /// </summary>
    public static TerminalLaunchSpec ForWsl(
        string? distribution = null,
        string? username = null,
        string? workingDirectory = null,
        string? title = null)
    {
        var args = new List<string>();

        if (!string.IsNullOrWhiteSpace(distribution))
        {
            args.Add("-d");
            args.Add(distribution.Trim());
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            args.Add("-u");
            args.Add(username.Trim());
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            args.Add("--cd");
            args.Add(workingDirectory.Trim());
        }

        string display = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : (!string.IsNullOrWhiteSpace(distribution) ? $"WSL: {distribution.Trim()}" : "WSL");

        return new TerminalLaunchSpec(
            DisplayName: display,
            Executable: "wsl.exe",
            Arguments: args);
    }

    private static string ResolveInteractiveTool(string toolName, Func<string, bool> commandExists)
    {
        if (OperatingSystem.IsWindows())
        {
            if (commandExists(toolName + ".exe")) return toolName + ".exe";
            if (commandExists(toolName + ".cmd")) return toolName + ".cmd";
        }
        return toolName;
    }

    private static string? NormalizeDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        string trimmed = dir.Trim();
        return Directory.Exists(trimmed) ? trimmed : null;
    }

    public static bool CommandExistsOnPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        if (Path.IsPathRooted(command)) return File.Exists(command);

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return false;

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), command);
                if (File.Exists(candidate)) return true;
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }
        return false;
    }
}
