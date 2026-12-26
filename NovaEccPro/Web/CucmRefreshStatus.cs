namespace NovaEccPro.Web;

/// <summary>
/// In-memory status of the last AXL directory refresh: when it ran (UTC), the outcome,
/// the row count and a short redacted reason. Updated by the background loop and by the
/// manual Refresh button. Never saved to settings or the database.
/// </summary>
public sealed class CucmRefreshStatus
{
    private const int MaxReasonLength = 200;
    private readonly object _gate = new();
    private CucmRefreshStatusSnapshot _snapshot = CucmRefreshStatusSnapshot.Empty;

    public CucmRefreshStatusSnapshot Snapshot()
    {
        lock (_gate) return _snapshot;
    }

    public void Record(CucmRefreshResult result, CucmSettings settings, DateTimeOffset now)
    {
        var outcome = result.Ok
            ? "ok"
            : string.Equals(result.ErrorType, "Empty", StringComparison.Ordinal) ? "empty" : "failed";
        var reason = result.Ok ? string.Empty : LogRedaction.Redact(result.ErrorText ?? result.Message, settings);
        if (reason.Length > MaxReasonLength) reason = reason[..MaxReasonLength] + "…";

        lock (_gate)
        {
            _snapshot = new CucmRefreshStatusSnapshot(now, outcome, result.Rows, reason);
        }
    }
}

/// <summary>Snapshot of the last directory refresh; empty fields before the first refresh.</summary>
public sealed record CucmRefreshStatusSnapshot(DateTimeOffset? LastRefreshUtc, string? Result, int Rows, string Reason)
{
    public static readonly CucmRefreshStatusSnapshot Empty = new(null, null, 0, string.Empty);
}
