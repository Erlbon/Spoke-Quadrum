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
