using System.Globalization;
using System.Net;

namespace Nova.Portal;

/// <summary>
/// Writes one audit file per UTC day and keeps 90 days. Refusals from the same user and
/// source address are written at most once per minute; the repeats are counted and the count
/// goes into the next line that is written.
/// </summary>
public sealed class PortalAuditService
{
    private sealed class Refusal
    {
        public DateTimeOffset LastWriteUtc;
        public int Suppressed;
    }

    private readonly object _gate = new();
    private readonly string _folder;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _log;
    private readonly Dictionary<(string User, string Remote), Refusal> _refusals = new();

    public PortalAuditService(string dataFolder, TimeProvider clock, Action<string>? log = null)
    {
        _folder = Path.Combine(dataFolder, "logs");
        _clock = clock;
        _log = log;
    }

    public string Folder => _folder;

    public string FileFor(DateTimeOffset timeUtc) =>
        Path.Combine(_folder, $"audit-{timeUtc.UtcDateTime:yyyyMMdd}.log");

    public void Signin(string user, AccessKind kind, IPAddress? remote) =>
        Write(Entry(AuditEventKind.Signin, user, kind, remote));

    public void Refused(string user, AccessKind kind, IPAddress? remote)
    {
        var key = (user, PortalAudit.Address(remote));
        int suppressed;

        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_refusals.TryGetValue(key, out var record) && now - record.LastWriteUtc < PortalLimits.RefusalWindow)
            {
                record.Suppressed++;
                return;
            }

            suppressed = record?.Suppressed ?? 0;
            _refusals[key] = new Refusal { LastWriteUtc = now };
        }

        Write(Entry(AuditEventKind.Refused, user, kind, remote, suppressed: suppressed));
    }

    public void AccessChanged(string user, AccessKind kind, IPAddress? remote,
        IReadOnlyCollection<string> oldGroups, IReadOnlyCollection<string> newGroups) =>
        Write(Entry(AuditEventKind.AccessChanged, user, kind, remote, oldGroups.ToList(), newGroups.ToList()));

    public void Signout(string user, AccessKind kind, IPAddress? remote) =>
        Write(Entry(AuditEventKind.Signout, user, kind, remote));

    public void EccKeyGenerated(string user, AccessKind kind, IPAddress? remote) =>
        Write(Entry(AuditEventKind.EccKeyGenerated, user, kind, remote));

    public void EccSettingsChanged(string user, AccessKind kind, IPAddress? remote, string oldValue, string newValue) =>
        Write(new AuditEntry(_clock.GetUtcNow(), PortalAudit.EventName(AuditEventKind.EccSettingsChanged),
            user, PortalAudit.KindName(kind), PortalAudit.Address(remote),
            OldValue: oldValue, NewValue: newValue));

    public void EccRequest(string user, AccessKind kind, IPAddress? remote,
        string method, string path, int upstreamStatus, long durationMs) =>
        Write(new AuditEntry(_clock.GetUtcNow(), PortalAudit.EventName(AuditEventKind.EccRequest),
            user, PortalAudit.KindName(kind), PortalAudit.Address(remote),
            Method: method, Path: path, UpstreamStatus: upstreamStatus, DurationMs: durationMs));

    public void CdrKeyGenerated(string user, AccessKind kind, IPAddress? remote) =>
        Write(Entry(AuditEventKind.CdrKeyGenerated, user, kind, remote));

    public void CdrSettingsChanged(string user, AccessKind kind, IPAddress? remote, string oldValue, string newValue) =>
        Write(new AuditEntry(_clock.GetUtcNow(), PortalAudit.EventName(AuditEventKind.CdrSettingsChanged),
            user, PortalAudit.KindName(kind), PortalAudit.Address(remote),
            OldValue: oldValue, NewValue: newValue));

    public void CdrRequest(string user, AccessKind kind, IPAddress? remote,
        string method, string path, int upstreamStatus, long durationMs) =>
        Write(new AuditEntry(_clock.GetUtcNow(), PortalAudit.EventName(AuditEventKind.CdrRequest),
            user, PortalAudit.KindName(kind), PortalAudit.Address(remote),
            Method: method, Path: path, UpstreamStatus: upstreamStatus, DurationMs: durationMs));

    /// <summary>Deletes audit files older than the retention period.</summary>
    public void Cleanup()
    {
        try
        {
            if (!Directory.Exists(_folder)) return;
            var limit = _clock.GetUtcNow().UtcDateTime.Date.AddDays(-PortalLimits.AuditRetentionDays);

            foreach (var file in Directory.EnumerateFiles(_folder, "audit-*.log"))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                var text = name["audit-".Length..];
                if (text.Length == 8
                    && DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date)
                    && date < limit)
                    File.Delete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            _log?.Invoke("The audit log could not be cleaned up: " + e.Message);
        }
    }

    private void Write(AuditEntry entry)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            File.AppendAllText(FileFor(entry.TimeUtc), PortalAudit.ToJsonLine(entry) + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke("The audit log could not be written: " + e.Message);
        }
    }

    private AuditEntry Entry(AuditEventKind kind, string user, AccessKind access, IPAddress? remote,
        IReadOnlyList<string>? oldGroups = null, IReadOnlyList<string>? newGroups = null, int suppressed = 0) =>
        new(_clock.GetUtcNow(), PortalAudit.EventName(kind), user, PortalAudit.KindName(access),
            PortalAudit.Address(remote), oldGroups, newGroups, suppressed);
}
