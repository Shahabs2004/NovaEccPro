using System.Security.Cryptography.X509Certificates;

namespace Nova.Portal;

/// <summary>Finds the server certificate by thumbprint in LocalMachine\My. Validation is never relaxed.</summary>
public static class PortalCertificates
{
    public static bool HasUsable(string thumbprint) => Load(thumbprint) is not null;

    public static X509Certificate2? Load(string thumbprint)
    {
        var wanted = Normalize(thumbprint);
        if (wanted.Length == 0) return null;

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);

        // validOnly: expired and not-yet-valid certificates are skipped.
        return store.Certificates.Find(X509FindType.FindByThumbprint, wanted, validOnly: true)
            .OfType<X509Certificate2>()
            .FirstOrDefault(c => c.HasPrivateKey);
    }

    private static string Normalize(string thumbprint) =>
        thumbprint.Replace(" ", "").Replace("\u200e", "").Trim().ToUpperInvariant();
}
