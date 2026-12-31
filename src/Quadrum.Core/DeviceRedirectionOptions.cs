using System.Text.RegularExpressions;

namespace Quadrum.Core;

/// <summary>
/// Per-computer device redirection choices (Roda card 2562A).
/// Defaults: clipboard (not of VNC) and audio playback ON; microphone, camera, drives, printers, smart cards and USB OFF.
/// </summary>
public sealed class DeviceRedirectionOptions
{
    private static readonly Regex DriveInParensRegex = new(@"\(([A-Za-z]):\)", RegexOptions.CultureInvariant);

    public bool Clipboard { get; set; } = true;

    /// <summary>The same for a VNC session. On its own, and off, because VNC is not encrypted (card 4441B).</summary>
    public bool VncClipboard { get; set; }

    public bool AudioPlayback { get; set; } = true;
    public bool Microphone { get; set; }
    public bool Camera { get; set; }
    public bool Printers { get; set; }
    public bool SmartCards { get; set; }
    public bool Usb { get; set; }
    public List<string> Drives { get; set; } = [];

    /// <summary>For <c>--share</c>: names and drives such as <c>clipboard,sound,C:</c>, or <c>none</c>. Null when a name is unknown.</summary>
    public static DeviceRedirectionOptions? ParseShared(string? list)
    {
        var shared = new DeviceRedirectionOptions { Clipboard = false, AudioPlayback = false };
        string[] names = (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0) return null;
        foreach (string name in names)
        {
            switch (name.ToLowerInvariant())
            {
                case "none": break;
                case "clipboard": shared.Clipboard = true; break;
                case "sound": shared.AudioPlayback = true; break;
                case "microphone": shared.Microphone = true; break;
                case "camera": shared.Camera = true; break;
                case "printers": shared.Printers = true; break;
                case "smart-cards": shared.SmartCards = true; break;
                default:
                    if (name.Length != 2 || name[1] != ':' || NormalizeDriveLetter(name) is not { } letter) return null;
                    shared.Drives.Add($"{letter}:");
                    break;
            }
        }
        return shared;
    }

    /// <summary>The list that <see cref="ParseShared"/> reads.</summary>
    public string ToSharedList()
    {
        List<string> names = [];
        if (Clipboard) names.Add("clipboard");
        if (AudioPlayback) names.Add("sound");
        if (Microphone) names.Add("microphone");
        if (Camera) names.Add("camera");
        if (Printers) names.Add("printers");
        if (SmartCards) names.Add("smart-cards");
        names.AddRange(Drives);
        return names.Count > 0 ? string.Join(',', names) : "none";
    }

    /// <summary>
    /// Extracts a normalized uppercase drive letter (e.g. <c>'C'</c>) from inputs such as
    /// <c>"C"</c>, <c>"c:"</c>, <c>"C:\"</c>, or RDP's <c>"Local Disk (C:)"</c>. Returns <c>null</c> if invalid.
    /// </summary>
    public static char? NormalizeDriveLetter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.TrimEnd('\0').Trim(); // the RDP control ends its drive names with a NUL
        if (trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]))
            return char.ToUpperInvariant(trimmed[0]);

        if (trimmed.Length >= 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            if (trimmed.Length == 2 || (trimmed.Length == 3 && trimmed[2] is '\\' or '/'))
                return char.ToUpperInvariant(trimmed[0]);
            if (trimmed.Length > 2 && char.IsWhiteSpace(trimmed[2]))
                return char.ToUpperInvariant(trimmed[0]);
        }

        var match = DriveInParensRegex.Match(trimmed);
        if (match.Success)
            return char.ToUpperInvariant(match.Groups[1].Value[0]);

        return null;
    }

    /// <summary>
    /// Returns true when <paramref name="rdpDriveName"/> (as reported by <c>IMsRdpDrive.Name</c>)
    /// matches one of the per-computer <paramref name="selectedDrives"/> (card 2562A).
    /// </summary>
    public static bool MatchesDrive(string? rdpDriveName, IReadOnlyCollection<string>? selectedDrives)
    {
        if (selectedDrives == null || selectedDrives.Count == 0)
            return false;

        char? target = NormalizeDriveLetter(rdpDriveName);
        if (!target.HasValue)
            return false;

        foreach (string entry in selectedDrives)
        {
            char? wanted = NormalizeDriveLetter(entry);
            if (wanted.HasValue && wanted.Value == target.Value)
                return true;
        }
        return false;
    }
}
