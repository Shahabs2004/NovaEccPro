using System.Text.Json;

namespace Nova.Portal;

/// <summary>One allowed group: the name the owner typed and the SID found when it was saved.</summary>
public sealed record GroupEntry(string Name, string Sid);

/// <summary>Everything the owner can change at runtime. No secrets are stored here.</summary>
public sealed class PortalSettings
{
    public int Port { get; set; } = 8443;
    public string ListenAddress { get; set; } = "";
    public string CertificateThumbprint { get; set; } = "";
    public string EccBaseUrl { get; set; } = "http://127.0.0.1:8080";
    public string CdrBaseUrl { get; set; } = "http://127.0.0.1:8090";
    public string EmergencyGroupName { get; set; } = "NovaPortalAdmins";
    public string EmergencyGroupSid { get; set; } = "";
    public List<GroupEntry> AllowedDomainGroups { get; set; } = new();

    public PortalSettings Clone() => JsonSerializer.Deserialize<PortalSettings>(
        JsonSerializer.Serialize(this, PortalSettingsStore.Json), PortalSettingsStore.Json)!;
}

/// <summary>Fixed limits that are the same on every install.</summary>
public static class PortalLimits
{
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxGroups = 100;
    public const int MaxNameLength = 256;
    public const int AuditRetentionDays = 90;
    public const string LocalAdministratorsSid = "S-1-5-32-544";

    public static readonly TimeSpan SessionAbsolute = TimeSpan.FromHours(8);
    public static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan RefusalWindow = TimeSpan.FromMinutes(1);
}
