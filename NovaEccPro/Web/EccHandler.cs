using System.Diagnostics;
using System.Text;
using System.Xml;
using NovaEccPro;
using NovaEccPro.Data;
using Microsoft.Extensions.Caching.Memory;

namespace NovaEccPro.Web;

/// <summary>The routing decision produced for one call.</summary>
public sealed record DecisionResult(
    string Decision,
    string Action,
    string? RuleName,
    string? Destination,
    string? Name,
    bool FromCache,
    string? Error,
    string ResponseXml);

/// <summary>
/// The CUCM facing endpoint. Applies routing rules, then answers with a Permit/Deny plus the
/// matching CIXML obligation. Any internal failure still answers Permit so telephony keeps working.
/// </summary>
public sealed class EccHandler
{
    private const int MaxStoredPayload = 8192;

    private static int _cacheGeneration;

    private readonly SettingsStore _settings;
    private readonly Database _database;
    private readonly CallRuleStore _rules;
    private readonly IMemoryCache _cache;
    private readonly RequestLog _log;
    private readonly ILogger<EccHandler> _logger;

    public EccHandler(
        SettingsStore settings,
        Database database,
        CallRuleStore rules,
        IMemoryCache cache,
        RequestLog log,
        CucmCalledNameResolver calledNameResolver,
        CalledNameResolutionQueue resolutionQueue,
        ILogger<EccHandler> logger)
    {
        _settings = settings;
        _database = database;
        _rules = rules;
        _cache = cache;
        _log = log;
        _calledNameResolver = calledNameResolver;
        _resolutionQueue = resolutionQueue;
        _logger = logger;
    }

    private readonly CucmCalledNameResolver _calledNameResolver;
    private readonly CalledNameResolutionQueue _resolutionQueue;

    /// <summary>Drops every cached name (used after imports, edits or settings changes).</summary>
    public static void InvalidateCache() => Interlocked.Increment(ref _cacheGeneration);

    /// <summary>Drops cached names for one caller number (and its common prefix variants).</summary>
    public void InvalidateNumber(string number)
    {
        var generation = Volatile.Read(ref _cacheGeneration);
        foreach (var candidate in PhoneNormalizer.NormalizeCandidates(number))
            _cache.Remove($"gen{generation}:{candidate}");
        _cache.Remove($"gen{generation}:{number}");
    }

    /// <summary>
    /// Decides what Unified CM should do with this call: permit (continue), deny (reject)
    /// or divert to another destination.
    /// </summary>
    public async Task<DecisionResult> DecideAsync(string caller, string called, CancellationToken cancellationToken)
    {
        caller = PhoneNormalizer.Normalize(caller);
        called = PhoneNormalizer.Normalize(called);
        var settings = _settings.Current;

        if (string.Equals(settings.Mode, "TEST", StringComparison.OrdinalIgnoreCase))
        {
            var isMatch = !string.IsNullOrWhiteSpace(settings.TestMode.CallerId) &&
                          string.Equals(PhoneNormalizer.Normalize(settings.TestMode.CallerId), caller, StringComparison.Ordinal);
            var testName = isMatch ? settings.TestMode.DisplayName?.Trim() : null;
            var testXml = Xacml.Build("Permit", new CallDirective { CallingName = testName });

            return new DecisionResult("Permit", "continue", null, null, testName, false, null, testXml);
        }

        var rule = await _rules.MatchAsync(caller, called, cancellationToken);
        var action = (rule?.Action ?? settings.Routing.DefaultDecision ?? "permit").ToLowerInvariant();

        if (action == "deny")
        {
            var reject = new CallDirective
            {
                Kind = "reject",
                Reason = rule?.Reason,
                AnnouncementId = rule?.AnnouncementId
            };

            return new DecisionResult("Deny", "reject", rule?.Name, null, null, false, null, Xacml.Build("Deny", reject));
        }

        if (action == "divert" && rule is not null && !string.IsNullOrWhiteSpace(rule.Destination))
        {
            var divert = new CallDirective
            {
                Kind = "divert",
                Destination = rule.Destination,
                Reason = rule.Reason,
                ResetHistory = rule.ResetHistory,
                CallingNumber = rule.ModifyCallingNumber
            };

            return new DecisionResult(
                "Permit", "divert", rule?.Name, rule!.Destination, null, false, null, Xacml.Build("Permit", divert));
        }

        // Permit: optionally rewrite the calling name from the phone book.
        string? name = null;
        var fromCache = false;
        string? error = null;

        if (settings.Routing.ModifyCallingName && !string.IsNullOrWhiteSpace(caller))
        {
            var resolved = await ResolveNameAsync(caller, cancellationToken);
            name = resolved.Name;
            fromCache = resolved.FromCache;
            error = resolved.Error;
        }

        var cont = new CallDirective
        {
            Kind = "continue",
            CallingName = name,
            GreetingId = rule?.AnnouncementId,
            CallingNumber = rule?.ModifyCallingNumber
        };

        return new DecisionResult(
            "Permit", "continue", rule?.Name, null, name, fromCache, error, Xacml.Build("Permit", cont));
    }

    /// <summary>
    /// Resolves the caller name for a CUCM request. This path reads only in-memory caches and the
    /// PhoneBook SQL lookup: AXL and UDS are never called while CUCM waits. Cached AXL/UDS names
    /// are used only when the admin opted in, and follow the configured source priority.
    /// </summary>
    public async Task<(string? Name, bool FromCache, string? Error)> ResolveNameAsync(
        string number,
        CancellationToken cancellationToken)
    {
        number = PhoneNormalizer.Normalize(number);
        var settings = _settings.Current;
        var cucm = settings.Cucm;
        string? lookupError = null;

        foreach (var source in RequestPathSources(cucm))
        {
            if (source.Equals("PhoneBook", StringComparison.OrdinalIgnoreCase))
            {
                var (name, fromCache, error) = await LookupPhoneBookAsync(number, cancellationToken);
                if (!string.IsNullOrEmpty(name)) return (name, fromCache, null);
                lookupError ??= error;

                // A DID maps to an extension; that extension is still looked up in the PhoneBook.
                var mapped = _calledNameResolver.ResolveDidMapping(cucm, number);
                if (!string.IsNullOrEmpty(mapped))
                {
                    var (mappedName, mappedFromCache, mappedError) = await LookupPhoneBookAsync(mapped, cancellationToken);
                    if (!string.IsNullOrEmpty(mappedName)) return (mappedName, mappedFromCache, null);
                    lookupError ??= mappedError;
                }
            }
            else if (cucm.SendCalledNameToPhone &&
                     _calledNameResolver.TryGetCached(cucm, number, source, out var cachedName))
            {
                // AXL/UDS names are sent only from cache, and only when the admin opted in.
                return (cachedName, true, null);
            }
        }

        return (null, false, lookupError);
    }

    /// <summary>PhoneBook name from the memory cache, then SQL. Never calls CUCM services.</summary>
    private async Task<(string? Name, bool FromCache, string? Error)> LookupPhoneBookAsync(
        string number,
        CancellationToken cancellationToken)
    {
        var settings = _settings.Current;

        if (settings.Lookup.CacheSeconds > 0 &&
            _cache.TryGetValue(CacheKey(number), out CachedName? cached) && cached is not null)
        {
            return (cached.Name, true, null);
        }

        try
        {
            var (name, error) = await _database.LookupAsync(number, cancellationToken);

            if (!string.IsNullOrEmpty(error))
            {
                _logger.LogWarning("Lookup error for caller {Caller}: {Error}", number, error);
                return (null, false, error);
            }

            if (settings.Lookup.CacheSeconds > 0)
            {
                _cache.Set(
                    CacheKey(number),
                    new CachedName(name),
                    TimeSpan.FromSeconds(settings.Lookup.CacheSeconds));
            }

            return (name, false, null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lookup failed for caller {Caller}", number);
            return (null, false, ex.Message);
        }
    }

    private static IReadOnlyList<string> RequestPathSources(CucmSettings cucm)
    {
        var sources = CucmCalledNameResolver.ParseSourcePriority(cucm.SourcePriority);
        return sources.Count == 0 ? new[] { "PhoneBook" } : sources;
    }

    public async Task HandleAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        var settings = _settings.Current;
        var remote = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";

        if (!string.IsNullOrWhiteSpace(settings.Security.ApiKey))
        {
            var provided = context.Request.Headers["X-Api-Key"].ToString();
            if (!string.Equals(provided, settings.Security.ApiKey, StringComparison.Ordinal))
            {
                await WriteTextAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized");
                Record(context, stopwatch, "-", "-", "-", null, "Deny", "reject", null, false,
                    StatusCodes.Status401Unauthorized, "Invalid or missing X-Api-Key header.", remote, "", "", "", "");
                return;
            }
        }

        if (!AddressAllowList.IsAllowed(remote, settings.Security.AllowedIpPatterns))
        {
            await WriteTextAsync(context, StatusCodes.Status403Forbidden, "Forbidden");
            Record(context, stopwatch, "-", "-", "-", null, "Deny", "reject", null, false,
                StatusCodes.Status403Forbidden, $"Address {remote} is not in the allow list.", remote, "", "", "", "");
            return;
        }

        var contentLength = context.Request.Headers.ContentLength;
        var contentType = context.Request.Headers.ContentType.ToString();

        string body;
        try
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, true, 4096, leaveOpen: true);
            body = await reader.ReadToEndAsync(context.RequestAborted);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read ECC request body from {Remote}", remote);
            body = string.Empty;
        }

        _logger.LogInformation(
            "ECC request from {Remote}: method={Method}, contentLength={ContentLength}, contentType={ContentType}, bodyLength={BodyLength}",
            remote, context.Request.Method, contentLength, contentType, body.Length);

        if (string.IsNullOrWhiteSpace(body))
        {
            var isHead = HttpMethods.IsHead(context.Request.Method);
            context.Response.StatusCode = isHead ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
            if (!isHead) context.Response.ContentType = "text/plain; charset=utf-8";

            if (!isHead)
            {
                _logger.LogWarning(
                    "Empty ECC body from {Remote} (method={Method}, contentLength={ContentLength}, contentType={ContentType}). " +
                    "CUCM should POST an XACML body; a HEAD is only a health check.",
                    remote, context.Request.Method, contentLength, contentType);
            }

            // Health checks / empty bodies are not real call requests: track them separately.
            _log.RecordHealthCheck();
            return;
        }

        _logger.LogDebug("ECC request body from {Remote}: {Body}", remote, body.Length > 512 ? body[..512] + "…" : body);

        Xacml.CallContext call;
        try
        {
            call = Xacml.ExtractCallContext(body);
        }
        catch (XmlException ex)
        {
            _logger.LogWarning(ex, "Invalid XACML from {Remote}; body starts with: {Snippet}", remote,
                body.Length > 200 ? body[..200] : body);
            await WriteTextAsync(context, StatusCodes.Status400BadRequest, "Invalid XACML payload");
            Record(context, stopwatch, "-", "-", "-", null, "Permit", "none", null, false,
                StatusCodes.Status400BadRequest, "Request body is not valid XML.", remote, Limit(body), "", "", "");
            return;
        }

        call = new Xacml.CallContext(
            PhoneNormalizer.Normalize(call.Caller),
            PhoneNormalizer.Normalize(call.Called),
            call.RawCaller,
            call.RawCalled);

        if (string.IsNullOrWhiteSpace(call.Caller))
        {
            _logger.LogWarning("ECC request from {Remote} had no calling number attribute. Body: {Snippet}",
                remote, body.Length > 300 ? body[..300] : body);
            var continueXml = Xacml.Build("Permit", new CallDirective());
            await WriteXmlAsync(context, continueXml);
            Record(context, stopwatch, "-", call.RawCalled, call.Called, null, "Permit", "continue", null, false, StatusCodes.Status200OK,
                "No calling number attribute found in the request.", remote, Limit(body), continueXml, call.Called, call.RawCalled);
            return;
        }

        var result = await DecideAsync(call.Caller, call.Called, context.RequestAborted);
        await WriteXmlAsync(context, result.ResponseXml);

        if (settings.LogRequests)
        {
            _logger.LogInformation(
                "ECC {Caller} -> {Called}: {Decision}/{Action} {Rule} {Destination}",
                call.Caller, call.Called, result.Decision, result.Action,
                result.RuleName ?? "(default)", result.Destination ?? "");
        }

        Record(context, stopwatch, call.RawCaller, call.RawCalled, call.Called, result.Name, result.Decision, result.Action, result.RuleName,
            result.FromCache, StatusCodes.Status200OK, result.Error, remote, Limit(body), result.ResponseXml,
            call.Called, call.RawCalled);

    }

    private void Record(
        HttpContext context,
        Stopwatch stopwatch,
        string caller,
        string called,
        string? transformedCalled,
        string? name,
        string decision,
        string action,
        string? rule,
        bool fromCache,
        int statusCode,
        string? error,
        string remote,
        string requestXml,
        string responseXml,
        string? calledNumberForResolution,
        string? rawCalledForResolution)
    {
        var record = new RequestRecord(
            0,
            DateTimeOffset.UtcNow,
            caller,
            called,
            transformedCalled,
            name,
            null, // CalledName - resolved after response is sent
            null, // CalledNameSource
            decision,
            action,
            rule,
            fromCache,
            Math.Round(stopwatch.Elapsed.TotalMilliseconds, 1),
            remote,
            statusCode,
            string.IsNullOrWhiteSpace(error) ? null : error,
            requestXml,
            responseXml);

        var added = _log.Add(record);

        // Names the request path could not answer are resolved in the background, after the
        // response is sent, and written back to this record.
        var cucmSettings = _settings.Current.Cucm;
        var cucmConfigured = cucmSettings.AxlEnabled || cucmSettings.UdsEnabled ||
                             !string.IsNullOrEmpty(cucmSettings.DidMappings);

        if (cucmConfigured && !string.IsNullOrWhiteSpace(calledNumberForResolution))
            _resolutionQueue.Enqueue(added.Id, transformedCalled, calledNumberForResolution, cucmSettings);

        if ((cucmSettings.AxlEnabled || cucmSettings.UdsEnabled) &&
            string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(caller))
            _resolutionQueue.EnqueueCaller(added.Id, PhoneNormalizer.Normalize(caller), cucmSettings);
    }

    private static async Task WriteXmlAsync(HttpContext context, string xml)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/xml; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsync(xml, Encoding.UTF8, context.RequestAborted);
    }

    private static async Task WriteTextAsync(HttpContext context, int statusCode, string text)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(text, Encoding.UTF8, context.RequestAborted);
    }

    private static string Limit(string value) =>
        value.Length <= MaxStoredPayload ? value : value[..MaxStoredPayload] + "…";

    private static string CacheKey(string number) =>
        $"gen{Volatile.Read(ref _cacheGeneration)}:{number}";

    private sealed record CachedName(string? Name);
}
