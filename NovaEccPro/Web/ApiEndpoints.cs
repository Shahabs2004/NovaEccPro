using System.Text;
using NovaEccPro;
using NovaEccPro.Data;

namespace NovaEccPro.Web;

public static class ApiEndpoints
{
    public sealed record LookupRequest(string? Number, string? Called);
    public sealed record LoginRequest(string? Password);
    public sealed record PortalKeyRequest(string? Key);
    public sealed record ImportRequest(string? Csv);
    public sealed record ContactRequest(string? Number, string? Name);

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private static bool TryValidateContact(ContactRequest request, out string number, out string name, out string error)
    {
        number = PhoneNormalizer.Normalize(request.Number);
        name = request.Name?.Trim() ?? string.Empty;

        if (number.Length == 0)
        {
            error = "Caller number is required.";
            return false;
        }

        if (number.Length > 64)
        {
            error = "Caller number must be 64 characters or fewer.";
            return false;
        }

        if (name.Length == 0)
        {
            error = "Display name is required.";
            return false;
        }

        if (name.Length > 256)
        {
            error = "Display name must be 256 characters or fewer.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static void Map(WebApplication app)
    {
        var store = app.Services.GetRequiredService<SettingsStore>();
        var database = app.Services.GetRequiredService<Database>();
        var requestLog = app.Services.GetRequiredService<RequestLog>();
        var ecc = app.Services.GetRequiredService<EccHandler>();
        var ruleStore = app.Services.GetRequiredService<CallRuleStore>();
        var runtime = app.Services.GetRequiredService<AppRuntime>();
        var refreshStatus = app.Services.GetRequiredService<CucmRefreshStatus>();

        app.MapPost("/api/login", (HttpContext context, LoginRequest request) =>
        {
            if (!DashboardAuth.PasswordMatches(request.Password, store.Current.Security))
                return Results.Json(
                    new { ok = false, message = "Wrong password." },
                    statusCode: StatusCodes.Status401Unauthorized);

            DashboardAuth.SignIn(context.Response);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/logout", (HttpContext context) =>
        {
            DashboardAuth.SignOut(context.Response);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/portal/key", (HttpContext context) =>
        {
            if (!DashboardAuth.HasSession(context.Request))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var store = context.RequestServices.GetRequiredService<SettingsStore>();
            return Results.Ok(new { set = !string.IsNullOrEmpty(store.Current.Security.PortalKeyHash) });
        });

        app.MapPost("/api/portal/key", (HttpContext context, PortalKeyRequest request) =>
        {
            if (!DashboardAuth.HasSession(context.Request))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var key = (request.Key ?? string.Empty).Trim();
            if (key.Length < 32 || key.Length > 200 || key.Any(char.IsWhiteSpace))
                return Results.BadRequest(new { ok = false, message = "Portal key must be 32 to 200 characters, with no whitespace." });

            var store = context.RequestServices.GetRequiredService<SettingsStore>();
            var settings = store.Current;
            settings.Security.PortalKeyHash = PortalKeyGate.HashKey(key);
            store.Save(settings);

            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("NovaEccPro.PortalKey");
            logger.LogInformation("Portal key set");

            return Results.Ok(new { ok = true });
        });

        app.MapDelete("/api/portal/key", (HttpContext context) =>
        {
            if (!DashboardAuth.HasSession(context.Request))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var store = context.RequestServices.GetRequiredService<SettingsStore>();
            var settings = store.Current;
            settings.Security.PortalKeyHash = string.Empty;
            store.Save(settings);

            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("NovaEccPro.PortalKey");
            logger.LogInformation("Portal key cleared");

            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/ping", () => Results.Ok(new
        {
            ok = true,
            product = AppPaths.ProductName,
            author = AppPaths.Author,
            version = AppInfo.Version
        }));

        app.MapGet("/api/status", async (CancellationToken cancellationToken) =>
        {
            var settings = store.Current;
            var dbStatus = await database.GetStatusAsync(cancellationToken: cancellationToken);
            var directoryRefresh = refreshStatus.Snapshot();
            var uptime = DateTime.UtcNow - runtime.StartedUtc;

            return Results.Ok(new
            {
                product = AppPaths.ProductName,
                version = AppInfo.Version,
                author = AppPaths.Author,
                machine = Environment.MachineName,
                isService = runtime.IsService,
                startedUtc = runtime.StartedUtc,
                uptimeSeconds = Math.Round(uptime.TotalSeconds),
                endpoints = runtime.Endpoints,
                eccPath = settings.Http.EccPath,
                port = settings.Http.Port,
                bindAddress = settings.Http.BindAddress,
                listeningAddress = runtime.BindAddress,
                mode = settings.Mode,
                sql = new
                {
                    server = settings.Sql.Server,
                    database = settings.Sql.Database,
                    integratedSecurity = settings.Sql.IntegratedSecurity
                },
                protection = new
                {
                    apiKeyRequired = !string.IsNullOrWhiteSpace(settings.Security.ApiKey),
                    dashboardTokenRequired = !string.IsNullOrWhiteSpace(settings.Security.DashboardToken),
                    allowList = settings.Security.AllowedIpPatterns
                },
                database = new
                {
                    online = dbStatus.Online,
                    message = dbStatus.Message,
                    serverVersion = dbStatus.ServerVersion,
                    checkedAt = dbStatus.CheckedAt
                },
                cucm = new
                {
                    directory = new
                    {
                        lastRefreshUtc = directoryRefresh.LastRefreshUtc,
                        result = directoryRefresh.Result,
                        rows = directoryRefresh.Rows,
                        reason = directoryRefresh.Reason
                    }
                },
                stats = requestLog.GetStats()
            });
        });

        app.MapGet("/api/requests", () => Results.Ok(new
        {
            stats = requestLog.GetStats(),
            items = requestLog.Snapshot()
        }));

        app.MapGet("/api/contacts/export", async (CancellationToken cancellationToken) =>
        {
            var contacts = await database.GetAllContactsAsync(cancellationToken);
            var sb = new StringBuilder();
            sb.AppendLine("Number,Name");
            foreach (var c in contacts)
                sb.AppendLine($"{EscapeCsv(c.CallerNumber)},{EscapeCsv(c.PhoneName)}");
            return Results.Text(sb.ToString(), "text/csv; charset=utf-8");
        });

        app.MapGet("/api/rules/export", async (CancellationToken cancellationToken) =>
        {
            var rules = await database.ListRulesAsync(cancellationToken);
            var json = System.Text.Json.JsonSerializer.Serialize(rules);
            return Results.Text(json, "application/json; charset=utf-8");
        });

        app.MapPost("/api/requests/clear", () =>
        {
            requestLog.Clear();
            return Results.Ok(new { ok = true, message = "Request history cleared." });
        });

        app.MapPost("/api/lookup", async (LookupRequest request, CancellationToken cancellationToken) =>
        {
            var number = PhoneNormalizer.Normalize(request.Number);
            var called = PhoneNormalizer.Normalize(request.Called);

            if (string.IsNullOrWhiteSpace(number))
                return Results.BadRequest(new { ok = false, message = "Enter a caller number to test." });

            var result = await ecc.DecideAsync(number, called, cancellationToken);

            return Results.Ok(new
            {
                ok = result.Error is null,
                number,
                called,
                decision = result.Decision,
                action = result.Action,
                rule = result.RuleName,
                destination = result.Destination,
                name = result.Name,
                found = !string.IsNullOrWhiteSpace(result.Name),
                fromCache = result.FromCache,
                error = result.Error,
                responseXml = result.ResponseXml
            });
        });

        app.MapGet("/api/settings", () => Results.Ok(SettingsDto.From(store.Current)));

        app.MapPost("/api/settings", (HttpContext context, SettingsDto dto) =>
        {
            if (!dto.Validate(out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var before = store.Current;
            var updated = dto.ApplyTo(before);
            store.Save(updated);
            PhoneNormalizer.Configure(updated.Lookup.CountryCode, updated.Lookup.TrunkPrefix, updated.Lookup.InternationalPrefix);
            EccHandler.InvalidateCache();
            database.ResetStatusCache();

            // The CUCM directory snapshot is rebuilt from the saved settings right away.
            app.Services.GetRequiredService<CucmDirectoryCache>().Clear();
            app.Services.GetRequiredService<CucmRefreshSignal>().Request();

            var passwordChanged = !string.Equals(
                updated.Security.DashboardPasswordHash,
                before.Security.DashboardPasswordHash,
                StringComparison.Ordinal);

            if (passwordChanged)
            {
                // Everyone signed in with the old password has to sign in again; keep this browser.
                DashboardAuth.ResetSessions();
                DashboardAuth.SignIn(context.Response);
            }

            var restartRequired =
                updated.Http.Port != before.Http.Port ||
                !string.Equals(updated.Http.BindAddress, before.Http.BindAddress, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(updated.Http.EccPath, before.Http.EccPath, StringComparison.Ordinal);

            var restartMessage = restartRequired
                ? "Saved. Restart the service (or close and reopen the console app) to apply the new port, bind address or endpoint path."
                : "Settings saved and applied.";

            return Results.Ok(new
            {
                ok = true,
                restartRequired,
                passwordChanged,
                message = passwordChanged
                    ? restartMessage + " The dashboard password was changed; other signed-in browsers were signed out."
                    : restartMessage
            });
        });

        app.MapPost("/api/settings/test", async (SettingsDto dto, CancellationToken cancellationToken) =>
        {
            if (!dto.Validate(out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var candidate = dto.ApplyTo(store.Current).Sql;
            var (ok, message) = await database.TestAsync(candidate, cancellationToken);
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/database/initialize", async (CancellationToken cancellationToken) =>
        {
            var (ok, message) = await database.EnsureCreatedAsync(cancellationToken);
            EccHandler.InvalidateCache();
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/import", async (HttpContext context, CancellationToken cancellationToken) =>
        {
            string text;

            if (context.Request.HasFormContentType)
            {
                var form = await context.Request.ReadFormAsync(cancellationToken);
                var file = form.Files.FirstOrDefault();

                if (file is null || file.Length == 0)
                    return Results.BadRequest(new { ok = false, message = "No file was uploaded." });

                using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, true);
                text = await reader.ReadToEndAsync(cancellationToken);
            }
            else
            {
                using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, true);
                text = await reader.ReadToEndAsync(cancellationToken);
            }

            if (string.IsNullOrWhiteSpace(text))
                return Results.BadRequest(new { ok = false, message = "The import file is empty." });

            var (rows, invalid) = ContactsCsv.Parse(text);

            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    ok = false,
                    message = "No usable rows found. Use two columns: Number,Name."
                });

            var init = await database.EnsureCreatedAsync(cancellationToken);
            if (!init.Ok)
                return Results.Ok(new { ok = false, message = init.Message });

            try
            {
                var report = await database.ImportAsync(rows, cancellationToken);
                EccHandler.InvalidateCache();

                return Results.Ok(new
                {
                    ok = true,
                    rows = report.Rows,
                    inserted = report.Inserted,
                    updated = report.Updated,
                    skipped = report.Skipped + invalid,
                    duplicates = report.Duplicates,
                    message = report.Message
                });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { ok = false, message = "Import failed: " + ex.Message });
            }
        });

        app.MapGet("/api/contacts", async (string? search, int? page, int? pageSize, CancellationToken cancellationToken) =>
        {
            var result = await database.ListContactsAsync(search, page ?? 1, pageSize ?? 25, cancellationToken);
            return Results.Ok(new
            {
                ok = result.Message is null,
                items = result.Items,
                total = result.Total,
                page = result.Page,
                pageSize = result.PageSize,
                message = result.Message
            });
        });

        app.MapPost("/api/contacts", async (ContactRequest request, CancellationToken cancellationToken) =>
        {
            if (!TryValidateContact(request, out var number, out var name, out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var (ok, message) = await database.AddContactAsync(number, name, cancellationToken);
            if (ok) ecc.InvalidateNumber(number);

            return Results.Ok(new { ok, message });
        });

        app.MapPut("/api/contacts/{id:int}", async (int id, ContactRequest request, CancellationToken cancellationToken) =>
        {
            if (!TryValidateContact(request, out var number, out var name, out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var (ok, message) = await database.UpdateContactAsync(id, number, name, cancellationToken);
            if (ok) ecc.InvalidateNumber(number);

            return Results.Ok(new { ok, message });
        });

        app.MapDelete("/api/contacts/{id:int}", async (int id, CancellationToken cancellationToken) =>
        {
            var (ok, message) = await database.DeleteContactAsync(id, cancellationToken);
            if (ok) EccHandler.InvalidateCache();

            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/contacts/normalize", async (CancellationToken cancellationToken) =>
        {
            var updated = await database.NormalizeAllNumbersAsync(cancellationToken);
            if (updated > 0) EccHandler.InvalidateCache();
            return Results.Ok(new { ok = true, updated, message = $"Normalized {updated} number(s)." });
        });

        app.MapGet("/api/rules", async (CancellationToken cancellationToken) =>
        {
            try
            {
                var rules = await database.ListRulesAsync(cancellationToken);
                return Results.Ok(new { ok = true, items = rules });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { ok = false, items = Array.Empty<CallRule>(), message = ex.Message });
            }
        });

        app.MapPost("/api/rules", async (CallRuleInput input, CancellationToken cancellationToken) =>
        {
            if (!input.Validate(out var normalized, out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var (ok, message) = await database.AddRuleAsync(normalized, cancellationToken);
            ruleStore.Invalidate();

            return Results.Ok(new { ok, message });
        });

        app.MapPut("/api/rules/{id:int}", async (int id, CallRuleInput input, CancellationToken cancellationToken) =>
        {
            if (!input.Validate(out var normalized, out var error))
                return Results.BadRequest(new { ok = false, message = error });

            var (ok, message) = await database.UpdateRuleAsync(id, normalized, cancellationToken);
            ruleStore.Invalidate();

            return Results.Ok(new { ok, message });
        });

        app.MapDelete("/api/rules/{id:int}", async (int id, CancellationToken cancellationToken) =>
        {
            var (ok, message) = await database.DeleteRuleAsync(id, cancellationToken);
            ruleStore.Invalidate();

            return Results.Ok(new { ok, message });
        });

        app.MapGet("/api/cucm/resolve", async (HttpRequest request, CancellationToken cancellationToken) =>
        {
            var number = request.Query["number"].ToString();
            var settings = store.Current.Cucm;

            if (string.IsNullOrWhiteSpace(number))
                return Results.BadRequest(new { ok = false, message = "Enter a number to resolve." });

            var resolver = app.Services.GetRequiredService<CucmCalledNameResolver>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await resolver.ResolveAsync(settings, null, number, cancellationToken);
            sw.Stop();

            return Results.Ok(new
            {
                ok = true,
                normalized = result.normalizedNumber,
                source = result.source,
                matchedField = result.matchedField,
                name = result.name,
                rawName = result.rawName,
                found = !string.IsNullOrEmpty(result.name),
                elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1)
            });
        });

        app.MapPost("/api/cucm/axl/test", async (SettingsDto.CucmDto dto, CancellationToken cancellationToken) =>
        {
            var settings = new CucmSettings
            {
                AxlEnabled = true,
                AxlHost = dto.AxlHost?.Trim() ?? string.Empty,
                AxlPort = dto.AxlPort,
                AxlVersion = dto.AxlVersion?.Trim() ?? string.Empty,
                AxlUser = dto.AxlUser?.Trim() ?? string.Empty,
                AxlPassword = dto.AxlPasswordSet ? dto.AxlPassword : store.Current.Cucm.AxlPassword,
                AxlTimeoutSeconds = Math.Clamp(dto.AxlTimeoutSeconds, 1, 120),
                AxlQuery = dto.AxlQuery?.Trim() ?? string.Empty,
                TlsValidateCertificates = dto.TlsValidateCertificates,
                TlsTrustedThumbprint = dto.TlsTrustedThumbprint?.Trim() ?? string.Empty
            };

            var client = app.Services.GetRequiredService<CucmAxlClient>();
            var result = await client.TestAsync(settings, cancellationToken);

            // The message carries the HTTP status and, on failure, the CUCM faultstring.
            return Results.Ok(new { ok = result.Ok, message = result.Message });
        });

        app.MapPost("/api/cucm/axl/refresh", async (CancellationToken cancellationToken) =>
        {
            var settings = store.Current.Cucm;
            var resolver = app.Services.GetRequiredService<CucmCalledNameResolver>();
            var result = await resolver.RefreshDirectoryAsync(settings, cancellationToken);
            refreshStatus.Record(result, settings, DateTimeOffset.UtcNow);

            // A manual Refresh starts a new retry streak and wakes the background loop.
            app.Services.GetRequiredService<CucmRefreshSignal>().Request();

            return Results.Ok(new { ok = result.Ok, rows = result.Rows, message = result.Message });
        });

        app.MapPost("/api/cucm/uds/test", async (SettingsDto.CucmDto dto, CancellationToken cancellationToken) =>
        {
            var settings = new CucmSettings
            {
                UdsEnabled = true,
                UdsHost = dto.UdsHost?.Trim() ?? string.Empty,
                UdsUser = dto.UdsUser?.Trim() ?? string.Empty,
                UdsPassword = dto.UdsPasswordSet ? dto.UdsPassword : store.Current.Cucm.UdsPassword,
                UdsTimeoutSeconds = Math.Clamp(dto.UdsTimeoutSeconds, 1, 120),
                TlsValidateCertificates = dto.TlsValidateCertificates,
                TlsTrustedThumbprint = dto.TlsTrustedThumbprint?.Trim() ?? string.Empty
            };

            var client = app.Services.GetRequiredService<CucmUdsClient>();
            var result = await client.TestAsync(settings, "0000000000", cancellationToken);

            // The message carries the HTTP status, the connection error or the matched user.
            return Results.Ok(new { ok = result.Ok, message = result.Message });
        });

        app.MapGet("/api/service", async () =>
        {
            var info = await ServiceManager.GetStatusAsync();
            return Results.Ok(new
            {
                serviceName = ServiceManager.ServiceName,
                displayName = ServiceManager.DisplayName,
                installed = info.Installed,
                state = info.State,
                elevated = ServiceManager.IsElevated,
                runningAsService = runtime.IsService,
                message = info.Message
            });
        });

        app.MapPost("/api/service/install", async () =>
        {
            var (ok, message) = await ServiceManager.InstallAsync();
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/service/uninstall", async () =>
        {
            // When the dashboard is served by the service itself, reply before the process stops.
            if (runtime.IsService)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2000);
                    await ServiceManager.UninstallAsync();
                });

                return Results.Ok(new
                {
                    ok = true,
                    message = "Uninstall scheduled. The service stops in a few seconds and this page will go offline."
                });
            }

            var (ok, message) = await ServiceManager.UninstallAsync();
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/service/start", async () =>
        {
            var (ok, message) = await ServiceManager.ControlAsync("start");
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/service/stop", async () =>
        {
            if (runtime.IsService)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    await ServiceManager.ControlAsync("stop");
                });

                return Results.Ok(new { ok = true, message = "Stopping the service…" });
            }

            var (ok, message) = await ServiceManager.ControlAsync("stop");
            return Results.Ok(new { ok, message });
        });

        app.MapPost("/api/service/restart", async () =>
        {
            // When the dashboard is served by the service itself, the restart runs after the reply.
            if (runtime.IsService)
            {
                _ = Task.Run(async () =>
                {
                    // Give the response time to reach the browser, then stop and wait for the real state.
                    await Task.Delay(1500);
                    await ServiceManager.StopAndWaitAsync(TimeSpan.FromSeconds(30));
                    await ServiceManager.ControlAsync("start");
                });

                return Results.Ok(new { ok = true, message = "Restarting the service… this page reconnects in a few seconds." });
            }

            var (stopped, stopMessage) = await ServiceManager.StopAndWaitAsync(TimeSpan.FromSeconds(30));
            if (!stopped) return Results.Ok(new { ok = false, message = stopMessage });

            var (ok, message) = await ServiceManager.ControlAsync("start");
            return Results.Ok(new { ok, message });
        });
    }
}
