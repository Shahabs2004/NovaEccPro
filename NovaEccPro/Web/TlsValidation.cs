using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace NovaEccPro.Web;

/// <summary>
/// Certificate validation shared by the AXL and UDS clients. A configured thumbprint pins the
/// certificate: that certificate is accepted even when it is self-signed, and every other
/// certificate is rejected. Without a thumbprint, normal chain validation applies.
/// </summary>
public static class TlsValidation
{
    public static Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool> CreateCallback(
        bool validateCertificates,
        string? trustedThumbprint)
    {
        if (!validateCertificates)
            return (request, certificate, chain, errors) => true;

        return CreateThumbprintCheck(trustedThumbprint);
    }

    internal static Func<HttpRequestMessage, X509Certificate2?, X509Chain?, SslPolicyErrors, bool> CreateThumbprintCheck(
        string? trustedThumbprint)
    {
        if (string.IsNullOrWhiteSpace(trustedThumbprint))
            return (request, certificate, chain, errors) => errors == SslPolicyErrors.None;

        var expected = NormalizeThumbprint(trustedThumbprint);
        return (request, certificate, chain, errors) =>
            certificate is not null &&
            string.Equals(NormalizeThumbprint(certificate.Thumbprint), expected, StringComparison.Ordinal);
    }

    /// <summary>Thumbprints are compared without spaces or colons, ignoring case.</summary>
    internal static string NormalizeThumbprint(string? thumbprint) =>
        (thumbprint ?? string.Empty)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
}
