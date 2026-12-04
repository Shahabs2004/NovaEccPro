using Microsoft.Extensions.Logging;
using NovaEccPro.Web;
using System.Text.RegularExpressions;

namespace NovaEccPro.Web;

/// <summary>
/// In-memory cache of CUCM directory names resolved via AXL/UDS.
/// Keys are normalized numbers. Entries expire after their TTL (positive or negative).
/// </summary>
public sealed class CucmDirectoryCache
{
    private readonly ILogger<CucmDirectoryCache> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    public CucmDirectoryCache(ILogger<CucmDirectoryCache> logger) => _logger = logger;

    public string? Get(string number)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(number, out var entry) && !entry.Expired)
                return entry.Name;
            _entries.Remove(number);
        }
        return null;
    }

    public bool TryGet(string number, out string? name, out string? source)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(number, out var entry))
            {
                if (entry.Expired)
                {
                    _entries.Remove(number);
                    name = null;
                    source = null;
                    return false;
                }
                name = entry.Name;
                source = entry.Source;
                return true;
            }
        }
        name = null;
        source = null;
        return false;
    }

    public void Set(string number, string? name, string source, string? rawName, int cacheSeconds, int negativeCacheSeconds)
    {
        lock (_gate)
        {
            _entries[number] = new CacheEntry(name, rawName, source, cacheSeconds, negativeCacheSeconds);
        }
    }

    /// <summary>
    /// Returns the raw (pre-cleanup) name for a number, if cached.
    /// </summary>
    public string? GetRawName(string number)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(number, out var entry) && !entry.Expired)
                return entry.RawName;
            _entries.Remove(number);
        }
        return null;
    }

    /// <summary>
    /// Applies the configured name cleanup regex to a raw name.
    /// When the regex is empty, returns the raw name unchanged.
    /// </summary>
    public string? ApplyNameCleanup(string? rawName, CucmSettings settings) => ApplyNameCleanupStatic(rawName, settings);

    /// <summary>
    /// Applies the configured name cleanup regex to a raw name (static version).
    /// When the regex is empty, returns the raw name unchanged.
    /// </summary>
    private static string? ApplyNameCleanupStatic(string? rawName, CucmSettings settings)
    {
        if (string.IsNullOrEmpty(rawName) || string.IsNullOrEmpty(settings.NameCleanupRegex))
            return rawName;

        try
        {
            var cleaned = Regex.Replace(rawName, settings.NameCleanupRegex, settings.NameCleanupReplacement, RegexOptions.None);
            return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned.Trim();
        }
        catch
        {
            return rawName;
        }
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    public void LoadFromAxl(IReadOnlyList<CucmAxlClient.AxlRow> rows, CucmSettings settings)
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(settings.NameFieldPriority)) return;

        var nameFields = ParseNameFieldPriority(settings.NameFieldPriority);

        foreach (var row in rows)
        {
            var number = NormalizeForCache(row[0]);
            if (string.IsNullOrEmpty(number)) continue;

            var (name, rawName) = ResolveNameFromRow(row, nameFields, settings);
            Set(number, name, rawName, "Axl", settings.CacheSeconds, settings.NegativeCacheSeconds);
        }
    }

    private static string NormalizeForCache(string value) => value?.Trim() ?? string.Empty;

    private static (string? name, string? rawName) ResolveNameFromRow(CucmAxlClient.AxlRow row, IReadOnlyList<string> nameFields, CucmSettings settings)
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

            string? rawValue = null;
            string? cleanedName = null;

            if (f.Equals("FirstLast", StringComparison.OrdinalIgnoreCase))
            {
                var first = colIndex.TryGetValue("firstname", out var fi) && fi < row.Count ? row[fi] : null;
                var last = colIndex.TryGetValue("lastname", out var li) && li < row.Count ? row[li] : null;
                rawValue = BuildName(first, last, settings.NameFormat);
                cleanedName = ApplyNameCleanupStatic(rawValue, settings);
                if (!string.IsNullOrEmpty(cleanedName)) return (cleanedName, rawValue);
            }
            else if (colIndex.TryGetValue(f, out var idx) && idx < row.Count)
            {
                rawValue = row[idx];
                if (!string.IsNullOrEmpty(rawValue))
                {
                    cleanedName = ApplyNameCleanupStatic(rawValue, settings);
                    return (cleanedName, rawValue);
                }
            }
        }

        return (null, null);
    }

    private static string? BuildName(string? first, string? last, string? nameFormat)
    {
        var firstT = first?.Trim();
        var lastT = last?.Trim();

        if (string.IsNullOrEmpty(firstT) && string.IsNullOrEmpty(lastT)) return null;

        if (!string.IsNullOrWhiteSpace(nameFormat))
        {
            var format = nameFormat;
            var result = format
                .Replace("{FirstName}", firstT ?? string.Empty, StringComparison.Ordinal)
                .Replace("{LastName}", lastT ?? string.Empty, StringComparison.Ordinal);

            if (!result.Contains("{FirstName}") && !result.Contains("{LastName}"))
                return result;
        }

        return string.Join(" ", new[] { firstT, lastT }.Where(s => !string.IsNullOrEmpty(s)));
    }

    private static IReadOnlyList<string> ParseNameFieldPriority(string priority)
    {
        if (string.IsNullOrWhiteSpace(priority)) return Array.Empty<string>();

        return priority.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
    }

    private sealed class CacheEntry
    {
        public string? Name { get; }
        public string? RawName { get; }
        public string Source { get; }
        public DateTimeOffset ExpiresAt { get; }
        public bool Expired => DateTimeOffset.UtcNow > ExpiresAt;

        public CacheEntry(string? name, string? rawName, string source, int cacheSeconds, int negativeCacheSeconds)
        {
            Name = name;
            RawName = rawName;
            Source = source;
            var lifetime = (!string.IsNullOrEmpty(name) ? cacheSeconds : negativeCacheSeconds) > 0
                ? (cacheSeconds > 0 ? cacheSeconds : 300)
                : (negativeCacheSeconds > 0 ? negativeCacheSeconds : 60);
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
        }
    }
}
