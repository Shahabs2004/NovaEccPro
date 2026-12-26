using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Nova.Portal;

/// <summary>Where the portal listens and whether it uses HTTPS. A plan with an Error must not start.</summary>
public sealed record ListenPlan(string Url, string BindAddress, int Port, bool UseHttps, string Thumbprint, string? Error)
{
    public HttpProtocols Protocols => HttpProtocols.Http1;

    public bool CanStart => Error is null;
}

public static class PortalListenPlan
{
    /// <summary>
    /// With no certificate the portal may only listen on loopback, over HTTP. A non-loopback
    /// address without a certificate is refused, never served in clear to the network.
    /// </summary>
    public static ListenPlan Plan(string? listenAddress, int port, string? thumbprint,
        Func<string, bool>? certificateExists = null)
    {
        var address = (listenAddress ?? "").Trim();
        var certificate = (thumbprint ?? "").Trim();

        if (port is < 1 or > 65535)
            return new("", "", port, false, "", "The port must be between 1 and 65535.");

        if (certificate.Length > 0)
        {
            if (certificateExists is not null && !certificateExists(certificate))
                return new("", "", port, true, certificate,
                    "The certificate was not found in LocalMachine\\My with a private key, or it is not valid.");

            var host = address.Length == 0 ? "*" : address;
            var bind = IPAddress.TryParse(address, out var parsed) ? parsed.ToString() : "";
            return new($"https://{host}:{port}", bind, port, true, certificate, null);
        }

        if (address.Length == 0 || IsLoopbackName(address))
            return new($"http://127.0.0.1:{port}", "127.0.0.1", port, false, "", null);

        return new("", address, port, false, "",
            $"Refusing to listen on '{address}' without a certificate. Set CertificateThumbprint, or use 127.0.0.1 for local access only.");
    }

    private static bool IsLoopbackName(string address) =>
        address.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(address, out var parsed) && IPAddress.IsLoopback(parsed));
}
