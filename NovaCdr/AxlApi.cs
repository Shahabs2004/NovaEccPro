using NovaCdr.Core.Cucm;

namespace NovaCdr;

public sealed record AxlRequestBody(
    string? Host, int? Port, string? Version, string? User, string? Password, string? TrustedThumbprint, int? SyncMinutes);

/// <summary>The CUCM connection used to read names: show, save, test and run a sync. Never returns the password.</summary>
public static class AxlApi
{
    public const int MaxSyncMinutes = 1440;

    public static void Map(WebApplication app, AppServices services, Func<HttpContext, IResult?> guard)
    {
        app.MapGet("/api/axl", (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var settings = services.Settings.Current;
            var a = settings.Axl;
            var clock = Api.ClockFor(settings, out _);
            return Results.Json(new
            {
                host = a.Host, port = a.Port, version = a.Version, user = a.User,
                hasPassword = a.PasswordProtected.Length > 0,
                trustedThumbprint = a.TrustedThumbprint, syncMinutes = a.SyncMinutes,
                status = Api.DirectoryStatus(services.Directory.Status, clock)
            });
        });

        app.MapPut("/api/axl", async (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var (body, error) = await Read(ctx);
            if (body is null) return error!;

            var password = body.Password ?? "";
            var candidate = Candidate(body, services.Settings, password, allowBlankHost: true, out var problem);
            if (problem is not null) return Api.Error(400, problem);

            services.Settings.Update(s =>
            {
                s.Axl.Host = candidate.Host;
                s.Axl.Port = candidate.Port;
                s.Axl.Version = candidate.Version;
                s.Axl.User = candidate.User;
                s.Axl.TrustedThumbprint = candidate.TrustedThumbprint;
                s.Axl.SyncMinutes = body.SyncMinutes ?? 0;
                if (password.Length > 0) s.Axl.PasswordProtected = services.Settings.Protector.Protect(password);
            });
            return Results.Json(new { saved = true });
        });

        app.MapPost("/api/axl/test", async (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var (body, error) = await Read(ctx);
            if (body is null) return error!;

            var candidate = Candidate(body, services.Settings, body.Password ?? "", allowBlankHost: false, out var problem);
            if (problem is not null) return Results.Json(new { ok = false, message = problem });

            try { return Results.Json(new { ok = true, message = await services.AxlTest(candidate, ctx.RequestAborted) }); }
            catch (AxlException e) { return Results.Json(new { ok = false, message = e.Message }); }
        });

        app.MapPost("/api/axl/sync", async (HttpContext ctx) =>
        {
            if (guard(ctx) is { } refused) return refused;

            var outcome = await services.Directory.RunAsync(ctx.RequestAborted);
            return Results.Json(new { ok = outcome.Ok, message = outcome.Message, rows = outcome.Rows });
        });
    }

    /// <summary>The settings the sync uses, or null when host or user is missing. Shared with the sync schedule.</summary>
    public static AxlSettings? Stored(SettingsStore store)
    {
        var a = store.Current.Axl;
        if (a.Host.Length == 0 || a.User.Length == 0) return null;

        var password = "";
        try { if (a.PasswordProtected.Length > 0) password = store.Protector.Unprotect(a.PasswordProtected); }
        catch (Exception) { /* stored on another machine: connect without it and let CUCM refuse */ }

        return new AxlSettings(a.Host, a.Port, a.Version, a.User, password, a.TrustedThumbprint);
    }

    private static async Task<(AxlRequestBody? Body, IResult? Error)> Read(HttpContext ctx)
    {
        if (!ctx.Request.HasJsonContentType()) return (null, Api.Error(415, "Send JSON."));

        try
        {
            var body = await ctx.Request.ReadFromJsonAsync<AxlRequestBody>(ctx.RequestAborted);
            if (body is not null) return (body, null);
        }
        catch (System.Text.Json.JsonException) { /* falls through */ }
        catch (BadHttpRequestException) { /* falls through */ }

        return (null, Api.Error(400, "The request is not valid JSON."));
    }

    /// <summary>The typed values with defaults filled in; an empty password falls back to the stored one.</summary>
    private static AxlSettings Candidate(AxlRequestBody b, SettingsStore store, string password, bool allowBlankHost, out string? problem)
    {
        var stored = store.Current.Axl;
        var host = (b.Host ?? "").Trim();
        var user = (b.User ?? "").Trim();
        var version = string.IsNullOrWhiteSpace(b.Version) ? "15.0" : b.Version.Trim();
        var port = b.Port ?? 8443;
        var thumbprint = AxlClient.NormalizeThumbprint(b.TrustedThumbprint);
        var minutes = b.SyncMinutes ?? 0;
        problem = null;

        if (host.Length == 0 && !allowBlankHost) problem = "Enter the CUCM host name or address.";
        else if (host.Length > 255 || host.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@' or '?' or '#'))
            problem = "The host must be a plain name or address, without a path.";
        else if (port is < 1 or > 65535) problem = "The port must be between 1 and 65535.";
        else if (!AxlRequest.IsValidVersion(version)) problem = "The version must look like 15.0.";
        else if (user.Length > 128) problem = "The user name is too long.";
        else if ((b.Password ?? "").Length > 256) problem = "The password is too long.";
        else if ((b.TrustedThumbprint ?? "").Trim().Length > 0 && thumbprint.Length != 40)
            problem = "The thumbprint must be 40 hexadecimal characters (SHA-1).";
        else if (minutes is < 0 or > MaxSyncMinutes) problem = $"The interval must be between 0 and {MaxSyncMinutes} minutes.";

        if (password.Length == 0 && stored.PasswordProtected.Length > 0)
        {
            try { password = store.Protector.Unprotect(stored.PasswordProtected); }
            catch (Exception) { /* stored on another machine */ }
        }

        return new AxlSettings(host, port, version, user, password, thumbprint);
    }
}
