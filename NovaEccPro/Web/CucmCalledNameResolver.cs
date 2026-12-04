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

        if (!string.IsNullOrEmpty(primaryNumber))
        {
            var sources = ParseSourcePriority(settings.SourcePriority);

            // The direct PhoneBook lookup runs before the other sources only when PhoneBook is
            // the first configured source; otherwise the priority loop below applies the order.
            if (sources.Count == 0 || sources[0].Equals("PhoneBook", StringComparison.OrdinalIgnoreCase))
            {
                var (phoneBookName, _) = await LookupPhoneBookAsync(primaryNumber, cancellationToken);
                if (!string.IsNullOrEmpty(phoneBookName))
                {
                    CacheIfNeeded(settings, primaryNumber, phoneBookName, "PhoneBook");
                    return Found(primaryNumber, "PhoneBook", "CallerNumber", phoneBookName, phoneBookName);
                }
                // A failed lookup is not fatal: the sources below still get a chance, and a
                // lookup error they hit is reported if nothing resolves the name.
            }

            // Check DID mapping: look up the mapped extension.
            var mapped = ResolveDidMapping(settings, primaryNumber);
            if (!string.IsNullOrEmpty(mapped))
            {
                var (mappedName, _, mappedRawName, _) = await ResolveFromSourcesAsync(settings, mapped, cancellationToken);
                if (!string.IsNullOrEmpty(mappedName))
                {
                    CacheIfNeeded(settings, primaryNumber, mappedName, "PhoneBook", mappedRawName);
                    return Found(primaryNumber, "PhoneBook", "DID mapping", mappedName, mappedRawName);
                }
            }

            // Fall back to AXL/UDS for the called number (or DID if no mapping).
            var (cucmName, cucmSource, cucmRawName, cucmError) = await ResolveFromSourcesAsync(settings, primaryNumber, cancellationToken);
            if (!string.IsNullOrEmpty(cucmName))
            {
                CacheIfNeeded(settings, primaryNumber, cucmName, cucmSource, cucmRawName);
                return Found(primaryNumber, cucmSource, GetMatchedFieldForDisplay(settings), cucmName, cucmRawName);
            }
            if (!string.IsNullOrEmpty(cucmError))
                return Failed(primaryNumber, GetMatchedFieldForDisplay(settings), cucmError);
        }

        // No name found: return the normalized number.
        return Found(primaryNumber ?? normalizedCalled ?? string.Empty, "Number", string.Empty, null, null);
    }

    private static CucmResolutionResult Found(string number, string source, string matchedField, string? name, string? rawName) =>
        new(number, source, matchedField, name, ElapsedMs: 0, error: null, rawName: rawName);

    private static CucmResolutionResult Failed(string number, string matchedField, string error) =>
        new(number, "Error", matchedField, name: null, ElapsedMs: 0, error: error, rawName: null);

    private async Task<(string? name, string? error)> LookupPhoneBookAsync(string number, CancellationToken cancellationToken)
    {
        foreach (var candidate in Candidates(number))
        {
            var (name, error) = await _database.LookupAsync(candidate, cancellationToken);
            if (!string.IsNullOrEmpty(name)) return (name, null);
            if (!string.IsNullOrEmpty(error)) return (null, error);
        }

        return (null, null);
    }

    /// <summary>
    /// Resolves a name using the configured source priority. First source in SourcePriority
    /// that returns a name wins. Within each source, NameFieldPriority determines which field to use.
    /// </summary>
    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromSourcesAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        string? firstError = null;

        foreach (var source in ParseSourcePriority(settings.SourcePriority))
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
            CacheIfNeeded(settings, number, phoneBookName, "PhoneBook");
            return (phoneBookName, "PhoneBook", phoneBookName, null);
        }
        return (null, "", null, phoneBookError);
    }

    private async Task<(string? name, string source, string? rawName, string? error)> ResolveFromAxlSourceAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        // Look in the cache first (bulk-loaded by background service).
        foreach (var candidate in Candidates(number))
        {
            if (_cache.TryGet(candidate, out var cachedName, out _) && !string.IsNullOrEmpty(cachedName))
                return (cachedName, "Axl", _cache.GetRawName(candidate), null);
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

    private static (string? name, string? rawName) ResolveFromAxlRows(CucmSettings settings, IReadOnlyList<CucmAxlClient.AxlRow> rows, string number)
    {
        foreach (var candidate in Candidates(number))
        {
            foreach (var row in rows)
            {
                if (!string.Equals(PhoneNormalizer.Normalize(row[0]), candidate, StringComparison.Ordinal)) continue;

                var (name, rawName) = CucmDirectoryCache.NameFromRow(row, settings);
                if (!string.IsNullOrEmpty(name)) return (name, rawName);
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
            // Keep the resolved-name cache in step with the rows just fetched.
            _cache.LoadFromAxl(rows, settings);
        }

        return rows;
    }

    private async Task<string?> ResolveFromUdsAsync(CucmSettings settings, string number, CancellationToken cancellationToken)
    {
        foreach (var candidate in Candidates(number))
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
    /// Returns a cached name for one configured source. Never calls AXL, UDS or SQL, so it is
    /// safe on the CUCM request path.
    /// </summary>
    public bool TryGetCached(CucmSettings settings, string? number, string source, out string? name)
    {
        name = null;
        var normalized = PhoneNormalizer.Normalize(number);
        if (string.IsNullOrEmpty(normalized)) return false;

        foreach (var candidate in Candidates(normalized))
        {
            if (!_cache.TryGet(candidate, out var cachedName, out var cachedSource)) continue;
            if (string.IsNullOrEmpty(cachedName)) continue;
            if (!string.Equals(cachedSource, source, StringComparison.OrdinalIgnoreCase)) continue;

            name = cachedName;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves a DID mapping: normalizes both the key and the value, then finds an exact match.
    /// The mapping is "fullDID=extension" per line.
    /// </summary>
    public string? ResolveDidMapping(CucmSettings settings, string number)
    {
        var mappings = ParseDidMappings(settings.DidMappings);
        if (mappings.Count == 0) return null;

        foreach (var candidate in Candidates(number))
        {
            foreach (var mapping in mappings)
            {
                foreach (var keyCandidate in Candidates(mapping.Key))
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

    /// <summary>Splits a configured source priority list ("," or ";" separated).</summary>
    public static IReadOnlyList<string> ParseSourcePriority(string priority)
    {
        if (string.IsNullOrWhiteSpace(priority)) return Array.Empty<string>();
        return priority.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
    }

    /// <summary>
    /// Candidate forms of a number, falling back to the raw value when normalization yields none.
    /// </summary>
    private static List<string> Candidates(string? number)
    {
        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add((number ?? string.Empty).Trim());
        return candidates;
    }

    private void CacheIfNeeded(CucmSettings settings, string number, string name, string source, string? rawName = null)
        => _cache.Set(number, name, source, rawName, settings.CacheSeconds, settings.NegativeCacheSeconds);

    private static string NormalizeForDisplay(string? number) => PhoneNormalizer.Normalize(number) ?? string.Empty;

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
