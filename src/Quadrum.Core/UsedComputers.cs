using System.Text.Json;

namespace Quadrum.Core;

/// <param name="Shared">What a Remote Desktop computer gets from this PC, as for <c>--share</c>. Null for the usual.</param>
public sealed record UsedComputer(string Protocol, string Host, int Port, string? User, string? Shared = null);

/// <summary>The computers opened from the start window, the last one first (card 4449B). Never a password (1810C).</summary>
public sealed class UsedComputers(string configDir)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _filePath = Path.Combine(configDir, "used-computers.json");

    public List<UsedComputer> Read()
    {
        try
        {
            return JsonSerializer.Deserialize<List<UsedComputer>>(File.ReadAllText(_filePath)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Remember(UsedComputer computer)
    {
        var all = Read();
        var before = all.Find(c => IsSame(c, computer));
        all.RemoveAll(c => IsSame(c, computer));
        all.Insert(0, computer with { User = computer.User ?? before?.User });
        Save(all);
    }

    /// <summary>The user that the person typed later, in the session. Only for a computer that is in the list.</summary>
    public void RememberUser(string protocol, string host, int port, string user)
    {
        var all = Read();
        int at = all.FindIndex(c => IsSame(c, new UsedComputer(protocol, host, port, User: null)));
        if (at < 0 || all[at].User == user) return;
        all[at] = all[at] with { User = user };
        Save(all);
    }

    public void Remove(UsedComputer computer)
    {
        var all = Read();
        all.RemoveAll(c => IsSame(c, computer));
        Save(all);
    }

    public UsedComputer? Find(UsedComputer computer) => Read().Find(c => IsSame(c, computer));

    private static bool IsSame(UsedComputer a, UsedComputer b) =>
        a.Port == b.Port
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Protocol, b.Protocol, StringComparison.OrdinalIgnoreCase);

    private void Save(List<UsedComputer> all)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, JsonOpts));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a full disk must not keep anyone from connecting
        }
    }
}
