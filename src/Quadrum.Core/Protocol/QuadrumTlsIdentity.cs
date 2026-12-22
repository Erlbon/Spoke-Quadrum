using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Quadrum.Core.Protocol;

/// <summary>
/// Manages the host's self-signed X.509 TLS 1.3 certificate and constant-time HMAC-SHA256 PIN challenge/response.
/// Zero third-party servers or phone-home (card 2912A).
/// </summary>
public static class QuadrumTlsIdentity
{
    public const string CertFileName = "quadrum-host.pfx";

    public static X509Certificate2 LoadOrCreateHostCertificate(string? configDir, string? machineName = null)
    {
        string cn = string.IsNullOrWhiteSpace(machineName) ? Environment.MachineName : machineName.Trim();
        if (!string.IsNullOrWhiteSpace(configDir))
        {
            string pfxPath = Path.Combine(configDir, CertFileName);
            if (File.Exists(pfxPath))
            {
                try
                {
                    var loaded = X509CertificateLoader.LoadPkcs12FromFile(
                        pfxPath,
                        password: null,
                        keyStorageFlags: X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                    if (loaded.NotAfter > DateTime.UtcNow.AddDays(30))
                        return loaded;
                    loaded.Dispose();
                }
                catch
                {
                    // Regenerate corrupted or expired local identity
                }
            }

            Directory.CreateDirectory(configDir);
            var fresh = CreateSelfSigned(cn);
            byte[] pfxBytes = fresh.Export(X509ContentType.Pfx);
            File.WriteAllBytes(pfxPath, pfxBytes);
            // Reload with UserKeySet so SslStream/Schannel can use the private key cleanly on Windows
            fresh.Dispose();
            return X509CertificateLoader.LoadPkcs12(
                pfxBytes,
                password: null,
                keyStorageFlags: X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        }

        var ephemeral = CreateSelfSigned(cn);
        byte[] raw = ephemeral.Export(X509ContentType.Pfx);
        ephemeral.Dispose();
        return X509CertificateLoader.LoadPkcs12(
            raw,
            password: null,
            keyStorageFlags: X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
    }

    private static X509Certificate2 CreateSelfSigned(string commonName)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            $"CN={SanitizeCn(commonName)}, O=Spoke-Quadrum",
            ecdsa,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false));

        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
    }

    private static string SanitizeCn(string cn)
    {
        var clean = new string(cn.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' ').ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "QuadrumHost" : clean;
    }

    /// <summary>Canonical uppercase colon-separated SHA-256 fingerprint (for card 2566A trust UI).</summary>
    public static string Sha256Fingerprint(X509Certificate cert)
    {
        byte[] hash = SHA256.HashData(cert.GetRawCertData());
        return string.Join(":", hash.Select(b => b.ToString("X2")));
    }

    public static string GenerateNonceHex(int bytes = 24)
    {
        byte[] buf = RandomNumberGenerator.GetBytes(bytes);
        return Convert.ToHexString(buf);
    }

    /// <summary>
    /// 12 characters (about 59 bits): whoever receives a PIN proof can test guesses offline, so a short PIN would fall at once.
    /// Leaves out i, l, o, 0 and 1, which are easy to misread.
    /// </summary>
    public static string GeneratePin() =>
        RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);

    /// <summary>Channel-bound HMAC-SHA256 proof binding PIN, server nonce, and server certificate fingerprint.</summary>
    public static string ComputePinProof(string pin, string nonceHex, string certFingerprint)
    {
        byte[] key = Encoding.UTF8.GetBytes((pin ?? "").Trim());
        byte[] msg = Encoding.UTF8.GetBytes($"{nonceHex}|{certFingerprint}");
        byte[] mac = HMACSHA256.HashData(key, msg);
        return Convert.ToHexString(mac);
    }

    public static bool VerifyPinProof(string expectedPin, string nonceHex, string certFingerprint, string providedHex)
    {
        if (string.IsNullOrWhiteSpace(providedHex)) return false;
        string expected = ComputePinProof(expectedPin, nonceHex, certFingerprint);
        byte[] a = Encoding.UTF8.GetBytes(expected);
        byte[] b = Encoding.UTF8.GetBytes(providedHex.Trim().ToUpperInvariant());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
