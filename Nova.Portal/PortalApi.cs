using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using System.Net;
using Yarp.ReverseProxy;
using Yarp.ReverseProxy.Forwarder;
using Microsoft.AspNetCore.Authentication.Negotiate;

namespace Nova.Portal;

/// <summary>Everything the web part needs, in one place so tests can swap the pieces.</summary>
public sealed record PortalServices(
    PortalSettingsStore Settings,
    PortalSessions Sessions,
    PortalAuditService Audit,
    TimeProvider Clock,
    IGroupResolver Groups,
    IEccKeyStore KeyStore,
    string AuthScheme = NegotiateDefaults.AuthenticationScheme,
    Func<HttpContext, PortalAddresses>? Addresses = null,
    TimeSpan? EccProxyActivityTimeout = null,
    Func<HttpMessageInvoker>? EccProxyInvokerFactory = null,
    ICdrKeyStore? CdrKeyStore = null);

public sealed record AccessPutGroup(string? Name);

public sealed record AccessPutRequest(
    string? EmergencyGroupName,
    List<AccessPutGroup>? AllowedDomainGroups,
    [property: System.Text.Json.Serialization.JsonPropertyName("confirmLockout")] bool ConfirmLockout = false);

public static class PortalApi
{
    public const string HeaderName = "X-Nova-Portal";
    public const string EccKeyHeaderName = "X-Nova-Portal-Key";
    public const string DeniedMessage = "You are not a member of an allowed group.";
    public const string SignInMessage = "Sign in with your Windows account.";

    private const string ContentSecurityPolicy =
        "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    private sealed record Gate(PortalSession? Session, AccessDecision Decision, AccessContext Context);

    public static void Configure(WebApplicationBuilder builder, PortalServices services)
    {
        builder.Services.AddSingleton(services);
        builder.Services.AddSingleton<HttpMessageInvoker>(_ => EccProxy.CreateInvoker());
        builder.Services.AddReverseProxy();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = PortalLimits.MaxBodyBytes;
        });
    }

    public static void Map(WebApplication app)
    {
        var services = app.Services.GetRequiredService<PortalServices>();

        app.UseExceptionHandler(handler => handler.Run(async context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new { error = "Unexpected error. See the service log." });
        }));

        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cache-Control"] = "no-store";
            await next();
        });

        app.UseAuthentication();

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Value == "/ecc-ui")
            {
                var query = context.Request.QueryString.Value ?? "";
                context.Response.Redirect("/ecc-ui/" + query, permanent: false);
                return;
            }
            if (context.Request.Path.Value == "/cdr-ui")
            {
                var query = context.Request.QueryString.Value ?? "";
                context.Response.Redirect("/cdr-ui/" + query, permanent: false);
                return;
            }
            await next();
        });

        // ---- helpers ----

        PortalAddresses AddressesFor(HttpContext context) =>
            services.Addresses?.Invoke(context)
            ?? new PortalAddresses(context.Connection.RemoteIpAddress, context.Connection.LocalIpAddress);

        static IResult Error(int status, string message) =>
            Results.Json(new { error = message }, statusCode: status);

        static string Version() => typeof(PortalApi).Assembly.GetName().Version?.ToString() ?? "0.0.0";

        static object StateOf(PortalSettings settings) => new
        {
            emergencyGroupName = settings.EmergencyGroupName,
            emergencyGroupSid = settings.EmergencyGroupSid,
            allowedDomainGroups = settings.AllowedDomainGroups.Select(g => new { name = g.Name, sid = g.Sid })
        };

        static IResult? BadHeader(HttpContext context)
        {
            if (!context.Request.Headers.TryGetValue(HeaderName, out var value) || value.ToString() != "1")
                return Error(StatusCodes.Status403Forbidden, "The request is missing the " + HeaderName + " header.");
            return null;
        }

        static async Task<T?> ReadBodyAsync<T>(HttpContext context) where T : class
        {
            try { return await context.Request.ReadFromJsonAsync<T>(context.RequestAborted); }
            catch (JsonException) { return null; }
            catch (BadHttpRequestException) { return null; }
        }

        async Task<bool> ServeAsync(HttpContext context, string name)
        {
            var assembly = typeof(PortalApi).Assembly;
            await using var stream = assembly.GetManifestResourceStream("Nova.Portal.wwwroot." + name);
            if (stream is null) return false;

            context.Response.ContentType = name.EndsWith(".css", StringComparison.Ordinal)
                ? "text/css; charset=utf-8"
                : name.EndsWith(".js", StringComparison.Ordinal)
                    ? "text/javascript; charset=utf-8"
                    : name.EndsWith(".png", StringComparison.Ordinal)
                        ? "image/png"
                        : "text/html; charset=utf-8";
            await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
            return true;
        }

        async Task<Gate> EnterAsync(HttpContext context)
        {
            var addresses = AddressesFor(context);
            var principal = PortalPrincipal.Build(context, addresses);
            var settings = services.Settings.Current;
            var cookie = context.Request.Cookies[PortalSessions.CookieName];

            // A session is only accepted from a connection that Windows sign-in has authenticated.
            var session = principal.IsAuthenticated ? services.Sessions.Touch(cookie) : null;
            if (session is not null && !string.Equals(session.UserName, principal.UserName, StringComparison.OrdinalIgnoreCase))
            {
                services.Sessions.End(cookie);
                session = null;
            }

            if (!principal.IsAuthenticated)
                await context.ChallengeAsync(services.AuthScheme);

            var accessContext = session is null
                ? principal
                : principal with { UserName = session.UserName, GroupSids = session.Sids };

            var decision = AccessEvaluator.Evaluate(accessContext, AccessSettings.From(settings));

            if (session is null && principal.IsAuthenticated && decision.Allowed)
            {
                var token = services.Sessions.Start(accessContext.UserName, accessContext.GroupSids);
                context.Response.Cookies.Append(PortalSessions.CookieName, token, PortalCookies.Options(context.Request.IsHttps));
                services.Audit.Signin(accessContext.UserName, decision.Kind, addresses.Remote);
                session = new PortalSession(token, accessContext.UserName, accessContext.GroupSids.ToList());
            }

            if (!decision.Allowed && principal.IsAuthenticated)
                services.Audit.Refused(accessContext.UserName, decision.Kind, addresses.Remote);

            return new Gate(session, decision, accessContext);
        }

        static IResult ApiRefuse(Gate gate) =>
            gate.Context.IsAuthenticated
                ? Error(StatusCodes.Status403Forbidden, DeniedMessage)
                : Error(StatusCodes.Status401Unauthorized, SignInMessage);

        async Task PublicPageAsync(HttpContext context, string name)
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            if (!await ServeAsync(context, name)) context.Response.StatusCode = StatusCodes.Status404NotFound;
        }

        async Task ProtectedPageAsync(HttpContext context)
        {
            var gate = await EnterAsync(context);
            if (gate.Decision.Allowed)
            {
                context.Response.StatusCode = StatusCodes.Status200OK;
                if (!await ServeAsync(context, "index.html")) context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.StatusCode = gate.Context.IsAuthenticated
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status401Unauthorized;
            await ServeAsync(context, "denied.html");
        }

        // ---- pages ----

        app.MapGet("/favicon.ico", () => Results.NoContent());
        app.MapGet("/login.html", (HttpContext context) => PublicPageAsync(context, "login.html"));
        app.MapGet("/denied.html", (HttpContext context) => PublicPageAsync(context, "denied.html"));
        app.MapGet("/portal.css", (HttpContext context) => PublicPageAsync(context, "portal.css"));
        app.MapGet("/portal.js", (HttpContext context) => PublicPageAsync(context, "portal.js"));
        app.MapGet("/nova.css", (HttpContext context) => PublicPageAsync(context, "nova.css"));
        app.MapGet("/theme.js", (HttpContext context) => PublicPageAsync(context, "theme.js"));
        app.MapGet("/logo.png", (HttpContext context) => PublicPageAsync(context, "logo.png"));
        app.MapGet("/", (HttpContext context) => ProtectedPageAsync(context));
        app.MapGet("/index.html", (HttpContext context) => ProtectedPageAsync(context));

        // ---- ecc proxy ----

        app.Map("/ecc-ui/{**path}", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed)
            {
                if (!gate.Context.IsAuthenticated)
                {
                    await context.ChallengeAsync(services.AuthScheme);
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ServeAsync(context, "denied.html");
                return;
            }

            var timeout = services.EccProxyActivityTimeout ?? TimeSpan.FromSeconds(130);
            await EccProxy.ForwardAsync(context, services, timeout,
                gate.Context.UserName, gate.Decision.Kind);
        });

        // ---- cdr proxy ----

        app.Map("/cdr-ui/{**path}", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed)
            {
                if (!gate.Context.IsAuthenticated)
                {
                    await context.ChallengeAsync(services.AuthScheme);
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ServeAsync(context, "denied.html");
                return;
            }

            var timeout = services.EccProxyActivityTimeout ?? TimeSpan.FromSeconds(130);
            await CdrProxy.ForwardAsync(context, services, timeout,
                gate.Context.UserName, gate.Decision.Kind);
        });

        // ---- api ----

        app.MapGet("/api/portal/state", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);

            return Results.Json(new
            {
                user = gate.Context.UserName,
                kind = PortalAudit.KindName(gate.Decision.Kind),
                version = Version()
            });
        });

        app.MapPost("/api/portal/logout", (HttpContext context) =>
        {
            if (BadHeader(context) is { } bad) return bad;

            var addresses = AddressesFor(context);
            var cookie = context.Request.Cookies[PortalSessions.CookieName];
            var session = services.Sessions.Touch(cookie);
            if (session is not null)
            {
                var decision = AccessEvaluator.Evaluate(
                    new AccessContext(true, session.UserName, session.Sids, addresses.Remote, addresses.Local),
                    AccessSettings.From(services.Settings.Current));
                services.Audit.Signout(session.UserName, decision.Kind, addresses.Remote);
                services.Sessions.End(cookie);
            }

            context.Response.Cookies.Delete(PortalSessions.CookieName, new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Strict
            });
            return Results.NoContent();
        });

        app.MapGet("/api/portal/access", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);

            return Results.Json(StateOf(services.Settings.Current));
        });

        app.MapPut("/api/portal/access", async (HttpContext context) =>
        {
            if (BadHeader(context) is { } bad) return bad;
            if (!context.Request.HasJsonContentType()) return Error(StatusCodes.Status415UnsupportedMediaType, "Send JSON.");

            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);

            var body = await ReadBodyAsync<AccessPutRequest>(context);
            if (body is null) return Error(StatusCodes.Status400BadRequest, "The request is not valid JSON.");

            var current = services.Settings.Current;
            var candidate = new PortalSettings
            {
                Port = current.Port,
                ListenAddress = current.ListenAddress,
                CertificateThumbprint = current.CertificateThumbprint,
                EmergencyGroupName = (body.EmergencyGroupName ?? current.EmergencyGroupName).Trim(),
                EmergencyGroupSid = current.EmergencyGroupSid,
                AllowedDomainGroups = new List<GroupEntry>()
            };

            if (candidate.EmergencyGroupName.Length == 0)
                return Error(StatusCodes.Status400BadRequest, "Enter the emergency group name.");

            var emergency = await services.Groups.ResolveAsync(candidate.EmergencyGroupName, context.RequestAborted);
            if (!emergency.Ok)
                return Error(StatusCodes.Status400BadRequest, emergency.Error ?? "The emergency group was not found.");
            candidate.EmergencyGroupSid = emergency.Sid!;

            var names = (body.AllowedDomainGroups ?? new List<AccessPutGroup>())
                .Select(g => (g?.Name ?? "").Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (names.Count > PortalLimits.MaxGroups)
                return Error(StatusCodes.Status400BadRequest, $"At most {PortalLimits.MaxGroups} groups can be allowed.");

            foreach (var name in names)
            {
                var resolution = await services.Groups.ResolveAsync(name, context.RequestAborted);
                if (!resolution.Ok)
                    return Error(StatusCodes.Status400BadRequest, resolution.Error ?? $"The name '{name}' was not found.");
                if (candidate.AllowedDomainGroups.Any(g => string.Equals(g.Sid, resolution.Sid, StringComparison.OrdinalIgnoreCase)))
                    continue;
                candidate.AllowedDomainGroups.Add(new GroupEntry(name, resolution.Sid!));
            }

            var guard = AccessChangeGuard.CheckWithConfirmation(gate.Context, AccessSettings.From(current), AccessSettings.From(candidate), body.ConfirmLockout);
            if (!guard.Allowed)
            {
                if (guard.Confirmable)
                    return Results.Json(new { error = guard.Message, confirmable = true }, statusCode: StatusCodes.Status409Conflict);
                return Error(StatusCodes.Status409Conflict, guard.Message ?? AccessChangeGuard.LockOutMessage);
            }

            try
            {
                services.Settings.Save(candidate);
            }
            catch (InvalidDataException e)
            {
                return Error(StatusCodes.Status400BadRequest, e.Message);
            }

            services.Audit.AccessChanged(gate.Context.UserName, gate.Decision.Kind, AddressesFor(context).Remote,
                current.AllowedDomainGroups.Select(g => g.Name).ToList(),
                candidate.AllowedDomainGroups.Select(g => g.Name).ToList());

            return Results.Json(StateOf(candidate));
        });

        // ---- ecc key / status / settings ----

        app.MapPost("/api/portal/ecc/key", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            if (BadHeader(context) is { } bad) return bad;
            if (!context.Request.HasJsonContentType()) return Error(StatusCodes.Status415UnsupportedMediaType, "Send JSON.");

            var key = EccKeyStore.GenerateKey();
            services.KeyStore.SetKey(key);

            services.Audit.EccKeyGenerated(gate.Context.UserName, gate.Decision.Kind, AddressesFor(context).Remote);

            context.Response.Headers["Cache-Control"] = "no-store";
            return Results.Json(new { key });
        });

        app.MapGet("/api/portal/ecc/status", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);

            var key = services.KeyStore.GetKey();
            if (string.IsNullOrEmpty(key))
                return Results.Json(new { state = "no-key" });

            // call ECC /api/ping with key, 3s timeout
            var settings = services.Settings.Current;
            if (PortalSettingsStore.ValidateEccBaseUrl(settings.EccBaseUrl, out var normalized) is not null)
                return Results.Json(new { state = "unreachable" });

            var eccBase = normalized!;
            try
            {
                var invoker = EccProxy.GetOrCreateInvoker(services, context);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                var req = new HttpRequestMessage(HttpMethod.Get, eccBase.TrimEnd('/') + "/api/ping");
                req.Headers.TryAddWithoutValidation(PortalApi.EccKeyHeaderName, key);
                using var resp = await invoker.SendAsync(req, cts.Token);
                if (resp.StatusCode == HttpStatusCode.Unauthorized ||
                    resp.StatusCode == HttpStatusCode.Forbidden ||
                    EccProxy.IsLoginRedirect(resp))
                    return Results.Json(new { state = "key-rejected" });
                if (!resp.IsSuccessStatusCode)
                    return Results.Json(new { state = "unreachable" });
                using var doc = await System.Text.Json.JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
                var root = doc.RootElement;
                var product = root.TryGetProperty("product", out var p) ? p.GetString() : null;
                var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;
                return Results.Json(new { state = "connected", product, version });
            }
            catch
            {
                return Results.Json(new { state = "unreachable" });
            }
        });

        app.MapGet("/api/portal/ecc/settings", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            return Results.Json(new { eccBaseUrl = services.Settings.Current.EccBaseUrl });
        });

        app.MapPut("/api/portal/ecc/settings", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            if (BadHeader(context) is { } bad) return bad;
            if (!context.Request.HasJsonContentType()) return Error(StatusCodes.Status415UnsupportedMediaType, "Send JSON.");

            using var doc = await System.Text.Json.JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var url = doc.RootElement.TryGetProperty("eccBaseUrl", out var u) ? u.GetString() : null;

            if (PortalSettingsStore.ValidateEccBaseUrl(url, out var normalized) is string err)
                return Error(StatusCodes.Status400BadRequest, err);

            var current = services.Settings.Current;
            var oldUrl = current.EccBaseUrl;
            services.Settings.Update(s => s.EccBaseUrl = normalized!);
            services.Audit.EccSettingsChanged(gate.Context.UserName, gate.Decision.Kind, AddressesFor(context).Remote, oldUrl, normalized!);

            return Results.Json(new { eccBaseUrl = normalized });
        });

        // ---- cdr key / status / settings ----

        app.MapPost("/api/portal/cdr/key", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            if (BadHeader(context) is { } bad) return bad;
            if (!context.Request.HasJsonContentType()) return Error(StatusCodes.Status415UnsupportedMediaType, "Send JSON.");
            if (services.CdrKeyStore is null) return Error(StatusCodes.Status503ServiceUnavailable, CdrProxy.NotConnectedMessage);

            var key = CdrKeyStore.GenerateKey();
            services.CdrKeyStore.SetKey(key);

            services.Audit.CdrKeyGenerated(gate.Context.UserName, gate.Decision.Kind, AddressesFor(context).Remote);

            context.Response.Headers["Cache-Control"] = "no-store";
            return Results.Json(new { key });
        });

        app.MapGet("/api/portal/cdr/status", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);

            var key = services.CdrKeyStore?.GetKey();
            if (string.IsNullOrEmpty(key))
                return Results.Json(new { state = "no-key" });

            var settings = services.Settings.Current;
            if (PortalSettingsStore.ValidateCdrBaseUrl(settings.CdrBaseUrl, out var normalized) is not null)
                return Results.Json(new { state = "unreachable" });

            var cdrBase = normalized!;
            try
            {
                var invoker = EccProxy.GetOrCreateInvoker(services, context);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                cts.CancelAfter(TimeSpan.FromSeconds(3));
                var req = new HttpRequestMessage(HttpMethod.Get, cdrBase.TrimEnd('/') + "/api/state");
                req.Headers.TryAddWithoutValidation(EccKeyHeaderName, key);
                using var resp = await invoker.SendAsync(req, cts.Token);
                if (resp.StatusCode == HttpStatusCode.Unauthorized ||
                    resp.StatusCode == HttpStatusCode.Forbidden)
                    return Results.Json(new { state = "key-rejected" });
                if (!resp.IsSuccessStatusCode)
                    return Results.Json(new { state = "unreachable" });

                using var doc = await System.Text.Json.JsonDocument.ParseAsync(
                    await resp.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
                var root = doc.RootElement;
                var setupRequired = root.TryGetProperty("setupRequired", out var sr) && sr.ValueKind == System.Text.Json.JsonValueKind.True;
                if (setupRequired) return Results.Json(new { state = "not-set-up" });
                var signedIn = root.TryGetProperty("signedIn", out var si) && si.ValueKind == System.Text.Json.JsonValueKind.True;
                return Results.Json(new { state = signedIn ? "connected" : "key-rejected" });
            }
            catch
            {
                return Results.Json(new { state = "unreachable" });
            }
        });

        app.MapGet("/api/portal/cdr/settings", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            return Results.Json(new { cdrBaseUrl = services.Settings.Current.CdrBaseUrl });
        });

        app.MapPut("/api/portal/cdr/settings", async (HttpContext context) =>
        {
            var gate = await EnterAsync(context);
            if (!gate.Decision.Allowed) return ApiRefuse(gate);
            if (BadHeader(context) is { } bad) return bad;
            if (!context.Request.HasJsonContentType()) return Error(StatusCodes.Status415UnsupportedMediaType, "Send JSON.");

            using var doc = await System.Text.Json.JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var url = doc.RootElement.TryGetProperty("cdrBaseUrl", out var u) ? u.GetString() : null;

            if (PortalSettingsStore.ValidateCdrBaseUrl(url, out var normalized) is string err)
                return Error(StatusCodes.Status400BadRequest, err);

            var oldUrl = services.Settings.Current.CdrBaseUrl;
            services.Settings.Update(s => s.CdrBaseUrl = normalized!);
            services.Audit.CdrSettingsChanged(gate.Context.UserName, gate.Decision.Kind, AddressesFor(context).Remote, oldUrl, normalized!);

            return Results.Json(new { cdrBaseUrl = normalized });
        });
    }
}
