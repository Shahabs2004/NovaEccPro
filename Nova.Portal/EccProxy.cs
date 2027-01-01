using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http.Features;
using Yarp.ReverseProxy.Forwarder;

namespace Nova.Portal;

public static class EccProxy
{
    public const string EccAreaCsp =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'self'; base-uri 'none'; form-action 'self'";

    public const string DeniedApiMessage = "This action is only available from the ECC page itself.";

    public const string DidNotAnswerMessage = "ECC did not answer. Check that ECC is running and that the address under Global Settings is correct.";

    public const string RejectedKeyMessage = "ECC rejected the portal key. Generate a new key and paste it into the ECC page.";

    public static readonly IReadOnlyList<(string Path, string[] Methods)> DenyList = new[]
    {
        ("/api/portal/key", new[] { "*" }),
        ("/api/settings", new[] { "*" }),
        ("/api/settings/test", new[] { "*" }),
        ("/api/cucm/axl/test", new[] { "*" }),
        ("/api/cucm/uds/test", new[] { "*" }),
        ("/api/service/install", new[] { "POST", "DELETE" }),
        ("/api/service/uninstall", new[] { "POST", "DELETE" }),
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PortalServices, HttpMessageInvoker> _invokers = new();

    public static HttpMessageInvoker CreateInvoker()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        return new HttpMessageInvoker(handler);
    }

    public static HttpMessageInvoker GetOrCreateInvoker(PortalServices services, HttpContext context)
    {
        return _invokers.GetValue(services, _ =>
            services.EccProxyInvokerFactory?.Invoke()
            ?? context.RequestServices.GetService<HttpMessageInvoker>()
            ?? CreateInvoker());
    }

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

    public static bool IsUnsafePath(string rawPath)
    {
        if (string.IsNullOrEmpty(rawPath)) return false;
        var lower = rawPath.ToLowerInvariant();
        if (lower.Contains("%2f") || lower.Contains("%5c") || lower.Contains("%2e")) return true;
        if (lower.Contains("%25")) return true;
        if (lower.Contains("%00")) return true;
        if (rawPath.Contains('\0')) return true;
        foreach (var seg in rawPath.Split('/', StringSplitOptions.None))
        {
            if (seg == "." || seg == "..") return true;
        }
        return false;
    }

    public static string NormalizePath(string rawPath)
    {
        var p = rawPath;
        while (p.Contains("//")) p = p.Replace("//", "/");
        p = p.TrimEnd('/');
        if (p.Length == 0) p = "/";
        if (p.StartsWith("/ecc-ui", StringComparison.OrdinalIgnoreCase))
        {
            p = p.Substring("/ecc-ui".Length);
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

    public static bool IsCsrfOk(HttpContext context)
    {
        var method = context.Request.Method;
        if (method == "GET" || method == "HEAD" || method == "OPTIONS") return true;
        if (!new[] { "POST", "PUT", "PATCH", "DELETE" }.Contains(method, StringComparer.OrdinalIgnoreCase))
            return true;

        var secFetch = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetch, "same-origin", StringComparison.OrdinalIgnoreCase)) return true;

        var origin = context.Request.Headers["Origin"].ToString();
        if (string.IsNullOrEmpty(origin)) return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)) return false;

        var req = context.Request;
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

    public static string DidNotAnswerPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><meta http-equiv=\"refresh\" content=\"10\"><title>ECC did not answer</title></head>" +
        "<body><h1>ECC did not answer</h1><p>" + System.Net.WebUtility.HtmlEncode(DidNotAnswerMessage) + "</p>" +
        "<p><a href=\"\">Try again</a></p></body></html>";

    public static string RejectedPageHtml =>
        "<!doctype html><html><head><meta charset=utf-8><title>ECC rejected the portal key</title></head>" +
        "<body><h1>ECC rejected the portal key</h1><p>" + System.Net.WebUtility.HtmlEncode(RejectedKeyMessage) + "</p></body></html>";

    public static async Task ForwardAsync(HttpContext context, PortalServices services, TimeSpan activityTimeout, string userName, AccessKind accessKind)
    {
        var addresses = services.Addresses?.Invoke(context)
            ?? new PortalAddresses(context.Connection.RemoteIpAddress, context.Connection.LocalIpAddress);

        if (!services.KeyStore.HasKey())
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(NormalizePath(context.Request.Path.Value ?? "")));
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

        if (!IsCsrfOk(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetEccHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = "CSRF check failed." });
            services.Audit.Refused(userName, accessKind, addresses.Remote);
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, context.Request.Method, normalized, 403, 0);
            return;
        }

        var method = context.Request.Method;
        if (IsDenied(normalized.ToLowerInvariant(), method))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            SetEccHeaders(context);
            await context.Response.WriteAsJsonAsync(new { error = DeniedApiMessage });
            services.Audit.Refused(userName, accessKind, addresses.Remote);
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, method, normalized, 403, 0);
            return;
        }

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is not null)
        {
            var isImport = normalized.Equals("/api/import", StringComparison.OrdinalIgnoreCase);
            feature.MaxRequestBodySize = isImport ? 32 * 1024 * 1024 : 1 * 1024 * 1024;
        }

        var key = services.KeyStore.GetKey();
        var settings = services.Settings.Current;
        var eccBase = settings.EccBaseUrl;
        if (services.Settings.EccDisabled)
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(normalized));
            return;
        }

        if (PortalSettingsStore.ValidateEccBaseUrl(eccBase, out _) is not null)
        {
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, isApi: IsApiPath(normalized));
            return;
        }

        var transformer = new EccTransformer(services, key!, eccBase, addresses);
        var forwarder = context.RequestServices.GetRequiredService<IHttpForwarder>();
        var httpClient = GetOrCreateInvoker(services, context);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var config = new ForwarderRequestConfig { ActivityTimeout = activityTimeout };

        context.Items["EccStrippedPath"] = normalized.StartsWith("/") ? normalized : "/" + normalized;

        var result = await forwarder.SendAsync(context, eccBase, httpClient, config, transformer);

        sw.Stop();

        if (result != ForwarderError.None)
        {
            var hasStarted = context.Response.HasStarted;
            if (!hasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                SetEccHeaders(context);
                var isApi = IsApiPath(normalized);
                if (isApi)
                    await context.Response.WriteAsJsonAsync(new { error = DidNotAnswerMessage });
                else
                {
                    context.Response.ContentType = "text/html; charset=utf-8";
                    await context.Response.WriteAsync(DidNotAnswerPageHtml);
                }
            }
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            if (hasStarted)
            {
                try { context.Abort(); } catch { }
            }
            return;
        }

        if (context.Items.TryGetValue("EccRejected", out var rej) && rej is true)
        {
            var isApi = IsApiPath(normalized);
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetEccHeaders(context);
            if (isApi)
            {
                await context.Response.WriteAsJsonAsync(new { error = RejectedKeyMessage });
            }
            else
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(RejectedPageHtml);
            }
            var upstreamStatus = context.Items.TryGetValue("EccUpstreamStatus", out var us) && us is int i ? i : 502;
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }

        if (context.Items.TryGetValue("EccBadLocation", out var bl) && bl is true)
        {
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            SetEccHeaders(context);
            var isApi = IsApiPath(normalized);
            if (isApi)
                await context.Response.WriteAsJsonAsync(new { error = DidNotAnswerMessage });
            else
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(DidNotAnswerPageHtml);
            }
            services.Audit.EccRequest(userName, accessKind, addresses.Remote, method, normalized, 502, sw.ElapsedMilliseconds);
            return;
        }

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
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(ProblemPageHtml);
        }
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

            proxyRequest.Headers.Host = destUri.IsDefaultPort
                ? destUri.Host
                : $"{destUri.Host}:{destUri.Port}";

            proxyRequest.Headers.Remove("Cookie");
            proxyRequest.Headers.Remove("Authorization");
            proxyRequest.Headers.Remove(PortalApi.EccKeyHeaderName);
            proxyRequest.Headers.Remove("Forwarded");
            proxyRequest.Headers.Remove("X-Nova-Portal");
            foreach (var h in proxyRequest.Headers.Where(h => h.Key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)).Select(h => h.Key).ToList())
                proxyRequest.Headers.Remove(h);

            proxyRequest.Headers.Remove(PortalApi.EccKeyHeaderName);
            proxyRequest.Headers.TryAddWithoutValidation(PortalApi.EccKeyHeaderName, _key);

            proxyRequest.Version = HttpVersion.Version11;
            proxyRequest.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? proxyResponse, CancellationToken cancellationToken)
        {
            if (proxyResponse is null) return true;

            // Work out the Location rewrite and the reject check BEFORE any upstream header
            // is copied. ECC headers (Content-Type, Set-Cookie, WWW-Authenticate, ...) must
            // never reach the portal's own problem page or JSON 502.
            Uri? newLoc = null;
            var bad = false;
            if (proxyResponse.Headers.Location is not null)
            {
                var loc = proxyResponse.Headers.Location;
                var eccBaseUri = new Uri(_eccBase);
                if (!loc.IsAbsoluteUri)
                {
                    if (loc.OriginalString.StartsWith("/"))
                    {
                        newLoc = new Uri("/ecc-ui" + loc.OriginalString, UriKind.Relative);
                    }
                    else
                    {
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
            }

            if (bad)
            {
                context.Items["EccBadLocation"] = true;
                return false;
            }

            var rejected = proxyResponse.StatusCode == HttpStatusCode.Unauthorized ||
                           proxyResponse.StatusCode == HttpStatusCode.Forbidden ||
                           IsLoginRedirect(proxyResponse);
            if (rejected)
            {
                context.Items["EccRejected"] = true;
                context.Items["EccUpstreamStatus"] = (int)proxyResponse.StatusCode;
                return false;
            }

            // Do not forward cookies or the upstream Location and security headers to the base copy.
            proxyResponse.Headers.Remove("Set-Cookie");
            proxyResponse.Headers.Remove("Content-Security-Policy");
            proxyResponse.Headers.Remove("X-Frame-Options");
            if (newLoc is not null)
            {
                proxyResponse.Headers.Location = newLoc;
            }

            // Copy all upstream response and content headers (Content-Type, Cache-Control, ETag, ...).
            if (!await base.TransformResponseAsync(context, proxyResponse, cancellationToken))
                return false;

            // Portal overrides, applied after the copy.
            if (proxyResponse.Headers.TryGetValues("Cache-Control", out var upstreamCache))
            {
                context.Response.Headers.Remove("Cache-Control");
                context.Response.Headers["Cache-Control"] = upstreamCache.ToArray();
            }
            // Do NOT remove Set-Cookie here: the portal's own session cookie was added to
            // context.Response by the sign-in code before forwarding, and removing it here
            // would drop it. Upstream cookies were already stripped from proxyResponse above,
            // so the base copy cannot leak them.
            context.Response.Headers.Remove("Location");
            if (newLoc is not null)
            {
                context.Response.Headers["Location"] = newLoc.ToString();
            }
            context.Response.Headers.Remove("Content-Security-Policy");
            context.Response.Headers.Remove("X-Frame-Options");
            context.Response.Headers["Content-Security-Policy"] = EccAreaCsp;
            context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";

            return true;
        }
    }
}