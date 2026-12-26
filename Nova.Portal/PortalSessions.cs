using System.Collections.Concurrent;

namespace Nova.Portal;

public sealed record PortalSession(string Token, string UserName, IReadOnlyList<string> Sids);

/// <summary>
/// Random session tokens kept in memory. Each session has an 8 hour absolute limit and a
/// 30 minute idle limit. A restart of the service signs everyone out.
/// </summary>
public sealed class PortalSessions
{
    public const string CookieName = "nova.portal";

    private sealed record Record(string UserName, IReadOnlyList<string> Sids, DateTimeOffset CreatedUtc, DateTimeOffset LastSeenUtc);

    private readonly ConcurrentDictionary<string, Record> _records = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;

    public PortalSessions(TimeProvider clock) => _clock = clock;

    public int Count => _records.Count;

    public string Start(string userName, IReadOnlyCollection<string> sids)
    {
        var now = _clock.GetUtcNow();
        var token = PortalCookies.NewToken();
        _records[token] = new Record(userName, sids.ToList(), now, now);
        return token;
    }

    /// <summary>The session when the token is inside both limits, otherwise null. Extends the idle time.</summary>
    public PortalSession? Touch(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_records.TryGetValue(token, out var record)) return null;

        var now = _clock.GetUtcNow();
        if (now - record.CreatedUtc >= PortalLimits.SessionAbsolute
            || now - record.LastSeenUtc >= PortalLimits.SessionIdle)
        {
            _records.TryRemove(token, out _);
            return null;
        }

        _records[token] = record with { LastSeenUtc = now };
        return new PortalSession(token, record.UserName, record.Sids);
    }

    public void End(string? token)
    {
        if (!string.IsNullOrEmpty(token)) _records.TryRemove(token, out _);
    }

    public void EndAll() => _records.Clear();
}
