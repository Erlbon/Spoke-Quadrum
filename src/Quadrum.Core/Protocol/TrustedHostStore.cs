using System.Text.Json;

namespace Quadrum.Core.Protocol;

public enum CertTrustStatus
{
    FirstTime,
    Trusted,
    Changed,
}

public sealed record CertTrustCheck(
    CertTrustStatus Status,
    string HostKey,
    string PresentedFingerprint,
    string? PreviousFingerprint,
    string Subject,
    string Issuer);

public sealed class TrustedHostRecord
{
    public string Fingerprint { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Issuer { get; set; } = "";
    public DateTimeOffset TrustedAtUtc { get; set; }
}

/// <summary>
/// Persists remembered TLS certificate fingerprints per remote computer (card 2566A).
/// First connect prompts "Trust this computer"; a changed fingerprint stops with a red warning
/// until the user explicitly chooses "Trust the new one". Never stores passwords.
/// </summary>
public sealed class TrustedHostStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string? _filePath;
    private readonly Dictionary<string, TrustedHostRecord> _records = new(StringComparer.OrdinalIgnoreCase);

    public TrustedHostStore(string? filePath)
    {
        _filePath = filePath;
        Load();
    }

    public static string MakeHostKey(string host, int port) =>
        $"{(host ?? "").Trim().ToLowerInvariant()}:{port}";

    public CertTrustCheck Check(string hostKey, string fingerprint, string subject, string issuer)
    {
        if (!_records.TryGetValue(hostKey, out var existing) || string.IsNullOrWhiteSpace(existing.Fingerprint))
            return new CertTrustCheck(CertTrustStatus.FirstTime, hostKey, fingerprint, null, subject, issuer);

        if (string.Equals(existing.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            return new CertTrustCheck(CertTrustStatus.Trusted, hostKey, fingerprint, existing.Fingerprint, subject, issuer);

        return new CertTrustCheck(CertTrustStatus.Changed, hostKey, fingerprint, existing.Fingerprint, subject, issuer);
    }

    public void Trust(string hostKey, string fingerprint, string subject, string issuer)
    {
        _records[hostKey] = new TrustedHostRecord
        {
            Fingerprint = fingerprint,
            Subject = subject,
            Issuer = issuer,
            TrustedAtUtc = DateTimeOffset.UtcNow,
        };
        Save();
    }

    public void Forget(string hostKey)
    {
        if (_records.Remove(hostKey))
            Save();
    }

    private void Load()
    {
        if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath)) return;
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, TrustedHostRecord>>(File.ReadAllText(_filePath));
            if (dict == null) return;
            foreach (var kv in dict)
                _records[kv.Key] = kv.Value;
        }
        catch
        {
        }
    }

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(_filePath)) return;
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_records, JsonOpts));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
        }
    }
}
