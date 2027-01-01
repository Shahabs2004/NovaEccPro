using System.Data.Common;
using System.Net;
using System.Reflection;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Cucm;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

/// <summary>Everything the web part needs, in one place so tests can swap the pieces.</summary>
public sealed record AppServices(
    SettingsStore Settings,
    ICallSource Calls,
    IExtensionSource Extensions,
    ImportStatus Import,
    TimeProvider Clock,
    DirectorySync Directory,
    Func<AxlSettings, CancellationToken, Task<string>> AxlTest,
    Func<HttpContext, IPAddress?>? RemoteAddress = null);

public sealed record SetupRequest(string? Password, string? ConnectionString);
public sealed record LoginRequest(string? Password);
public sealed record ConnectionRequest(string? ConnectionString);
public sealed record PortalKeyRequest(string? Key);
public sealed record PasswordChangeRequest(string? CurrentPassword, string? NewPassword);

public sealed record CallRow(
    string Time, string Calling, string OriginalCalled, string FinalCalled, string LastRedirect,
    string CallingName, string CallingDepartment, string OriginalCalledName, string CalledName,
    string CalledDepartment, string RedirectName, string Kind,
    string CallingUser, string CalledUser, string Direction, int DurationSeconds, string Duration,
    bool Answered, bool Forwarded, bool Conference, bool SystemAttempt, string CallKey, string Pkid);

public static class Api
{
    public const int MaxBodyBytes = 64 * 1024;
    private const int MaxConnectionStringLength = 2000;
    private static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(10);

    public static void Configure(WebApplicationBuilder builder, AppServices services)
    {
        builder.Services.AddSingleton(services);
        builder.Services.AddSingleton(new SessionStore(services.Clock));
        builder.Services.AddSingleton(new LoginLimiter(services.Clock));
        builder.Services.AddSingleton<PortalKeyGate>();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxBodyBytes;
        });
    }

    public static void Map(WebApplication app)
    {
        var services = app.Services.GetRequiredService<AppServices>();
        var sessions = app.Services.GetRequiredService<SessionStore>();
        var limiter = app.Services.GetRequiredService<LoginLimiter>();
        var keyGate = app.Services.GetRequiredService<PortalKeyGate>();
        var log = app.Logger;

        app.UseExceptionHandler(handler => handler.Run(async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await ctx.Response.WriteAsJsonAsync(new { error = "Unexpected error. See the service log." });
        }));

        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Content-Security-Policy"] = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            h["Cache-Control"] = "no-store";
            await next();
        });

        ExtensionApi.Map(app, services.Extensions, Guard, log);
        AxlApi.Map(app, services, Guard);
        CallExport.Map(app, services, Guard, log);
        RankingsApi.Map(app, services, Guard, log);
        MapPage(app);

        IPAddress? Remote(HttpContext ctx) => services.RemoteAddress?.Invoke(ctx) ?? ctx.Connection.RemoteIpAddress;

        bool PortalKeyAllowed(HttpContext ctx)
        {
            var provided = ctx.Request.Headers.TryGetValue(PortalKeyGate.HeaderName, out var value)
                ? value.ToString()
                : null;
            return keyGate.IsPortalAuthenticated(provided, services.Settings.Current.Security.PortalKeyHash, Remote(ctx));
        }

        // Returns the answer to send instead when the request may not go on, or null when it may.
        // Order: not set up (503), then a valid portal key, then a session cookie.
        IResult? Guard(HttpContext ctx)
        {
            if (!services.Settings.Current.IsSetUp)
                return Error(503, "Setup has not been run. Open this page on the server itself and choose a password.");

            if (PortalKeyAllowed(ctx)) return null;

            return sessions.IsValid(ctx.Request.Cookies[SessionStore.CookieName])
                ? null
                : Error(401, "Sign in first.");
        }

        app.MapGet("/api/state", (HttpContext ctx) =>
        {
            var settings = services.Settings.Current;
            var clock = ClockFor(settings, out _);
            // Not set up: no one is signed in, not even the portal.
            var sessionValid = sessions.IsValid(ctx.Request.Cookies[SessionStore.CookieName]);
            var portalKeyValid = settings.IsSetUp && PortalKeyAllowed(ctx);
            var signedIn = settings.IsSetUp && (sessionValid || portalKeyValid);
            return Results.Json(new
            {
                setupRequired = !settings.IsSetUp,
                signedIn,
                viaPortal = portalKeyValid && !sessionValid,
                calendar = settings.Calendar.ToString(),
                timeZone = settings.TimeZoneId,
                today = clock.Format(services.Clock.GetUtcNow().UtcDateTime)[..10]
            });
        });

        app.MapGet("/api/setup", (HttpContext ctx) =>
        {
            if (ctx.Request.Headers.ContainsKey(PortalKeyGate.HeaderName))
                return Error(403, "Setup is only allowed on the server itself (http://localhost).");
            if (!IsLocalRequest(ctx, Remote(ctx)))
                return Error(403, "Setup is only allowed on the server itself (http://localhost).");

            var current = services.Settings.Current;
            var suggestion = current.IsSetUp ? null : services.Settings.SuiteSuggestion;
            return Results.Json(new
            {
                connectionString = suggestion is null ? "" : SuggestedConnectionString(suggestion)
            });
        });

        app.MapPost("/api/setup", async (HttpContext ctx) =>
        {
            if (ctx.Request.Headers.ContainsKey(PortalKeyGate.HeaderName))
                return Error(403, "Setup is only allowed on the server itself (http://localhost).");
            if (!IsLocalRequest(ctx, Remote(ctx)))
                return Error(403, "Setup is only allowed on the server itself (http://localhost).");
            if (!ctx.Request.HasJsonContentType()) return Error(415, "Send JSON.");
                        if (services.Settings.Current.PasswordHash.Length > 0) return Error(409, "Setup has already been done.");

            var body = await ReadBody<SetupRequest>(ctx);
            if (body is null) return Error(400, "The request is not valid JSON.");

            var password = body.Password ?? "";
            if (password.Length < PasswordHasher.MinLength)
                return Error(400, $"The password needs at least {PasswordHasher.MinLength} characters.");
            if (password.Length > PasswordHasher.MaxLength)
                return Error(400, $"The password can have at most {PasswordHasher.MaxLength} characters.");

            var connection = (body.ConnectionString ?? "").Trim();
            if (connection.Length > 0 && ConnectionProblem(connection) is string problem) return Error(400, problem);

            var hash = PasswordHasher.Hash(password);
            services.Settings.Update(s =>
            {
                s.PasswordHash = hash;
                if (connection.Length > 0)
                    s.ConnectionStringProtected = services.Settings.Protector.Protect(connection);
            });

            sessions.EndAll();
            SignIn(ctx, sessions);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/login", async (HttpContext ctx) =>
        {
            if (!ctx.Request.HasJsonContentType()) return Error(415, "Send JSON.");

            var key = LoginLimiter.KeyFor(Remote(ctx));
            if (limiter.WaitFor(key) is TimeSpan wait)
            {
                ctx.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
                return Error(429, "Too many wrong passwords. Wait a few minutes and try again.");
            }

            var body = await ReadBody<LoginRequest>(ctx);
            if (body is null) return Error(400, "The request is not valid JSON.");

            if (!PasswordHasher.Verify(body.Password, services.Settings.Current.PasswordHash))
            {
                limiter.Failed(key);
                return Error(401, "Wrong password.");
            }

            limiter.Succeeded(key);
            SignIn(ctx, sessions);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/logout", (HttpContext ctx) =>
        {
            sessions.End(ctx.Request.Cookies[SessionStore.CookieName]);
            ctx.Response.Cookies.Delete(SessionStore.CookieName, new CookieOptions { Path = "/" });
            return Results.NoContent();
        });

        // The portal key itself can only be read or changed with a real session cookie on this
        // page. A portal-authenticated request gets 403, so the portal proxy can never change it.
        IResult? NeedsRealSession(HttpContext ctx) =>
            sessions.IsValid(ctx.Request.Cookies[SessionStore.CookieName])
                ? null
                : Error(403, "Sign in on the CDR page to change the portal key.");

        app.MapGet("/api/portal/key", (HttpContext ctx) =>
        {
            if (NeedsRealSession(ctx) is { } refused) return refused;

            return Results.Json(new { set = services.Settings.Current.Security.PortalKeyHash.Length > 0 });
        });

        app.MapPost("/api/portal/key", async (HttpContext ctx) =>
        {
            if (NeedsRealSession(ctx) is { } refused) return refused;
            if (!ctx.Request.HasJsonContentType()) return Error(415, "Send JSON.");

            var body = await ReadBody<PortalKeyRequest>(ctx);
            if (body is null) return Error(400, "The request is not valid JSON.");

            var key = (body.Key ?? "").Trim();
            if (key.Length < PortalKeyGate.MinKeyLength || key.Length > PortalKeyGate.MaxKeyLength ||
                key.Any(char.IsWhiteSpace))
                return Error(400, $"The portal key must be {PortalKeyGate.MinKeyLength} to {PortalKeyGate.MaxKeyLength} characters, with no whitespace.");

            services.Settings.Update(s => s.Security.PortalKeyHash = PortalKeyGate.HashKey(key));
            log.LogInformation("Portal key set");
            return Results.Json(new { ok = true });
        });

        app.MapDelete("/api/portal/key", (HttpContext ctx) =>
        {
            if (NeedsRealSession(ctx) is { } refused) return refused;

            services.Settings.Update(s => s.Security.PortalKeyHash = string.Empty);
            log.LogInformation("Portal key cleared");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/password", async (HttpContext ctx) =>
        {
            if (!sessions.IsValid(ctx.Request.Cookies[SessionStore.CookieName]))
            {
                if (ctx.Request.Headers.ContainsKey(PortalKeyGate.HeaderName))
                    return Error(403, "Sign in on the CDR page to change the password.");
                return Error(401, "Sign in first.");
            }

            if (!ctx.Request.HasJsonContentType()) return Error(415, "Send JSON.");

            var remoteKey = LoginLimiter.KeyFor(Remote(ctx));
            if (limiter.WaitFor(remoteKey) is TimeSpan wait)
            {
                ctx.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
                return Error(429, "Too many wrong passwords. Wait a few minutes and try again.");
            }

            var body = await ReadBody<PasswordChangeRequest>(ctx);
            if (body is null) return Error(400, "The request is not valid JSON.");

            var currentPassword = body.CurrentPassword ?? "";
            if (!PasswordHasher.Verify(currentPassword, services.Settings.Current.PasswordHash))
            {
                limiter.Failed(remoteKey);
                return Error(403, "Wrong password.");
            }

            var newPassword = body.NewPassword ?? "";
            if (newPassword.Length < PasswordHasher.MinLength)
                return Error(400, $"The password needs at least {PasswordHasher.MinLength} characters.");
            if (newPassword.Length > PasswordHasher.MaxLength)
                return Error(400, $"The password can have at most {PasswordHasher.MaxLength} characters.");
            if (newPassword == currentPassword)
                return Error(400, "The new password must differ from the current one.");
            if (newPassword == PasswordHasher.DefaultPassword)
                return Error(400, "The new password cannot be the built-in default password.");

            limiter.Succeeded(remoteKey);
            var hash = PasswordHasher.Hash(newPassword);
            services.Settings.Update(s => s.PasswordHash = hash);
            sessions.EndAll();
            SignIn(ctx, sessions);
            log.LogInformation("Admin password changed");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/connection", async (HttpContext ctx) =>
        {
            if (Guard(ctx) is { } refused) return refused;
            if (!ctx.Request.HasJsonContentType()) return Error(415, "Send JSON.");

            var body = await ReadBody<ConnectionRequest>(ctx);
            if (body is null) return Error(400, "The request is not valid JSON.");

            var connection = (body.ConnectionString ?? "").Trim();
            if (connection.Length == 0) return Error(400, "Enter a connection string.");
            if (ConnectionProblem(connection) is string problem) return Error(400, problem);

            services.Settings.Update(s => s.ConnectionStringProtected = services.Settings.Protector.Protect(connection));
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/calls", async (HttpContext ctx) =>
        {
            if (Guard(ctx) is { } refused) return refused;

            var settings = services.Settings.Current;
            var clock = ClockFor(settings, out _);

            CallQueryResult result;
            IReadOnlyDictionary<string, Extension> names;
            try
            {
                // The same preparation the Excel export uses, so the two can never disagree.
                var selection = await CallSelection.PrepareAsync(
                    ctx.Request.Query, settings.Numbering, clock, services.Extensions, ctx.RequestAborted);
                if (selection.MatchesNothing)
                {
                    result = new CallQueryResult(selection.Query, new CallPage(0, Array.Empty<CdrRecord>()));
                    names = new Dictionary<string, Extension>();
                }
                else
                {
                    result = new CallQueryResult(selection.Query,
                        await services.Calls.SearchAsync(selection.Query, settings.Numbering, ctx.RequestAborted));
                    names = await services.Extensions.GetAsync(NumbersOf(result.Page.Rows), ctx.RequestAborted);
                }
            }
            catch (BadRequestException e) { return Error(400, e.Message); }
            catch (StorageNotConfiguredException e) { return Error(503, e.Message); }
            catch (Exception e) when (e is DbException or TimeoutException)
            {
                log.LogWarning(e, "Call search could not reach the database");
                return Error(503, "The database is not reachable. Try again in a moment.");
            }

            var classifier = new CallClassifier(settings.Numbering);
            return Results.Json(new
            {
                total = result.Page.Total,
                page = result.Query.Page,
                pageSize = result.Query.PageSize,
                rows = result.Page.Rows.Select(r => ToRow(r, clock, classifier, names)).ToList()
            });
        });

        app.MapGet("/api/departments", async (HttpContext ctx) =>
        {
            if (Guard(ctx) is { } refused) return refused;

            try { return Results.Json(await services.Extensions.DepartmentsAsync(ctx.RequestAborted)); }
            catch (StorageNotConfiguredException e) { return Error(503, e.Message); }
            catch (Exception e) when (e is DbException or TimeoutException)
            {
                log.LogWarning(e, "Departments could not be read");
                return Error(503, "The database is not reachable. Try again in a moment.");
            }
        });

        app.MapGet("/api/status", (HttpContext ctx) =>
        {
            if (Guard(ctx) is { } refused) return refused;

            var settings = services.Settings.Current;
            var clock = ClockFor(settings, out var zoneKnown);
            var import = services.Import.Snapshot();
            var warnings = new List<string>();
            if (!zoneKnown) warnings.Add($"Time zone '{settings.TimeZoneId}' is not known on this machine; UTC is used.");
            if (services.Settings.ConnectionString.Length == 0)
                warnings.Add("No database connection is stored (or it was stored on another machine). Imports are paused.");

            var stuck = StuckFiles(settings.IncomingFolder, services.Clock.GetUtcNow(), warnings);
            var failedFiles = CountFailed(settings.FailedFolder, warnings);

            string? Show(DateTimeOffset? t) => t is null ? null : clock.Format(t.Value.UtcDateTime);
            return Results.Json(new
            {
                configured = import.Configured,
                lastScan = Show(import.LastScanUtc),
                lastImported = import.LastImported,
                lastFailed = import.LastFailed,
                lastWaiting = import.LastWaiting,
                totalImported = import.TotalImported,
                totalFailed = import.TotalFailed,
                lastError = import.LastError,
                lastErrorAt = Show(import.LastErrorUtc),
                stuckFiles = stuck,
                failedFiles,
                recentFailed = RecentFailed(settings.FailedFolder),
                directory = DirectoryStatus(services.Directory.Status, clock),
                warnings
            });
        });
    }

    internal static object DirectoryStatus(SyncStatus s, ReportClock clock) => new
    {
        lastSync = s.LastSuccessUtc is null ? null : clock.Format(s.LastSuccessUtc.Value.UtcDateTime),
        lastAttempt = s.LastAttemptUtc is null ? null : clock.Format(s.LastAttemptUtc.Value.UtcDateTime),
        rows = s.Rows, error = s.Error, running = s.Running
    };

    /// <summary>Builds the prefill connection string from a suite suggestion. Uses Integrated Security only.</summary>
    private static string SuggestedConnectionString(SuiteSuggestion suggestion)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
        {
            DataSource = suggestion.Server,
            InitialCatalog = suggestion.Database,
            IntegratedSecurity = true,
            Encrypt = suggestion.Encrypt,
            TrustServerCertificate = suggestion.TrustServerCertificate,
        };

        return builder.ConnectionString
            .Replace("Data Source=", "Server=", StringComparison.Ordinal)
            .Replace("Initial Catalog=", "Database=", StringComparison.Ordinal)
            .Replace("Trust Server Certificate=", "TrustServerCertificate=", StringComparison.Ordinal);
    }

    /// <summary>Null when the text is a well-formed SQL Server connection string that names a server and a database.</summary>
    public static string? ConnectionProblem(string connection)
    {
        if (connection.Length > MaxConnectionStringLength) return "The connection string is too long.";

        try
        {
            var parsed = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
            if (parsed.DataSource.Length == 0) return "The connection string has no Server (Data Source).";

            // The importer creates this database when it is missing, but it cannot guess a name.
            return parsed.InitialCatalog.Length == 0 ? "The connection string has no Database (Initial Catalog), for example Database=NovaCdr." : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return "The connection string is not valid: " + e.Message;
        }
    }

    private sealed record CallQueryResult(Core.Data.CallQuery Query, Core.Data.CallPage Page);

    /// <summary>Setup must come from the server's own screen: loopback and not through a proxy.</summary>
    public static bool IsLocalRequest(HttpContext ctx, IPAddress? remote)
    {
        if (remote is null) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();

        return IPAddress.IsLoopback(remote)
            && !ctx.Request.Headers.ContainsKey("X-Forwarded-For")
            && !ctx.Request.Headers.ContainsKey("Forwarded");
    }

    public static ReportClock ClockFor(AppSettings settings, out bool zoneKnown)
    {
        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZoneId);
            zoneKnown = true;
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.Utc;
            zoneKnown = false;
        }

        return new ReportClock(zone, settings.Calendar);
    }

    private static List<string> NumbersOf(IEnumerable<CdrRecord> rows) =>
        rows.SelectMany(r => new[] { r.Calling, r.OriginalCalled, r.FinalCalled, r.LastRedirect })
            .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToList();

    private static CallRow ToRow(CdrRecord r, ReportClock clock, CallClassifier classifier,
        IReadOnlyDictionary<string, Extension> names)
    {
        Extension? Find(string dn) => dn.Length > 0 && names.TryGetValue(dn, out var e) ? e : null;
        var calling = Find(r.Calling);
        var original = Find(r.OriginalCalled);
        var called = Find(r.FinalCalled);
        var redirect = Find(r.LastRedirect);

        var span = TimeSpan.FromSeconds(r.DurationSeconds);
        return new CallRow(
            clock.Format(r.OriginationUtc), r.Calling, r.OriginalCalled, r.FinalCalled, r.LastRedirect,
            calling?.Name ?? "", calling?.Department ?? "", original?.Name ?? "", called?.Name ?? "",
            called?.Department ?? "", redirect?.Name ?? "", called?.Kind ?? "",
            r.CallingUser, r.CalledUser, classifier.GetDirection(r.Calling, r.FinalCalled).ToString(),
            r.DurationSeconds, $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}",
            r.ConnectUtc is not null, classifier.IsForwarded(r), classifier.IsConference(r),
            classifier.IsSystemAttempt(r), $"{r.ClusterId}-{r.CallManagerId}-{r.CallId}", r.Pkid);
    }

    private static List<object> StuckFiles(string folder, DateTimeOffset now, List<string> warnings)
    {
        var result = new List<object>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder).Take(1000))
            {
                var info = new FileInfo(path);
                var age = now - new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                if (age >= StuckAfter && result.Count < 50)
                    result.Add(new { name = info.Name, bytes = info.Length, ageMinutes = (int)age.TotalMinutes });
            }
        }
        catch (DirectoryNotFoundException) { /* nothing has arrived yet */ }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add("The incoming folder cannot be read: " + e.Message);
        }

        return result;
    }

    private static List<object> RecentFailed(string folder)
    {
        var result = new List<object>();
        try
        {
            var files = new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => !f.Name.EndsWith(".error.txt", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(10);

            foreach (var file in files)
            {
                var reason = "";
                try
                {
                    using var reader = new StreamReader(file.FullName + ".error.txt");
                    var buffer = new char[300];
                    reason = new string(buffer, 0, reader.Read(buffer, 0, buffer.Length)).Trim();
                }
                catch (IOException) { /* no reason recorded */ }

                result.Add(new { name = file.Name, reason });
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* reported by CountFailed */ }

        return result;
    }

    private static int CountFailed(string folder, List<string> warnings)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Take(10_000)
                .Count(f => !f.EndsWith(".error.txt", StringComparison.OrdinalIgnoreCase));
        }
        catch (DirectoryNotFoundException) { return 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add("The failed folder cannot be read: " + e.Message);
            return 0;
        }
    }

    private static void SignIn(HttpContext ctx, SessionStore sessions) =>
        ctx.Response.Cookies.Append(SessionStore.CookieName, sessions.Start(), new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Strict,
            Secure = ctx.Request.IsHttps,
            Path = "/",
            MaxAge = SessionStore.Lifetime
        });

    private static async Task<T?> ReadBody<T>(HttpContext ctx) where T : class
    {
        try { return await ctx.Request.ReadFromJsonAsync<T>(ctx.RequestAborted); }
        catch (System.Text.Json.JsonException) { return null; }
        catch (BadHttpRequestException) { return null; }
    }

    internal static IResult Error(int status, string message) =>
        Results.Json(new { error = message }, statusCode: status);

    private static void MapPage(WebApplication app)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var files = new Dictionary<string, (string Resource, string Type)>(StringComparer.Ordinal)
        {
            ["/"] = ("index.html", "text/html; charset=utf-8"),
            ["/index.html"] = ("index.html", "text/html; charset=utf-8"),
            ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
            ["/styles.css"] = ("styles.css", "text/css; charset=utf-8"),
            ["/nova.css"] = ("nova.css", "text/css; charset=utf-8"),
            ["/cdr.css"] = ("cdr.css", "text/css; charset=utf-8"),
            ["/theme.js"] = ("theme.js", "text/javascript; charset=utf-8"),
            ["/logo.png"] = ("logo.png", "image/png")
        };

        app.MapGet("/favicon.ico", () => Results.NoContent());

        foreach (var (path, file) in files)
        {
            app.MapGet(path, async (HttpContext ctx) =>
            {
                await using var stream = assembly.GetManifestResourceStream("NovaCdr.wwwroot." + file.Resource);
                if (stream is null) return Results.NotFound();

                ctx.Response.ContentType = file.Type;
                await stream.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
                return Results.Empty;
            });
        }
    }
}
