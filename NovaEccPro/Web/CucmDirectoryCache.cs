using Microsoft.Extensions.Logging;
using NovaEccPro.Web;
using System.Text.RegularExpressions;

namespace NovaEccPro.Web;

/// <summary>
/// In-memory cache of CUCM directory names resolved via AXL/UDS.
/// Keys are normalized numbers. Names loaded from an AXL refresh are part of the directory
/// snapshot and never expire: the snapshot is replaced only by a successful refresh, or cleared
/// when settings are saved. UDS and PhoneBook entries expire after their TTL (positive or negative).
/// </summary>
public sealed class CucmDirectoryCache
{
    private readonly ILogger<CucmDirectoryCache> _logger;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private bool _hasSnapshot;

    public CucmDirectoryCache(ILogger<CucmDirectoryCache> logger)
        : this(logger, () => DateTimeOffset.UtcNow)
    {
    }

    /// <summary>Creates the cache with an injectable clock, so expiry can be tested without waiting.</summary>
    internal CucmDirectoryCache(ILogger<CucmDirectoryCache> logger, Func<DateTimeOffset> clock)
    {
        _logger = logger;
        _clock = clock;
    }

    public string? Get(string number) => TryGet(number, out var name, out _) ? name : null;

    public bool TryGet(string number, out string? name, out string? source)
    {
        lock (_gate)
        {
            var now = _clock();
            if (_entries.TryGetValue(number, out var entry))
            {
                if (entry.IsExpired(now))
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
            // The directory snapshot is authoritative: a UDS or PhoneBook result must not replace
            // a name that a successful AXL refresh put there.
            if (_entries.TryGetValue(number, out var existing) &&
                existing.IsSnapshot &&
                !string.IsNullOrEmpty(existing.Name))
            {
                return;
            }

            _entries[number] = new CacheEntry(
                name, rawName, source, CacheEntry.Lifetime(name, cacheSeconds, negativeCacheSeconds, _clock()), false);
        }
    }

    /// <summary>
    /// Returns the raw (pre-cleanup) name for a number, if cached.
    /// </summary>
    public string? GetRawName(string number)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(number, out var entry))
            {
                if (!entry.IsExpired(_clock())) return entry.RawName;
                _entries.Remove(number);
                return null;
            }
        }
        return null;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _hasSnapshot = false;
        }
    }

    /// <summary>True when a successful AXL refresh has loaded a snapshot since start or the last clear.</summary>
    public bool HasSnapshot
    {
        get { lock (_gate) return _hasSnapshot; }
    }

    /// <summary>
    /// Replaces the directory snapshot with the rows of one successful AXL refresh. The previous
    /// snapshot keeps serving lookups until the new one is built, and a refresh that yields no
    /// rows leaves it untouched. When a number appears on several rows (a shared line with more
    /// than one user) the name no longer depends on row order: the first row that has a name wins,
    /// ordered by last name, first name, display name and alerting name.
    /// </summary>
    public void LoadFromAxl(IReadOnlyList<CucmAxlClient.AxlRow> rows, CucmSettings settings)
    {
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(settings.NameFieldPriority)) return;

        var snapshot = new Dictionary<string, CacheEntry>(StringComparer.Ordinal);
        foreach (var group in rows.GroupBy(row => NormalizeForCache(row[0]), StringComparer.Ordinal))
        {
            if (string.IsNullOrEmpty(group.Key)) continue;

            var (name, rawName) = PickName(group, settings);
            // Snapshot entries carry no expiry: a refresh that fails cannot make names disappear.
            snapshot[group.Key] = new CacheEntry(name, rawName, "Axl", expiresAt: null, isSnapshot: true);
        }

        lock (_gate)
        {
            _entries.Clear();
            foreach (var entry in snapshot) _entries[entry.Key] = entry.Value;
            _hasSnapshot = true;
        }
    }

    private static (string? Name, string? RawName) PickName(IEnumerable<CucmAxlClient.AxlRow> rows, CucmSettings settings)
    {
        return rows
            .Select(row => (Row: row, Name: NameFromRow(row, settings)))
            .OrderBy(candidate => candidate.Name.Name is null)   // rows that resolve a name first
            .ThenBy(candidate => candidate.Row[8], StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.Row[7], StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.Row[4], StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.Row[1], StringComparer.OrdinalIgnoreCase)
            .Select(candidate => candidate.Name)
            .First();
    }

    /// <summary>
    /// Picks the name for one AXL row using the configured NameFieldPriority, NameFormat
    /// and NameCleanupRegex. Returns the cleaned name and the raw (pre-cleanup) name.
    /// </summary>
    public static (string? Name, string? RawName) NameFromRow(CucmAxlClient.AxlRow row, CucmSettings settings)
    {
        // Column order of the AXL query: dnorpattern, alertingname, alertingnameascii,
        // description, display, displayascii, label, firstname, lastname.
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

        foreach (var field in ParseNameFieldPriority(settings.NameFieldPriority))
        {
            string? rawValue;

            if (field.Equals("FirstLast", StringComparison.OrdinalIgnoreCase))
            {
                var first = colIndex.TryGetValue("firstname", out var fi) ? RowValue(row, fi) : null;
                var last = colIndex.TryGetValue("lastname", out var li) ? RowValue(row, li) : null;
                rawValue = BuildName(first, last, settings.NameFormat);
            }
            else
            {
                rawValue = colIndex.TryGetValue(field, out var idx) ? RowValue(row, idx) : null;
            }

            if (string.IsNullOrEmpty(rawValue)) continue;

            var cleaned = ApplyNameCleanup(rawValue, settings);
            if (!string.IsNullOrEmpty(cleaned)) return (cleaned, rawValue);
        }

        return (null, null);
    }

    private static string NormalizeForCache(string? value) => value?.Trim() ?? string.Empty;

    private static string? RowValue(CucmAxlClient.AxlRow row, int index) =>
        index < row.Count ? row[index] : null;

    private static string? BuildName(string? first, string? last, string? nameFormat)
    {
        var firstT = first?.Trim();
        var lastT = last?.Trim();

        // FirstLast needs both parts; with only one the next configured field is used.
        if (string.IsNullOrEmpty(firstT) || string.IsNullOrEmpty(lastT)) return null;

        if (string.IsNullOrWhiteSpace(nameFormat))
            return $"{firstT} {lastT}";

        return nameFormat
            .Replace("{FirstName}", firstT, StringComparison.Ordinal)
            .Replace("{LastName}", lastT, StringComparison.Ordinal);
    }

    /// <summary>
    /// Applies the configured name cleanup regex to a raw name.
    /// When the regex is empty, returns the raw name unchanged.
    /// </summary>
    private static string? ApplyNameCleanup(string? rawName, CucmSettings settings)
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
        public DateTimeOffset? ExpiresAt { get; }
        public bool IsSnapshot { get; }
        public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } expiresAt && now > expiresAt;

        public CacheEntry(string? name, string? rawName, string source, DateTimeOffset? expiresAt, bool isSnapshot)
        {
            Name = name;
            RawName = rawName;
            Source = source;
            ExpiresAt = expiresAt;
            IsSnapshot = isSnapshot;
        }

        /// <summary>
        /// Expiry for a UDS or PhoneBook entry: resolved names live for CacheSeconds, misses for
        /// NegativeCacheSeconds; a non-positive setting falls back to that entry kind's default.
        /// </summary>
        public static DateTimeOffset Lifetime(string? name, int cacheSeconds, int negativeCacheSeconds, DateTimeOffset now)
        {
            var lifetime = string.IsNullOrEmpty(name)
                ? (negativeCacheSeconds > 0 ? negativeCacheSeconds : 60)
                : (cacheSeconds > 0 ? cacheSeconds : 300);

            return now.AddSeconds(lifetime);
        }
    }
}
