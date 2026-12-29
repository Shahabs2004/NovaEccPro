using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http.Features;
using Yarp.ReverseProxy.Forwarder;

namespace Nova.Portal;

/// <summary>
/// Proxies NOVA CDR at /cdr-ui/. The CDR page has no inline scripts or styles, so the CDR area
/// keeps a strict CSP. CDR sends its own DENY headers; they are replaced here so the page can
/// live in the portal frame.
/// </summary>
public static class CdrProxy
{
    public const string CdrAreaCsp =
        "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";

    public const string DeniedApiMessage = "This action is only available from the CDR page itself.";

    public const string NotConnectedMessage =
        "CDR is not connected. Generate the key under Global Settings, then paste it into the CDR page.";

    public const string DidNotAnswerMessage =
        "CDR did not answer. Check that CDR is running and that the address under Global Settings is correct.";

    public const string RejectedKeyMessage =
        "CDR rejected the portal key. Generate a new key and paste it into the CDR page.";

    /// <summary>Only the CSV import may carry a large body.</summary>
    public const long ImportMaxBodyBytes = 32L * 1024 * 1024;

    public const long DefaultMaxBodyBytes = 1L * 1024 * 1024;

    public static readonly IReadOnlyList<(string Path, string[] Methods)> DenyList = new[]
    {
        ("/api/setup", new[] { "*" }),
        ("/api/portal/key", new[] { "*" }),
        ("/api/connection", new[] { "*" }),
        ("/api/password", new[] { "*" }),
    };

    public static string NormalizePath(string rawPath)
    {
        var p = rawPath;
        while (p.Contains("//")) p = p.Replace("//", "/");
        p = p.TrimEnd('/');
        if (p.Length == 0) p = "/";
        if (p.StartsWith("/cdr-ui", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring("/cdr-ui".Length);
            if (p.Length == 0) p = "/";
        }
        return p;
    }

    public static bool IsDenied(string normalizedPath, string method)
    {
        var n = normalizedPath.ToLowerInvariant();
        foreach (var (path, methods) in DenyList)
        {
            if (!string.Equals(n, path.ToLowerInvariant(), StringComparison.Ordinal)) continue;
            if (methods.Length == 1 && methods[0] == "*") return true;
            foreach (var m in methods)
                if (string.Equals(m, method, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsExport(string normalizedPath) =>
        normalizedPath.Equals("/api/calls/export.xlsx", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.Equals("/api/extensions.csv", StringComparison.OrdinalIgnoreCase);

    public static string NotConnectedPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><title>CDR not connected</title></head>" +
        "<body><h1>CDR is not connected</h1><p>" + System.Net.WebUtility.HtmlEncode(NotConnectedMessage) +
        "</p></body></html>";

    public static string DidNotAnswerPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><meta http-equiv=\"refresh\" content=\"10\"><title>CDR did not answer</title></head>" +
        "<body><h1>CDR did not answer</h1><p>" + System.Net.WebUtility.HtmlEncode(DidNotAnswerMessage) + "</p>" +
        "<p><a href=\"\">Try again</a></p></body></html>";

    public static string RejectedPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><title>CDR rejected the portal key</title></head>" +
        "<body><h1>CDR rejected the portal key</h1><p>" + System.Net.WebUtility.HtmlEncode(RejectedKeyMessage) +
        "</p></body></html>";

    public static void SetCdrHeaders(HttpContext context)
    {
        context.Response.Headers["Content-Security-Policy"] = CdrAreaCsp;
        context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    }

    public static async Task ForwardAsync(HttpContext context, PortalServices services,
        TimeSpan activityTimeout, string userName, AccessKind accessKind)
    {
        var addresses = services.Addresses?.Invoke(context)
            ?? new PortalAddresses(context.Connection.RemoteIpAddress, context.Connection.LocalIpAddress);

        var rawPath = context.Request.Path.Value ?? "";
        if (EccProxy.IsUnsafePath(rawPath))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            SetCdrHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = "Invalid path." });
            return;
        }

        var normalized = NormalizePath(rawPath);
        var method = context.Request.Method;

        if (!EccProxy.IsCsrfOk(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetCdrHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = "CSRF check failed." });
            services.Audit.Refused(userName, accessKind, addresses.Remote);
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized, 403, 0);
            return;
        }

        if (IsDenied(normalized, method))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetCdrHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = DeniedApiMessage });
            services.Audit.Refused(userName, accessKind, addresses.Remote);
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized, 403, 0);
            return;
        }

        var key = services.CdrKeyStore?.GetKey();
        if (string.IsNullOrEmpty(key))
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, normalized);
            return;
        }

        var settings = services.Settings.Current;
        var cdrBase = settings.CdrBaseUrl;
        if (services.Settings.CdrDisabled ||
            PortalSettingsStore.ValidateCdrBaseUrl(cdrBase, out _) is not null)
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, normalized);
            return;
        }

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is not null)
        {
            feature.MaxRequestBodySize = normalized.Equals("/api/extensions/import", StringComparison.OrdinalIgnoreCase)
                ? ImportMaxBodyBytes
                : DefaultMaxBodyBytes;
        }

        var transformer = new CdrTransformer(key, cdrBase);
        var forwarder = context.RequestServices.GetRequiredService<IHttpForwarder>();
        var httpClient = EccProxy.GetOrCreateInvoker(services, context);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var config = new ForwarderRequestConfig { ActivityTimeout = activityTimeout };

        context.Items["CdrStrippedPath"] = normalized.StartsWith("/") ? normalized : "/" + normalized;

        var result = await forwarder.SendAsync(context, cdrBase, httpClient, config, transformer);

        sw.Stop();

        if (result != ForwarderError.None)
        {
            var hasStarted = context.Response.HasStarted;
            if (!hasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                SetCdrHeaders(context);
                if (EccProxy.IsApiPath(normalized))
                    await context.Response.WriteAsJsonAsync(new { error = DidNotAnswerMessage });
                else
                {
                    context.Response.ContentType = "text/html; charset=utf-8";
                    await context.Response.WriteAsync(DidNotAnswerPageHtml);
                }
            }
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            if (hasStarted)
            {
                try { context.Abort(); } catch { }
            }
            return;
        }

        if (context.Items.TryGetValue("CdrRejected", out var rejected) && rejected is true)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetCdrHeaders(context);
            if (EccProxy.IsApiPath(normalized))
                await context.Response.WriteAsJsonAsync(new { error = RejectedKeyMessage });
            else
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(RejectedPageHtml);
            }
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }

        if (context.Items.TryGetValue("CdrBadLocation", out var badLocation) && badLocation is true)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetCdrHeaders(context);
            if (EccProxy.IsApiPath(normalized))
                await context.Response.WriteAsJsonAsync(new { error = DidNotAnswerMessage });
            else
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(DidNotAnswerPageHtml);
            }
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }

        var shouldAudit = method != "GET" && method != "HEAD" && method != "OPTIONS";
        if (!shouldAudit && method == "GET" && IsExport(normalized)) shouldAudit = true;

        if (shouldAudit)
        {
            services.Audit.CdrRequest(userName, accessKind, addresses.Remote, method, normalized,
                context.Response.StatusCode, sw.ElapsedMilliseconds);
        }
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, string normalized)
    {
        context.Response.StatusCode = status;
        SetCdrHeaders(context);
        if (EccProxy.IsApiPath(normalized))
            await context.Response.WriteAsJsonAsync(new { error = NotConnectedMessage });
        else
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(NotConnectedPageHtml);
        }
    }

    public sealed class CdrTransformer : HttpTransformer
    {
        private readonly string _key;
        private readonly string _cdrBase;

        public CdrTransformer(string key, string cdrBase)
        {
            _key = key;
            _cdrBase = cdrBase;
        }

        public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage proxyRequest,
            string destinationPrefix, CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(context, proxyRequest, destinationPrefix, cancellationToken);

            var stripped = context.Items.TryGetValue("CdrStrippedPath", out var sp) && sp is string s ? s : "/";
            var query = context.Request.QueryString.Value ?? "";
            var destUri = new Uri(_cdrBase);
            proxyRequest.RequestUri = new Uri(destUri.GetLeftPart(UriPartial.Authority) + stripped + query);

            proxyRequest.Headers.Host = destUri.IsDefaultPort
                ? destUri.Host
                : $"{destUri.Host}:{destUri.Port}";

            proxyRequest.Headers.Remove("Cookie");
            proxyRequest.Headers.Remove("Authorization");
            proxyRequest.Headers.Remove("Forwarded");
            proxyRequest.Headers.Remove(PortalApi.HeaderName);
            foreach (var h in proxyRequest.Headers
                         .Where(h => h.Key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
                         .Select(h => h.Key).ToList())
                proxyRequest.Headers.Remove(h);

            proxyRequest.Headers.Remove(PortalApi.EccKeyHeaderName);
            proxyRequest.Headers.TryAddWithoutValidation(PortalApi.EccKeyHeaderName, _key);

            proxyRequest.Version = HttpVersion.Version11;
            proxyRequest.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context,
            HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            if (proxyResponse is null) return true;

            // Work out the Location rewrite and the reject check before any upstream header is
            // copied, so no CDR header reaches a portal problem page.
            Uri? newLocation = null;
            var bad = false;
            if (proxyResponse.Headers.Location is not null)
            {
                var location = proxyResponse.Headers.Location;
                var cdrBaseUri = new Uri(_cdrBase);
                if (!location.IsAbsoluteUri)
                {
                    newLocation = location.OriginalString.StartsWith("/")
                        ? new Uri("/cdr-ui" + location.OriginalString, UriKind.Relative)
                        : location;
                }
                else if (location.Host.Equals(cdrBaseUri.Host, StringComparison.OrdinalIgnoreCase) &&
                         location.Port == cdrBaseUri.Port &&
                         location.Scheme.Equals(cdrBaseUri.Scheme, StringComparison.OrdinalIgnoreCase))
                {
                    newLocation = new Uri("/cdr-ui" + location.PathAndQuery, UriKind.Relative);
                }
                else
                {
                    bad = true;
                }
            }

            if (bad)
            {
                context.Items["CdrBadLocation"] = true;
                return false;
            }

            var rejected = proxyResponse.StatusCode == HttpStatusCode.Unauthorized ||
                           proxyResponse.StatusCode == HttpStatusCode.Forbidden ||
                           EccProxy.IsLoginRedirect(proxyResponse);
            if (rejected)
            {
                context.Items["CdrRejected"] = true;
                return false;
            }

            proxyResponse.Headers.Remove("Set-Cookie");
            proxyResponse.Headers.Remove("Content-Security-Policy");
            proxyResponse.Headers.Remove("X-Frame-Options");
            if (newLocation is not null) proxyResponse.Headers.Location = newLocation;

            if (!await base.TransformResponseAsync(context, proxyResponse, cancellationToken))
                return false;

            // Portal overrides, applied after the copy. Downloads keep their Content-Type and
            // Content-Disposition, and are streamed: no body is buffered here.
            context.Response.Headers.Remove("Location");
            if (newLocation is not null) context.Response.Headers["Location"] = newLocation.ToString();
            context.Response.Headers.Remove("Content-Security-Policy");
            context.Response.Headers.Remove("X-Frame-Options");
            context.Response.Headers["Content-Security-Policy"] = CdrAreaCsp;
            context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";

            return true;
        }
    }
}
