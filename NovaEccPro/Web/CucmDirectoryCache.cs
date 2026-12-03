using Microsoft.Extensions.Logging;
using NovaEccPro.Web;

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

    public void Set(string number, string? name, string source, int cacheSeconds, int negativeCacheSeconds)
    {
        lock (_gate)
        {
            _entries[number] = new CacheEntry(name, source, cacheSeconds, negativeCacheSeconds);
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

            var name = ResolveNameFromRow(row, nameFields, settings.NameFormat);
            Set(number, name, "Axl", settings.CacheSeconds, settings.NegativeCacheSeconds);
        }
    }

    private static string NormalizeForCache(string value) => value?.Trim() ?? string.Empty;

    private static string? ResolveNameFromRow(CucmAxlClient.AxlRow row, IReadOnlyList<string> nameFields, string nameFormat)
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
                var name = BuildName(first, last, nameFormat);
                if (!string.IsNullOrEmpty(name)) return name;
            }
            else if (colIndex.TryGetValue(f, out var idx) && idx < row.Count)
            {
                var value = row[idx];
                if (!string.IsNullOrEmpty(value)) return value;
            }
        }

        return null;
    }

    private static string? BuildName(string? first, string? last, string nameFormat)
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
        public string Source { get; }
        public DateTimeOffset ExpiresAt { get; }
        public bool Expired => DateTimeOffset.UtcNow > ExpiresAt;

        public CacheEntry(string? name, string source, int cacheSeconds, int negativeCacheSeconds)
        {
            Name = name;
            Source = source;
            var lifetime = (!string.IsNullOrEmpty(name) ? cacheSeconds : negativeCacheSeconds) > 0
                ? (cacheSeconds > 0 ? cacheSeconds : 300)
                : (negativeCacheSeconds > 0 ? negativeCacheSeconds : 60);
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(lifetime);
        }
    }
}
