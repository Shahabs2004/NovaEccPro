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

        var sources = ParseSourcePriority(settings.SourcePriority);
        var phoneBookFirst = sources.Count == 0 ||
            sources[0].Equals("PhoneBook", StringComparison.OrdinalIgnoreCase);
        string? phoneBookError = null;

        // Check PhoneBook for the original DID (transformedCalledNumber, or calledNumber if no transform).
        if (!string.IsNullOrEmpty(primaryNumber))
        {
            // The direct PhoneBook lookup runs before the other sources only when PhoneBook is
            // the first configured source; otherwise the priority loop below applies the order.
            if (phoneBookFirst)
            {
                var (phoneBookName, lookupError) = await LookupPhoneBookAsync(primaryNumber, cancellationToken);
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
                // Keep the error but let the remaining sources answer; report it only if
                // nothing resolves the name.
                phoneBookError = lookupError;
            }

            // Check DID mapping: look up the mapped extension.
            var mapped = ResolveDidMapping(settings, primaryNumber);
            if (!string.IsNullOrEmpty(mapped))
            {
                var (mappedName, _, mappedRawName, _) = await ResolveFromSourcesAsync(settings, mapped, cancellationToken);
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
                        var (cucmName, cucmSource, cucmRawName, cucmError) = await ResolveFromSourcesAsync(settings, primaryNumber, cancellationToken);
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
            if (!string.IsNullOrEmpty(cucmError))
            {
                return new CucmResolutionResult(
                    normalizedNumber: primaryNumber,
                    source: "Error",
                    matchedField: GetMatchedFieldForDisplay(settings),
                    name: null,
                    ElapsedMs: 0,
                    error: cucmError,
                    rawName: null);
            }
        }

        // No name found. A failed PhoneBook lookup is reported instead of a bare number.
        if (!string.IsNullOrEmpty(phoneBookError))
        {
            return new CucmResolutionResult(
                normalizedNumber: primaryNumber ?? normalizedCalled ?? string.Empty,
                source: "Error",
                matchedField: "CallerNumber",
                name: null,
                ElapsedMs: 0,
                error: phoneBookError,
                rawName: null);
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

    private async Task<(string? name, string? error)> LookupPhoneBookAsync(string number, CancellationToken cancellationToken)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            try
            {
                var (name, error) = await _database.LookupAsync(candidate, cancellationToken);
                if (!string.IsNullOrEmpty(name)) return (name, null);
                if (!string.IsNullOrEmpty(error)) return (null, error);
            }
            catch
            {
                // Try next candidate.
            }
        }

        return (null, null);
    }

    /// <summary>
    /// Resolves a name using the configured source priority. First source in SourcePriority
    /// that returns a name wins. Within each source, NameFieldPriority determines which field to use.
    /// </summary>
    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromSourcesAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var sources = ParseSourcePriority(settings.SourcePriority);
        string? firstError = null;

        foreach (var source in sources)
        {
            var (name, resolvedSource, rawName, error) = await ResolveFromSingleSourceAsync(settings, source, number, cancellationToken);
            if (!string.IsNullOrEmpty(name))
                return (name, resolvedSource, rawName, null);
            if (!string.IsNullOrEmpty(error) && firstError is null)
                firstError = error;
        }

        return (null, "", null, firstError);
    }

    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromSingleSourceAsync(CucmSettings settings, string source, string number, CancellationToken cancellationToken)
    {
        return source.ToLowerInvariant() switch
        {
            "phonebook" => await ResolveFromPhoneBookSourceAsync(settings, number, cancellationToken),
            "axl" => await ResolveFromAxlSourceAsync(settings, number, cancellationToken),
            "uds" => await ResolveFromUdsSourceAsync(settings, number, cancellationToken),
            _ => (null, "", null, null)
        };
    }

    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromPhoneBookSourceAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var (phoneBookName, phoneBookError) = await LookupPhoneBookAsync(number, cancellationToken);
        if (!string.IsNullOrEmpty(phoneBookName))
        {
            CacheIfNeeded(settings, number, phoneBookName, "PhoneBook", null);
            return (phoneBookName, "PhoneBook", phoneBookName, null);
        }
        return (null, "", null, phoneBookError);
    }

    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromAxlSourceAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        // Look in the cache first (bulk-loaded by background service).
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            if (_cache.TryGet(candidate, out var cachedName, out var _) && !string.IsNullOrEmpty(cachedName))
            {
                var rawName = _cache.GetRawName(candidate);
                return (cachedName, "Axl", rawName, null);
            }
        }

        // Bulk-load from AXL if enabled.
        if (settings.AxlEnabled && settings.AxlHost is not null)
        {
            var rows = await GetAxlRowsAsync(settings, cancellationToken);
            if (rows is not null && rows.Count > 0)
            {
                var (name, rawName) = ResolveFromAxlRows(settings, rows, number);
                if (!string.IsNullOrEmpty(name))
                    return (name, "Axl", rawName, null);
            }
        }

        return (null, "", null, null);
    }

    private (string? name, string? rawName) ResolveFromAxlRows(CucmSettings settings, IReadOnlyList<CucmAxlClient.AxlRow> rows, string number)
    {
        var nameFields = ParseNameFieldPriority(settings.NameFieldPriority);

        static IReadOnlyList<string> ParseNameFieldPriority(string priority)
        {
            if (string.IsNullOrWhiteSpace(priority)) return Array.Empty<string>();
            return priority.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();
        }
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add(number);

        foreach (var candidate in candidates)
        {
            foreach (var row in rows)
            {
                var rowNumber = PhoneNormalizer.Normalize(row[0]);
                if (!string.Equals(rowNumber, candidate, StringComparison.Ordinal)) continue;

                var (name, raw) = ResolveNameFromRowCache(settings, row, nameFields);
                if (!string.IsNullOrEmpty(name)) return (name, raw);
            }
        }

        return (null, null);
    }

    private (string? name, string? rawName) ResolveNameFromRowCache(CucmSettings settings, CucmAxlClient.AxlRow row, IReadOnlyList<string> nameFields)
    {
        var colIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["dnorpattern"] = 0,
            ["alertingname"] = 1,
            ["alertingnameascii"] = 2,
            ["description"] = 3,
            ["display"] = 4,
            ["displayascii"] = 5,
            ["label"] = 6,
            ["firstname"] = 7,
            ["lastname"] = 8
        };

        foreach (var field in nameFields)
        {
            var f = field.Trim();
            if (string.IsNullOrEmpty(f)) continue;

            if (f.Equals("FirstLast", StringComparison.OrdinalIgnoreCase))
            {
                var first = colIndex.TryGetValue("firstname", out var fi) && fi < row.Count ? row[fi] : null;
                var last = colIndex.TryGetValue("lastname", out var li) && li < row.Count ? row[li] : null;
                var firstT = first?.Trim();
                var lastT = last?.Trim();

                if (string.IsNullOrEmpty(firstT) || string.IsNullOrEmpty(lastT)) continue;

                var rawName = !string.IsNullOrWhiteSpace(settings.NameFormat)
                    ? settings.NameFormat.Replace("{FirstName}", firstT, StringComparison.Ordinal).Replace("{LastName}", lastT, StringComparison.Ordinal)
                    : $"{firstT} {lastT}";

                if (rawName.Contains("{FirstName}") || rawName.Contains("{LastName}"))
                    rawName = $"{firstT} {lastT}";

                var cleaned = _cache.ApplyNameCleanup(rawName, settings);
                if (!string.IsNullOrEmpty(cleaned)) return (cleaned, rawName);
            }
            else if (colIndex.TryGetValue(f, out var idx) && idx < row.Count)
            {
                var rawValue = row[idx];
                if (!string.IsNullOrEmpty(rawValue))
                {
                    var cleaned = _cache.ApplyNameCleanup(rawValue, settings);
                    if (!string.IsNullOrEmpty(cleaned)) return (cleaned, rawValue);
                }
            }
        }

        return (null, null);
    }

    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromUdsSourceAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        var udsName = await ResolveFromUdsAsync(settings, number, cancellationToken);
        if (!string.IsNullOrEmpty(udsName))
        {
            CacheIfNeeded(settings, number, udsName, "Uds", udsName);
            return (udsName, "Uds", udsName, null);
        }
        return (null, "", null, null);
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
