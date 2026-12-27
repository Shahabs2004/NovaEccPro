using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Yarp.ReverseProxy.Forwarder;

namespace Nova.Portal;

public static class EccProxy
{
    public const string EccAreaCsp =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";

    public const string DeniedApiMessage = "This action is only available from the ECC page itself.";

    // Named constant: deny list. Upstream (stripped) path + allowed methods ("*" = any).
    public static readonly IReadOnlyList<(string Path, string[] Methods)> DenyList = new[]
    {
        ("/api/portal/key", new[] { "*" }),
        ("/api/service/install", new[] { "POST", "DELETE" }),
        ("/api/service/uninstall", new[] { "POST", "DELETE" }),
    };

    public static bool IsLoginRedirect(HttpResponseMessage r)
    {
        if ((int)r.StatusCode < 300 || (int)r.StatusCode > 399) return false;
        var loc = r.Headers.Location;
        if (loc is null) return false;
        return loc.OriginalString.Contains("login", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsApiPath(string strippedPath) =>
        strippedPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
        strippedPath.Equals("/api", StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the raw request path contains a forbidden encoded/escape form.</summary>
    public static bool IsUnsafePath(string rawPath)
    {
        if (string.IsNullOrEmpty(rawPath)) return false;
        var lower = rawPath.ToLowerInvariant();
        if (lower.Contains("%2f") || lower.Contains("%5c") || lower.Contains("%2e")) return true;
        if (lower.Contains("%25")) return true; // double-encoded
        if (lower.Contains("%00")) return true;
        if (rawPath.Contains('\0')) return true;
        // raw dot segments
        foreach (var seg in rawPath.Split('/', StringSplitOptions.None))
        {
            if (seg == "." || seg == "..") return true;
        }
        return false;
    }

    /// <summary>Normalize a path for deny-list matching: collapse slashes, trim trailing slash, lowercase, strip /ecc-ui prefix.</summary>
    public static string NormalizePath(string rawPath)
    {
        var p = rawPath;
        // collapse multiple slashes
        while (p.Contains("//")) p = p.Replace("//", "/");
        p = p.TrimEnd('/');
        if (p.Length == 0) p = "/";
        // strip /ecc-ui prefix
        if (p.StartsWith("/ecc-ui", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring("/ecc-ui".Length);
            if (p.Length == 0) p = "/";
        }
        return p.ToLowerInvariant();
    }

    public static bool IsDenied(string normalizedPath, string method)
    {
        foreach (var (path, methods) in DenyList)
        {
            if (!string.Equals(normalizedPath, path.ToLowerInvariant(), StringComparison.Ordinal)) continue;
            if (methods.Length == 1 && methods[0] == "*") return true;
            foreach (var m in methods)
                if (string.Equals(m, method, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static bool IsCsrfOk(HttpContext context)
    {
        var method = context.Request.Method;
        if (method == "GET" || method == "HEAD" || method == "OPTIONS") return true;
        // state-changing: POST/PUT/PATCH/DELETE
        if (!new[] { "POST", "PUT", "PATCH", "DELETE" }.Contains(method, StringComparer.OrdinalIgnoreCase))
            return true; // not state-changing per spec; allow

        var secFetch = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetch, "same-origin", StringComparison.OrdinalIgnoreCase)) return true;

        var origin = context.Request.Headers["Origin"].ToString();
        if (string.IsNullOrEmpty(origin)) return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)) return false;

        var req = context.Request;
        // scheme+host+port equals request
        var reqScheme = req.Scheme;
        var reqHost = req.Host.Host;
        var reqPort = req.Host.Port ?? (req.IsHttps ? 443 : 80);

        if (!string.Equals(originUri.Scheme, reqScheme, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(originUri.Host, reqHost, StringComparison.OrdinalIgnoreCase)) return false;
        var originPort = originUri.IsDefaultPort ? (originUri.Scheme == "https" ? 443 : 80) : originUri.Port;
        if (originPort != reqPort) return false;
        return true;
    }

    public static string ProblemPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><title>ECC not connected</title></head>" +
        "<body><h1>ECC is not connected</h1><p>Generate the key under Global Settings, then paste it into the ECC page.</p></body></html>";

    /// <summary>
    /// Main entry: assumes access gate already passed. Handles no-key, CSRF, deny list, path safety, then forwards.
    /// </summary>
    public static async Task ForwardAsync(HttpContext context, PortalServices services, TimeSpan activityTimeout, string userName, AccessKind accessKind)
    {
        var addresses = services.Addresses?.Invoke(context)
            ?? new PortalAddresses(context.Connection.RemoteIpAddress, context.Connection.LocalIpAddress);

        // no key stored?
        if (!services.KeyStore.HasKey())
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(NormalizePath(context.Request.Path.Value ?? "")));
            await AuditIfRefusedAsync(services, context, addresses, "no-key");
            return;
        }

        var rawPath = context.Request.Path.Value ?? "";
        if (IsUnsafePath(rawPath))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            SetEccHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = "Invalid path." });
            return;
        }

        var normalized = NormalizePath(rawPath);

        // CSRF for state-changing
        if (!IsCsrfOk(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetEccHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = "CSRF check failed." });
            services.Audit.Refused(addresses.Remote is null ? "" : "", accessKind, addresses.Remote);
            // use ecc-request audit? requirement: refused deny-list audited. CSRF also refused. Audit as refused.
            return;
        }

        // deny list
        var method = context.Request.Method;
        if (IsDenied(normalized, method))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetEccHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = DeniedApiMessage });
            services.Audit.Refused(
                userName,
                accessKind, addresses.Remote);
            // Also audit as ecc-request refused? Requirement: "Refused deny-list requests are audited." Use ecc-request with status 403.
            // We'll record ecc-request below via a flag; simpler: record here.
            services.Audit.EccRequest(
                userName,
                accessKind,
                addresses.Remote,
                method,
                normalized.StartsWith("/ecc-ui") ? normalized : "/ecc-ui" + (normalized.StartsWith("/") ? normalized : "/" + normalized),
                403,
                0);
            return;
        }

        // body size limit
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is not null)
        {
            var stripped = normalized; // already stripped /ecc-ui
            // determine if import path
            var isImport = stripped.Equals("/api/import", StringComparison.OrdinalIgnoreCase);
            feature.MaxRequestBodySize = isImport ? 32 * 1024 * 1024 : 1 * 1024 * 1024;
        }

        // key
        var key = services.KeyStore.GetKey();
        var settings = services.Settings.Current;
        var eccBase = settings.EccBaseUrl;
        if (services.Settings.EccDisabled)
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(normalized));
            return;
        }

        // validate ecc base url; if invalid, disable
        if (PortalSettingsStore.ValidateEccBaseUrl(eccBase, out _) is not null)
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(normalized));
            return;
        }

        var transformer = new EccTransformer(services, key!, eccBase, addresses);
        var forwarder = context.RequestServices.GetRequiredService<IHttpForwarder>();
        var httpClient = new HttpMessageInvoker(new HttpClientHandler());

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var config = new ForwarderRequestConfig { ActivityTimeout = activityTimeout };

        // stripped path for forwarding is normalized (without /ecc-ui)
        // but forwarder uses context.Request.Path; transform will rebuild URI.
        // Ensure normalized path passed via items
        context.Items["EccStrippedPath"] = normalized.StartsWith("/") ? normalized : "/" + normalized;
        // normalized is already stripped (no /ecc-ui). Good.

        var result = await forwarder.SendAsync(context, eccBase, httpClient, config, transformer);

        // Timeout handling: YARP returns RequestTimedOut on activity timeout → 502 problem page/JSON
        if (result == ForwarderError.RequestTimedOut)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetEccHeaders(context);
            var isApi = IsApiPath(normalized);
            if (isApi)
                await context.Response.WriteAsJsonAsync(new { error = "ECC rejected the portal key. Generate a new key and paste it into the ECC page." });
            else
                await context.Response.WriteAsync(ProblemPageHtml);
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }
        sw.Stop();

        // If transformer flagged rejection, write problem page/JSON instead of forwarded body.
        if (context.Items.TryGetValue("EccRejected", out var rej) && rej is true)
        {
            var isApi = IsApiPath(normalized);
            var upstreamStatus = context.Items.TryGetValue("EccUpstreamStatus", out var us) && us is int i ? i : 502;
            // status code already may be set; ensure 502
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetEccHeaders(context);
            if (isApi)
            {
                await context.Response.WriteAsJsonAsync(new { error = "ECC rejected the portal key. Generate a new key and paste it into the ECC page." });
            }
            else
            {
                await context.Response.WriteAsync(ProblemPageHtml);
            }
            // audit ecc-request
            var user = userName;
            var kind = accessKind; // filled below? We don't have gate here. 
            // Actually need access kind. We'll accept None; but better pass. We'll refactor: pass gate decision. For now use a reasonable default.
            services.Audit.EccRequest(user, kind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }

        // Location rewrite 502 case
        if (context.Items.TryGetValue("EccBadLocation", out var bl) && bl is true)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetEccHeaders(context);
            var isApi = IsApiPath(normalized);
            if (isApi)
                await context.Response.WriteAsJsonAsync(new { error = "ECC rejected the portal key. Generate a new key and paste it into the ECC page." });
            else
                await context.Response.WriteAsync(ProblemPageHtml);
            return;
        }

        // Success path: ECC-area headers already set in TransformResponseAsync.

        // Audit ecc-request for non-GET/HEAD/OPTIONS and for GET settings endpoints
        var shouldAudit = method != "GET" && method != "HEAD" && method != "OPTIONS";
        if (!shouldAudit && method == "GET" &&
            (normalized.Equals("/api/settings", StringComparison.OrdinalIgnoreCase) ||
             normalized.Equals("/api/settings/test", StringComparison.OrdinalIgnoreCase)))
            shouldAudit = true;

        if (shouldAudit)
        {
            var upstreamStatus = context.Response.StatusCode;
            services.Audit.EccRequest(
                userName,
                accessKind,
                addresses.Remote,
                method,
                normalized,
                upstreamStatus,
                sw.ElapsedMilliseconds);
        }
    }

    public static void SetEccHeaders(HttpContext context)
    {
        context.Response.Headers["Content-Security-Policy"] = EccAreaCsp;
        context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, bool isApi)
    {
        context.Response.StatusCode = status;
        SetEccHeaders(context);
        if (isApi)
            await context.Response.WriteAsJsonAsync(new { error = "ECC is not connected. Generate the key under Global Settings, then paste it into the ECC page." });
        else
            await context.Response.WriteAsync(ProblemPageHtml);
    }

    private static async Task AuditIfRefusedAsync(PortalServices services, HttpContext context, PortalAddresses addresses, string reason)
    {
        // no-op placeholder; no-key case not audited as ecc-request per spec? Spec: no-key → no call, no audit required. Leave.
        await Task.CompletedTask;
    }

    public class EccTransformer : HttpTransformer
    {
        private readonly PortalServices _services;
        private readonly string _key;
        private readonly string _eccBase;
        private readonly PortalAddresses _addresses;

        public EccTransformer(PortalServices services, string key, string eccBase, PortalAddresses addresses)
        {
            _services = services;
            _key = key;
            _eccBase = eccBase;
            _addresses = addresses;
        }

        public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage proxyRequest, string destinationPrefix, CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(context, proxyRequest, destinationPrefix, cancellationToken);

            var stripped = context.Items.TryGetValue("EccStrippedPath", out var sp) && sp is string s ? s : "/";
            var query = context.Request.QueryString.Value ?? "";
            var destUri = new Uri(_eccBase);
            proxyRequest.RequestUri = new Uri(destUri.GetLeftPart(UriPartial.Authority) + stripped + query);

            // Host
            proxyRequest.Headers.Host = destUri.IsDefaultPort
                ? destUri.Host
                : $"{destUri.Host}:{destUri.Port}";

            // Remove forbidden request headers
            proxyRequest.Headers.Remove("Cookie");
            proxyRequest.Headers.Remove("Authorization");
            proxyRequest.Headers.Remove(PortalApi.EccKeyHeaderName);
            proxyRequest.Headers.Remove("Forwarded");
            proxyRequest.Headers.Remove("X-Nova-Portal");
            // X-Forwarded-*
            foreach (var h in proxyRequest.Headers.Where(h => h.Key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)).Select(h => h.Key).ToList())
                proxyRequest.Headers.Remove(h);

            // add portal key
            proxyRequest.Headers.Remove(PortalApi.EccKeyHeaderName);
            proxyRequest.Headers.TryAddWithoutValidation(PortalApi.EccKeyHeaderName, _key);

            // HTTP/1.1
            proxyRequest.Version = HttpVersion.Version11;
            proxyRequest.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            if (proxyResponse is null) return true;
            // drop Set-Cookie
            proxyResponse.Headers.Remove("Set-Cookie");
            context.Response.Headers.Remove("Set-Cookie");

            // Location rewrite
            if (proxyResponse.Headers.Location is not null)
            {
                var loc = proxyResponse.Headers.Location;
                var eccBaseUri = new Uri(_eccBase);
                Uri? newLoc = null;
                bool bad = false;
                if (!loc.IsAbsoluteUri)
                {
                    if (loc.OriginalString.StartsWith("/"))
                    {
                        newLoc = new Uri("/ecc-ui" + loc.OriginalString, UriKind.Relative);
                    }
                    else
                    {
                        // relative (no leading slash): stays relative
                        newLoc = loc;
                    }
                }
                else
                {
                    if (loc.Host.Equals(eccBaseUri.Host, StringComparison.OrdinalIgnoreCase) &&
                        loc.Port == eccBaseUri.Port &&
                        loc.Scheme.Equals(eccBaseUri.Scheme, StringComparison.OrdinalIgnoreCase))
                    {
                        newLoc = new Uri("/ecc-ui" + loc.PathAndQuery, UriKind.Relative);
                    }
                    else
                    {
                        bad = true;
                    }
                }

                if (bad)
                {
                    context.Items["EccBadLocation"] = true;
                    return false;
                }
                if (newLoc is not null)
                {
                    proxyResponse.Headers.Location = newLoc;
                    context.Response.Headers["Location"] = newLoc.ToString();
                }
            }

            // key rejection?
            var rejected = proxyResponse.StatusCode == HttpStatusCode.Unauthorized ||
                           proxyResponse.StatusCode == HttpStatusCode.Forbidden ||
                           IsRedirectToLogin(proxyResponse);
            if (rejected)
            {
                context.Items["EccRejected"] = true;
                context.Items["EccUpstreamStatus"] = (int)proxyResponse.StatusCode;
                return false;
            }

            // set ECC-area headers on proxyResponse (overwrite) so YARP copies them
            proxyResponse.Headers.Remove("Content-Security-Policy");
            proxyResponse.Headers.Remove("X-Frame-Options");
            proxyResponse.Headers.TryAddWithoutValidation("Content-Security-Policy", EccAreaCsp);
            proxyResponse.Headers.TryAddWithoutValidation("X-Frame-Options", "SAMEORIGIN");
            // also clear the default strict CSP on context.Response so it does not survive
            context.Response.Headers.Remove("Content-Security-Policy");
            context.Response.Headers.Remove("X-Frame-Options");
            context.Response.Headers["Content-Security-Policy"] = EccAreaCsp;
            context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";

            return true;
        }

        private static bool IsRedirectToLogin(HttpResponseMessage r)
        {
            if ((int)r.StatusCode < 300 || (int)r.StatusCode > 399) return false;
            var loc = r.Headers.Location;
            if (loc is null) return false;
            return loc.OriginalString.Contains("login", StringComparison.OrdinalIgnoreCase);
        }
    }
}