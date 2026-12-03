using Microsoft.Extensions.Logging;
using NovaEccPro.Data;

namespace NovaEccPro.Web;

/// <summary>
/// Resolves the called name from CUCM directory sources (PhoneBook, AXL, UDS) using the
/// configured source priority and name field priority. Uses PhoneNormalizer.NormalizeCandidates
/// on both the lookup number and mapping keys so that 07132921400, 7132921400 and
/// +987132921400 all match the same DID mapping entry.
/// </summary>
public sealed class CucmCalledNameResolver
{
    private readonly Database _database;
    private readonly CucmAxlClient _axl;
    private readonly CucmUdsClient _uds;
    private readonly CucmDirectoryCache _cache;
    private readonly ILogger<CucmCalledNameResolver> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, CucmAxlClient.AxlRow> _axlRows = new(StringComparer.Ordinal);

    public CucmCalledNameResolver(
        Database database,
        CucmAxlClient axl,
        CucmUdsClient uds,
        CucmDirectoryCache cache,
        ILogger<CucmCalledNameResolver> logger)
    {
        _database = database;
        _axl = axl;
        _uds = uds;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the called name for a call. Prefers TransformedCalledNumber; falls back to
    /// DID mapping; then to CalledNumber. Returns the resolved name or the normalized number.
    /// </summary>
    public async Task<CucmResolutionResult> ResolveAsync(
        CucmSettings settings,
        string? transformedCalledNumber,
        string? calledNumber,
        CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            var result = await ResolveInternalAsync(settings, transformedCalledNumber, calledNumber, cancellationToken);
            sw.Stop();
            result = result with { ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1) };
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Called-name resolution failed");
            return new CucmResolutionResult(
                normalizedNumber: NormalizeForDisplay(calledNumber ?? transformedCalledNumber ?? string.Empty),
                source: "Error",
                matchedField: string.Empty,
                name: null,
                ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 1),
                error: ex.Message,
                rawName: null);
        }
    }

    private async Task<CucmResolutionResult> ResolveInternalAsync(
        CucmSettings settings,
        string? transformedCalledNumber,
        string? calledNumber,
        CancellationToken cancellationToken)
    {
        var normalizedCalled = PhoneNormalizer.Normalize(calledNumber);
        var normalizedTransformed = PhoneNormalizer.Normalize(transformedCalledNumber);

        // Use TransformedCalledNumber if present and different from CalledNumber.
        var primaryNumber = !string.IsNullOrEmpty(normalizedTransformed)
            ? normalizedTransformed
            : normalizedCalled;

        // Check PhoneBook for the original DID (transformedCalledNumber, or calledNumber if no transform).
        if (!string.IsNullOrEmpty(primaryNumber))
        {
            var phoneBookName = await LookupPhoneBookAsync(primaryNumber, cancellationToken);
            if (!string.IsNullOrEmpty(phoneBookName))
            {
                CacheIfNeeded(settings, primaryNumber, phoneBookName, "PhoneBook", null);
                            return new CucmResolutionResult(
                normalizedNumber: primaryNumber,
                source: "PhoneBook",
                matchedField: "CallerNumber",
                name: phoneBookName,
                ElapsedMs: 0,
                error: null,
                rawName: phoneBookName);
            }

            // Check DID mapping: look up the mapped extension.
            var mapped = ResolveDidMapping(settings, primaryNumber);
            if (!string.IsNullOrEmpty(mapped))
            {
                                var (mappedName, mappedSource, mappedRawName) = await ResolveFromSourcesAsync(settings, mapped, cancellationToken);
                if (!string.IsNullOrEmpty(mappedName))
                {
                    CacheIfNeeded(settings, primaryNumber, mappedName, "PhoneBook", mappedRawName);
                    return new CucmResolutionResult(
                        normalizedNumber: primaryNumber,
                        source: "PhoneBook",
                        matchedField: "DID mapping",
                        name: mappedName,
                        ElapsedMs: 0,
                        error: null,
                        rawName: mappedRawName);
                }
            }
        }

        // Fall back to AXL/UDS for the called number (or DID if no mapping).
        if (!string.IsNullOrEmpty(primaryNumber))
        {
                        var (cucmName, cucmSource, cucmRawName) = await ResolveFromSourcesAsync(settings, primaryNumber, cancellationToken);
            if (!string.IsNullOrEmpty(cucmName))
            {
                CacheIfNeeded(settings, primaryNumber, cucmName, cucmSource, cucmRawName);
                return new CucmResolutionResult(
                    normalizedNumber: primaryNumber,
                    source: cucmSource,
                    matchedField: GetMatchedFieldForDisplay(settings),
                    name: cucmName,
                    ElapsedMs: 0,
                    error: null,
                    rawName: cucmRawName);
            }
        }

        // No name found: return the normalized number.
        return new CucmResolutionResult(
            normalizedNumber: primaryNumber ?? normalizedCalled ?? string.Empty,
            source: "Number",
            matchedField: string.Empty,
            name: null,
            ElapsedMs: 0,
            error: null,
            rawName: null);
    }

    private async Task<string?> LookupPhoneBookAsync(string number, CancellationToken cancellationToken)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            try
            {
                var name = await _database.LookupAsync(candidate, cancellationToken);
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch
            {
                // Try next candidate.
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves the called name using the priority: PhoneBook, AXL first+last, UDS first+last
    /// (single exact match), then AXL alertingname/display/description. Lines with no linked user
    /// still resolve through the AXL alertingname/display/description fallbacks.
    /// </summary>
    private async Task<(string? name, string source, string? rawName)> ResolveFromSourcesAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        // 1. PhoneBook
        var phoneBookName = await LookupPhoneBookAsync(number, cancellationToken);
        if (!string.IsNullOrEmpty(phoneBookName))
        {
            CacheIfNeeded(settings, number, phoneBookName, "PhoneBook", null);
            return (phoneBookName, "PhoneBook", phoneBookName);
        }

        // 2. AXL first+last only (firstname + lastname).
        if (settings.AxlEnabled && settings.AxlHost is not null)
        {
            var (axlFirstLast, axlRaw) = await ResolveAxlFirstNameLastAsync(settings, number, cancellationToken);
            if (!string.IsNullOrEmpty(axlFirstLast))
            {
                CacheIfNeeded(settings, number, axlFirstLast, "Axl", axlRaw);
                return (axlFirstLast, "Axl", axlRaw);
            }
        }

        // 3. UDS first+last (single exact match only).
        if (settings.UdsEnabled && settings.UdsHost is not null)
        {
            var udsName = await ResolveFromUdsAsync(settings, number, cancellationToken);
            if (!string.IsNullOrEmpty(udsName))
            {
                CacheIfNeeded(settings, number, udsName, "Uds", udsName);
                return (udsName, "Uds", udsName);
            }
        }

        // 4. AXL alertingname, display, description (for DNs with no linked user).
        if (settings.AxlEnabled && settings.AxlHost is not null)
        {
            var (axlFallback, axlRaw) = await ResolveAxlFallbackAsync(settings, number, cancellationToken);
            if (!string.IsNullOrEmpty(axlFallback))
            {
                CacheIfNeeded(settings, number, axlFallback, "Axl", axlRaw);
                return (axlFallback, "Axl", axlRaw);
            }
        }

        return (null, "", null);
    }

    /// <summary>
    /// Resolves AXL firstname + lastname only (not the full NameFieldPriority).
    /// Uses the bulk-loaded AXL rows; loads from AXL if needed.
    /// </summary>
    private async Task<(string? cleanedName, string? rawName)> ResolveAxlFirstNameLastAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var rows = await GetAxlRowsAsync(settings, cancellationToken);
        if (rows is null) return (null, null);

        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            var (cleaned, raw) = ResolveAxlFirstLastFromRowsWithRaw(rows, candidate, settings);
            if (!string.IsNullOrEmpty(cleaned)) return (cleaned, raw);
        }

        return (null, null);
    }

    private (string? cleaned, string? raw) ResolveAxlFirstLastFromRowsWithRaw(IReadOnlyList<CucmAxlClient.AxlRow> rows, string number, CucmSettings settings)
    {
        foreach (var row in rows)
        {
            var rowNumber = PhoneNormalizer.Normalize(row[0]);
            if (string.Equals(rowNumber, number, StringComparison.Ordinal))
            {
                var (cleaned, raw) = BuildAxlFirstLast(row, settings);
                return (cleaned, raw);
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Resolves AXL alertingname/display/description (the fallbacks for DNs with no linked user).
    /// Uses the bulk-loaded AXL rows; loads from AXL if needed.
    /// </summary>
    private async Task<(string? cleanedName, string? rawName)> ResolveAxlFallbackAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var rows = await GetAxlRowsAsync(settings, cancellationToken);
        if (rows is null) return (null, null);

        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            var (cleaned, raw) = ResolveAxlFallbackFromRows(rows, candidate, settings);
            if (!string.IsNullOrEmpty(cleaned)) return (cleaned, raw);
        }

        return (null, null);
    }

    /// <summary>
    /// Gets AXL rows, loading them from the AXL service and caching them if needed.
    /// Returns null when AXL is disabled or the query fails.
    /// </summary>
    private async Task<IReadOnlyList<CucmAxlClient.AxlRow>?> GetAxlRowsAsync(CucmSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.AxlEnabled || settings.AxlHost is null) return null;

        var rows = await _axl.QueryAsync(settings, cancellationToken);
        if (rows is not null && rows.Count > 0)
        {
            StoreAxlRows(rows, settings);
        }

        return rows;
    }

    private void StoreAxlRows(IReadOnlyList<CucmAxlClient.AxlRow> rows, CucmSettings settings)
    {
        // Store rows keyed by the dnorpattern (normalized).
        foreach (var row in rows)
        {
            var number = PhoneNormalizer.Normalize(row[0]);
            if (string.IsNullOrEmpty(number)) continue;

            lock (_gate)
            {
                _axlRows[number] = row;
            }
        }

        // Also populate the resolved-name cache via the standard LoadFromAxl.
        _cache.LoadFromAxl(rows, settings);
    }

    private (string? cleanedName, string? rawName) BuildAxlFirstLast(CucmAxlClient.AxlRow row, CucmSettings settings)
    {
        var first = row[7]; // firstname
        var last = row[8];  // lastname
        var firstT = first?.Trim();
        var lastT = last?.Trim();

        // FirstLast requires BOTH firstname AND lastname to be present.
        if (string.IsNullOrEmpty(firstT) || string.IsNullOrEmpty(lastT)) return (null, null);

        // Apply the configured name format if provided.
        string rawName;
        if (!string.IsNullOrWhiteSpace(settings.NameFormat))
        {
            var format = settings.NameFormat;
            rawName = format
                .Replace("{FirstName}", firstT, StringComparison.Ordinal)
                .Replace("{LastName}", lastT, StringComparison.Ordinal);

            if (rawName.Contains("{FirstName}") || rawName.Contains("{LastName}"))
                rawName = $"{firstT} {lastT}";
        }
        else
        {
            rawName = $"{firstT} {lastT}";
        }

        // Apply name cleanup regex.
        var cleanedName = ApplyNameCleanup(rawName, settings);
        return (cleanedName, rawName);
    }

    private static string? ApplyNameCleanup(string? rawName, CucmSettings settings)
    {
        if (string.IsNullOrEmpty(rawName) || string.IsNullOrEmpty(settings.NameCleanupRegex))
            return rawName;

        try
        {
            var cleaned = System.Text.RegularExpressions.Regex.Replace(
                rawName, settings.NameCleanupRegex, settings.NameCleanupReplacement);
            return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned.Trim();
        }
        catch
        {
            return rawName;
        }
    }

    private (string? cleaned, string? raw) ResolveAxlFallbackFromRows(IReadOnlyList<CucmAxlClient.AxlRow> rows, string number, CucmSettings settings)
    {
        foreach (var row in rows)
        {
            var rowNumber = PhoneNormalizer.Normalize(row[0]);
            if (string.Equals(rowNumber, number, StringComparison.Ordinal))
            {
                // alertingname (col 1), display (col 4), description (col 3)
                var alertingName = row[1]?.Trim();
                var display = row[4]?.Trim();
                var description = row[3]?.Trim();

                if (!string.IsNullOrEmpty(alertingName))
                {
                    var cleaned = ApplyNameCleanup(alertingName, settings);
                    return (cleaned, alertingName);
                }
                if (!string.IsNullOrEmpty(display))
                {
                    var cleaned = ApplyNameCleanup(display, settings);
                    return (cleaned, display);
                }
                if (!string.IsNullOrEmpty(description))
                {
                    var cleaned = ApplyNameCleanup(description, settings);
                    return (cleaned, description);
                }
            }
        }

        return (null, null);
    }

    private async Task<string?> ResolveFromAxlCacheAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            if (_cache.TryGet(candidate, out var name, out var source) && !string.IsNullOrEmpty(name))
                return name;
        }

        // Bulk-load from AXL if the source is enabled and the cache is empty.
        if (settings.AxlEnabled && settings.AxlHost is not null)
        {
            var rows = await _axl.QueryAsync(settings, cancellationToken);
            if (rows is not null && rows.Count > 0)
            {
                _cache.LoadFromAxl(rows, settings);

                foreach (var candidate in candidates)
                {
                    if (_cache.TryGet(candidate, out var name, out var source) && !string.IsNullOrEmpty(name))
                        return name;
                }
            }
        }

        return null;
    }

    private async Task<string?> ResolveFromUdsAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            var name = await _uds.ResolveAsync(settings, candidate, cancellationToken);
            if (!string.IsNullOrEmpty(name))
            {
                CacheIfNeeded(settings, candidate, name, "Uds");
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a DID mapping: normalizes both the key and the value, then finds an exact match.
    /// The mapping is "fullDID=extension" per line.
    /// </summary>
    public string? ResolveDidMapping(CucmSettings settings, string number)
    {
        var mappings = ParseDidMappings(settings.DidMappings);
        if (mappings.Count == 0) return null;

        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            foreach (var mapping in mappings)
            {
                var keyCandidates = PhoneNormalizer.NormalizeCandidates(mapping.Key).ToList();
                foreach (var keyCandidate in keyCandidates)
                {
                    if (string.Equals(keyCandidate, candidate, StringComparison.Ordinal))
                        return PhoneNormalizer.Normalize(mapping.Value);
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<(string Key, string Value)> ParseDidMappings(string didMappings)
    {
        if (string.IsNullOrWhiteSpace(didMappings)) return Array.Empty<(string, string)>();

        var result = new List<(string, string)>();
        foreach (var line in didMappings.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            var eqIndex = trimmed.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == trimmed.Length - 1) continue;

            var key = trimmed[..eqIndex].Trim();
            var value = trimmed[(eqIndex + 1)..].Trim();
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
                result.Add((key, value));
        }

        return result;
    }

    private static IReadOnlyList<string> ParseSourcePriority(string priority)
    {
        if (string.IsNullOrWhiteSpace(priority)) return Array.Empty<string>();
        return priority.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
    }

    private void CacheIfNeeded(CucmSettings settings, string number, string name, string source, string? rawName = null)
    {
        lock (_gate)
        {
            _cache.Set(number, name, rawName, source, settings.CacheSeconds, settings.NegativeCacheSeconds);
        }
    }

    private static string NormalizeForDisplay(string? number) => PhoneNormalizer.Normalize(number) ?? string.Empty;

    private static string GetSourceForDisplay(CucmSettings settings)
    {
        var sources = ParseSourcePriority(settings.SourcePriority);
        return sources.FirstOrDefault(s => s.Equals("Axl", StringComparison.OrdinalIgnoreCase) ||
                                           s.Equals("Uds", StringComparison.OrdinalIgnoreCase)) ?? "CUCM";
    }

    private static string GetMatchedFieldForDisplay(CucmSettings settings)
    {
        return settings.NameFieldPriority.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .FirstOrDefault(f => !string.IsNullOrEmpty(f)) ?? "display";
    }
}

/// <summary>The result of a called-name resolution.</summary>
public sealed record CucmResolutionResult(
    string normalizedNumber,
    string source,
    string matchedField,
    string? name,
    double ElapsedMs,
    string? error,
    string? rawName = null)
{
    /// <summary>The display name: resolved name when found, otherwise the normalized number.</summary>
    public string DisplayName => !string.IsNullOrEmpty(name) ? name : normalizedNumber;
}
