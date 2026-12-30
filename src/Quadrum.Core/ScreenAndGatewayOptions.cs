using System.Text.Json.Serialization;

namespace Quadrum.Core;

public enum ScreenSelectionMode
{
    ThisScreen,
    AllScreens,
    SelectedScreens,
}

public readonly record struct MonitorRect(int Index, int Left, int Top, int Width, int Height, bool IsPrimary, int Number = 0)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>
/// Per-computer screen selection (card 2563A):
/// "this" (default), "all", or "selected" with specific 0-based monitor indices.
/// </summary>
public sealed class ScreenSelectionOptions
{
    public string Mode { get; set; } = "this";
    public List<int> MonitorIndices { get; set; } = [];

    [JsonIgnore]
    public ScreenSelectionMode ParsedMode => Mode?.Trim().ToLowerInvariant() switch
    {
        "all" => ScreenSelectionMode.AllScreens,
        "selected" => ScreenSelectionMode.SelectedScreens,
        _ => ScreenSelectionMode.ThisScreen,
    };

    /// <summary>
    /// Computes the combined bounding rectangle for fullscreen display across the chosen monitors.
    /// Returns null when staying on the current monitor (<see cref="ScreenSelectionMode.ThisScreen"/>).
    /// </summary>
    public static MonitorRect? ComputeSpanBounds(
        IReadOnlyList<MonitorRect> monitors,
        ScreenSelectionOptions? selection)
    {
        if (monitors == null || monitors.Count == 0 || selection == null)
            return null;

        List<MonitorRect> chosen;
        switch (selection.ParsedMode)
        {
            case ScreenSelectionMode.AllScreens:
                chosen = [.. monitors];
                break;
            case ScreenSelectionMode.SelectedScreens:
                var wanted = new HashSet<int>(selection.MonitorIndices ?? []);
                chosen = monitors.Where(m => wanted.Contains(m.Index)).ToList();
                if (chosen.Count == 0) return null;
                break;
            default:
                return null;
        }

        int left = chosen.Min(m => m.Left);
        int top = chosen.Min(m => m.Top);
        int right = chosen.Max(m => m.Right);
        int bottom = chosen.Max(m => m.Bottom);
        return new MonitorRect(chosen[0].Index, left, top, right - left, bottom - top, chosen.Any(m => m.IsPrimary));
    }

    public string FormatSelectedMonitorsCsv() =>
        string.Join(",", (MonitorIndices ?? []).Where(i => i >= 0).Distinct().OrderBy(i => i));
}

/// <summary>
/// Saved gateway details passed to Quadrum.exe for an RDP session (card 2567A).
/// Never holds a password (1810C).
/// </summary>
public sealed class GatewayOptions
{
    /// <summary>"rdg" for RD Gateway, or "ssh-jump" for an SSH jump host.</summary>
    public string Kind { get; set; } = "rdg";
    public string Host { get; set; } = "";
    public string? User { get; set; }

    [JsonIgnore]
    public bool IsRdGateway =>
        string.Equals(Kind, "rdg", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Host);
}
