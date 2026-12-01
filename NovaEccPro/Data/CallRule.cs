using System.Text.RegularExpressions;
using NovaEccPro;

namespace NovaEccPro.Data;

/// <summary>
/// A routing rule evaluated against the caller/called number of a CUCM route request.
/// Action is one of: permit, deny, divert.
/// </summary>
public sealed record CallRule(
    int Id,
    string Name,
    int Priority,
    bool Enabled,
    string MatchOn,
    string MatchType,
    string Pattern,
    string Action,
    string? Destination,
    string? Reason,
    string? AnnouncementId,
    string? ResetHistory,
    string? ModifyCallingNumber,
    DateTime UpdatedAt)
{
    public bool Matches(string caller, string called)
    {
        var value = MatchOn.Equals("called", StringComparison.OrdinalIgnoreCase) ? called : caller;

        if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(Pattern)) return false;

        var normalizedPattern = PhoneNormalizer.IsPhoneLike(Pattern) ? PhoneNormalizer.Normalize(Pattern) : Pattern;
        var p = string.IsNullOrWhiteSpace(normalizedPattern) ? Pattern : normalizedPattern;

        var values = PhoneNormalizer.NormalizeCandidates(value).ToList();
        if (values.Count == 0) values.Add(value);

        return values.Any(v => MatchType.ToLowerInvariant() switch
        {
            "exact" => string.Equals(v, p, StringComparison.OrdinalIgnoreCase),
            "prefix" => v.StartsWith(p, StringComparison.OrdinalIgnoreCase),
            "wildcard" => WildcardMatch(v, p),
            "regex" => RegexMatch(v, p),
            _ => string.Equals(v, p, StringComparison.OrdinalIgnoreCase)
        });
    }

    /// <summary>Supports * (any characters) and ? (single character).</summary>
    private static bool WildcardMatch(string value, string pattern)
    {
        var expression = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*", StringComparison.Ordinal)
            .Replace("\\?", ".", StringComparison.Ordinal) + "$";

        return RegexMatch(value, expression);
    }

    private static bool RegexMatch(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>Input model for rule create/update (no Id / timestamps).</summary>
public sealed record CallRuleInput(
    string Name,
    int Priority,
    bool Enabled,
    string MatchOn,
    string MatchType,
    string Pattern,
    string Action,
    string? Destination,
    string? Reason,
    string? AnnouncementId,
    string? ResetHistory,
    string? ModifyCallingNumber)
{
    public static CallRuleInput From(CallRule rule) => new(
        rule.Name, rule.Priority, rule.Enabled, rule.MatchOn, rule.MatchType, rule.Pattern,
        rule.Action, rule.Destination, rule.Reason, rule.AnnouncementId, rule.ResetHistory,
        rule.ModifyCallingNumber);

    /// <summary>Normalises and validates; returns a friendly error when invalid.</summary>
    public bool Validate(out CallRuleInput normalized, out string error)
    {
        var name = Name?.Trim() ?? string.Empty;
        var matchOn = (MatchOn ?? "caller").Trim().ToLowerInvariant();
        var matchType = (MatchType ?? "wildcard").Trim().ToLowerInvariant();
        var pattern = Pattern?.Trim() ?? string.Empty;
        if (PhoneNormalizer.IsPhoneLike(pattern)) pattern = PhoneNormalizer.Normalize(pattern);
        var action = (Action ?? "permit").Trim().ToLowerInvariant();
        var destination = Normalize(Destination);
        var reason = Normalize(Reason);
        var announcement = Normalize(AnnouncementId);
        var reset = Normalize(ResetHistory)?.ToLowerInvariant();
        var modifyCalling = Normalize(ModifyCallingNumber);
        if (PhoneNormalizer.IsPhoneLike(modifyCalling)) modifyCalling = PhoneNormalizer.Normalize(modifyCalling);

        normalized = this;

        if (name.Length == 0) { error = "Rule name is required."; return false; }
        if (name.Length > 128) { error = "Rule name must be 128 characters or fewer."; return false; }
        if (pattern.Length == 0) { error = "Match pattern is required."; return false; }
        if (matchOn is not ("caller" or "called")) { error = "Match field must be caller or called."; return false; }
        if (matchType is not ("exact" or "prefix" or "wildcard" or "regex")) { error = "Match type must be exact, prefix, wildcard or regex."; return false; }
        if (action is not ("permit" or "deny" or "divert")) { error = "Action must be permit, deny or divert."; return false; }

        if (matchType == "regex")
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException ex)
            {
                error = "Invalid regular expression: " + ex.Message;
                return false;
            }
        }

        if (action == "divert" && destination.Length == 0)
        {
            error = "A divert rule needs a destination number (or the word voicemail).";
            return false;
        }

        if (action != "divert") destination = string.Empty;

        if (reset is not (null or "" or "resetlasthop" or "resetallhops"))
        {
            error = "Call history reset must be resetLastHop or resetAllHops.";
            return false;
        }

        normalized = new CallRuleInput(
            name,
            Math.Clamp(Priority, 0, 100000),
            Enabled,
            matchOn,
            matchType,
            pattern,
            action,
            destination,
            reason,
            announcement,
            string.IsNullOrEmpty(reset) ? null : (reset == "resetlasthop" ? "resetLastHop" : "resetAllHops"),
            modifyCalling);

        error = string.Empty;
        return true;
    }

    private static string Normalize(string? value) => value?.Trim() ?? string.Empty;
}

/// <summary>Cached access to the rule table for the call path.</summary>
public sealed class CallRuleStore
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(15);

    private readonly Database _database;
    private readonly ILogger<CallRuleStore> _logger;
    private readonly object _gate = new();

    private IReadOnlyList<CallRule> _cached = Array.Empty<CallRule>();
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    public CallRuleStore(Database database, ILogger<CallRuleStore> logger)
    {
        _database = database;
        _logger = logger;
    }

    public void Invalidate()
    {
        lock (_gate) _cachedAt = DateTimeOffset.MinValue;
    }

    public async Task<IReadOnlyList<CallRule>> GetAllAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (DateTimeOffset.UtcNow - _cachedAt < CacheTtl) return _cached;
        }

        var rules = await _database.ListRulesAsync(cancellationToken);

        lock (_gate)
        {
            _cached = rules;
            _cachedAt = DateTimeOffset.UtcNow;
        }

        return rules;
    }

    /// <summary>Returns the highest-priority matching rule, or null. Never throws on a cold/broken database.</summary>
    public async Task<CallRule?> MatchAsync(string caller, string called, CancellationToken cancellationToken)
    {
        try
        {
            var rules = await GetAllAsync(cancellationToken);

            return rules
                .Where(rule => rule.Enabled)
                .OrderBy(rule => rule.Priority)
                .ThenBy(rule => rule.Id)
                .FirstOrDefault(rule => rule.Matches(caller, called));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Rule evaluation failed; the default action will be used");
            return null;
        }
    }
}
