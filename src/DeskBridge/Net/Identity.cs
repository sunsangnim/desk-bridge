using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskBridge.Net;

/// <summary>This device's self-signed certificate. The private key is protected with the Windows user account.</summary>
public static class Identity
{
    public static X509Certificate2 LoadOrCreate(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "identity.dat");
        if (File.Exists(path)) return Load(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Desk Bridge", key, HashAlgorithmName.SHA256);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(50));
        byte[] pfx = created.Export(X509ContentType.Pfx);
        File.WriteAllBytes(path, ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser));
        return Load(pfx);
    }

    // Windows TLS cannot use an ephemeral key, so EphemeralKeySet is not an option here.
    static X509Certificate2 Load(byte[] pfx) => new(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);

    public static string Fingerprint(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);
}
