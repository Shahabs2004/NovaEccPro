namespace NovaEccPro.Web;

public sealed record RequestRecord(
    long Id,
    DateTimeOffset TimeUtc,
    string CallerNumber,
    string CalledNumber,
    string? TransformedCalledNumber,
    string? Name,
    string? CalledName,
    string? CalledNameSource,
    string Decision,
    string Action,
    string? Rule,
    bool FromCache,
    double DurationMs,
    string RemoteAddress,
    int StatusCode,
    string? Error,
    string RequestXml,
    string ResponseXml);

public sealed record RequestStats(
    long Total,
    long Found,
    long NotFound,
    long CacheHits,
    long Errors,
    double LastMs,
    double AverageMs,
    long HealthChecks,
    DateTimeOffset? LastHealthCheckUtc);

public sealed class RequestLog
{
    private const int Capacity = 200;
    private readonly object _gate = new();
    private readonly LinkedList<RequestRecord> _items = new();
    private long _nextId;
    private long _total;
    private long _found;
    private long _cacheHits;
    private long _errors;
    private double _sumMs;
    private double _lastMs;
    private long _healthChecks;
    private DateTimeOffset? _lastHealthCheckUtc;

    public RequestRecord Add(RequestRecord record)
    {
        lock (_gate)
        {
            var stored = record with { Id = ++_nextId };
            _items.AddFirst(stored);
            while (_items.Count > Capacity) _items.RemoveLast();
            _total++;
            if (!string.IsNullOrWhiteSpace(stored.Name)) _found++;
            if (stored.FromCache) _cacheHits++;
            if (!string.IsNullOrWhiteSpace(stored.Error)) _errors++;
            _lastMs = stored.DurationMs;
            _sumMs += stored.DurationMs;
            return stored;
        }
    }

    public void RecordHealthCheck()
    {
        lock (_gate)
        {
            _healthChecks++;
            _lastHealthCheckUtc = DateTimeOffset.UtcNow;
        }
    }

    public RequestRecord[] Snapshot()
    {
        lock (_gate) return _items.ToArray();
    }

    public RequestStats GetStats()
    {
        lock (_gate)
        {
            return new RequestStats(
                _total,
                _found,
                _total - _found,
                _cacheHits,
                _errors,
                Math.Round(_lastMs, 1),
                _total == 0 ? 0 : Math.Round(_sumMs / _total, 1),
                _healthChecks,
                _lastHealthCheckUtc);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _total = _found = _cacheHits = _errors = _healthChecks = 0;
            _sumMs = _lastMs = 0;
            _lastHealthCheckUtc = null;
        }
    }

    /// <summary>Writes a caller name resolved after the response, leaving the record in place.</summary>
    internal void SetCallerName(long recordId, string? callerName)
    {
        lock (_gate)
        {
            var node = _items.First;
            while (node is not null)
            {
                if (node.Value.Id == recordId)
                {
                    node.Value = node.Value with { Name = callerName };
                    return;
                }
                node = node.Next;
            }
        }
    }

    internal void SetCalledName(long recordId, string calledName, string source)
    {
        lock (_gate)
        {
            var node = _items.First;
            while (node is not null)
            {
                if (node.Value.Id == recordId)
                {
                    // Update in place via LinkedList: remove and re-insert at the same position.
                    var updated = node.Value with
                    {
                        CalledName = calledName,
                        CalledNameSource = source
                    };
                    _items.Remove(node);
                    // Re-insert at the beginning to preserve the "newest first" order.
                    // Since the record was added at the front originally, and enough time may
                    // have passed that other records were added after it, we put it back at the front
                    // only if we want to preserve its position relative to newer records.
                    // For a called-name update that happens after the response, the record should
                    // remain in its original position (not jump to the front).
                    // Insert after the previous node if it exists, otherwise at the front.
                    var prev = node.Previous;
                    if (prev is not null)
                        _items.AddAfter(prev, updated);
                    else
                        _items.AddFirst(updated);
                    return;
                }
                node = node.Next;
            }
        }
    }
}