using System.Text;

namespace Nova.Portal.Tests;

/// <summary>A clock the test moves by hand.</summary>
public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// Values used by the tests. Every number and name here is a placeholder: well-known SIDs and
/// the documentation address ranges are used, never a real domain, user or address.
/// </summary>
internal static class TestData
{
    public const string UserName = "DOMAIN\\NovaUser";
    public const string GroupName = "DOMAIN\\NovaAdmins";
    public const string GroupSid = "S-1-5-21-111-222-333-1100";
    public const string OtherGroupSid = "S-1-5-21-111-222-333-1200";
    public const string EmergencySid = "S-1-5-21-111-222-333-1300";
    public const string LocalAdminsSid = "S-1-5-32-544";
    public const string EmergencyGroupName = "NovaPortalAdmins";

    // TEST-NET-1, TEST-NET-2 and the documentation prefix for IPv6.
    public const string OwnAddress = "192.0.2.10";
    public const string OtherAddress = "198.51.100.20";
    public const string OwnAddressV6 = "2001:db8::10";
    public const string OtherAddressV6 = "2001:db8::20";

    public static AccessSettings Domains(params string[] sids) =>
        new(sids.Select(sid => new GroupEntry(GroupName, sid)).ToList(), "");

    public static AccessSettings EmergencyOnly(string sid = EmergencySid) =>
        new(Array.Empty<GroupEntry>(), sid);
}
