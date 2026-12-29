using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nova.Portal;

public enum AuditEventKind { Signin, Refused, AccessChanged, Signout, EccRequest, EccKeyGenerated, EccSettingsChanged, CdrRequest, CdrKeyGenerated, CdrSettingsChanged }

public sealed record AuditEntry(
    DateTimeOffset TimeUtc,
    string Event,
    string User,
    string Kind,
    string Remote,
    IReadOnlyList<string>? OldGroups = null,
    IReadOnlyList<string>? NewGroups = null,
    int Suppressed = 0,
    string? Method = null,
    string? Path = null,
    int? UpstreamStatus = null,
    long? DurationMs = null,
    string? OldValue = null,
    string? NewValue = null);

/// <summary>One JSON object per line. It holds no tokens, cookies or passwords.</summary>
public static class PortalAudit
{
    private sealed record Line(
        string timeUtc, string @event, string user, string kind, string remote,
        IReadOnlyList<string>? oldGroups, IReadOnlyList<string>? newGroups, int suppressed,
        string? method, string? path, int? upstreamStatus, long? durationMs,
        string? oldValue, string? newValue);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string ToJsonLine(AuditEntry entry) => JsonSerializer.Serialize(
        new Line(entry.TimeUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            entry.Event, entry.User, entry.Kind, entry.Remote,
            entry.OldGroups, entry.NewGroups, entry.Suppressed,
            entry.Method, entry.Path, entry.UpstreamStatus, entry.DurationMs,
            entry.OldValue, entry.NewValue), Json);

    public static string EventName(AuditEventKind kind) => kind switch
    {
        AuditEventKind.Signin => "signin",
        AuditEventKind.Refused => "refused",
        AuditEventKind.AccessChanged => "access-changed",
        AuditEventKind.EccRequest => "ecc-request",
        AuditEventKind.EccKeyGenerated => "ecc-key-generated",
        AuditEventKind.EccSettingsChanged => "ecc-settings-changed",
        AuditEventKind.CdrRequest => "cdr-request",
        AuditEventKind.CdrKeyGenerated => "cdr-key-generated",
        AuditEventKind.CdrSettingsChanged => "cdr-settings-changed",
        _ => "signout"
    };

    public static string KindName(AccessKind kind) => kind switch
    {
        AccessKind.Domain => "domain",
        AccessKind.Emergency => "emergency",
        AccessKind.Bootstrap => "bootstrap",
        _ => "none"
    };

    public static string Address(IPAddress? address) =>
        address is null ? "" : SidFormat.Normalize(address)!.ToString();
}
