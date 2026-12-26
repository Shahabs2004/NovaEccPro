using System.Net;

namespace Nova.Portal.Tests;

public class LockOutGuardTests
{
    private static AccessContext Saver(params string[] sids) =>
        new(true, TestData.UserName, sids, IPAddress.Loopback, IPAddress.Loopback);

    private static AccessSettings Settings(params string[] sids) => new(
        sids.Select(sid => new GroupEntry(TestData.GroupName, sid)).ToList(), TestData.EmergencySid);

    private static AccessSettings EmergencySettings() => new(
        Array.Empty<GroupEntry>(), TestData.EmergencySid);

    [Fact]
    public void DomainSaverRemovedByOwnChangeIsRefused()
    {
        var result = AccessChangeGuard.Check(
            Saver(TestData.GroupSid), Settings(TestData.GroupSid),
            Settings(TestData.OtherGroupSid));

        Assert.False(result.Allowed);
        Assert.Equal(AccessChangeGuard.LockOutMessage, result.Message);
    }

    [Fact]
    public void DomainSaverKeptByChangeIsAllowed()
    {
        var result = AccessChangeGuard.Check(
            Saver(TestData.GroupSid), Settings(TestData.GroupSid),
            Settings(TestData.GroupSid, TestData.OtherGroupSid));

        Assert.True(result.Allowed);
    }

    [Fact]
    public void EmergencySaverMayRemoveOwnDomainGroup()
    {
        var result = AccessChangeGuard.Check(
            Saver(TestData.GroupSid, TestData.EmergencySid), Settings(TestData.GroupSid),
            EmergencySettings());

        Assert.True(result.Allowed);
    }

    [Fact]
    public void BootstrapSaverMaySetFirstGroup()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");

        var result = AccessChangeGuard.Check(
            Saver(TestData.LocalAdminsSid), current, Settings(TestData.OtherGroupSid));

        Assert.True(result.Allowed);
    }

    [Fact]
    public void BootstrapSaverClearingListIsAllowed()
    {
        var result = AccessChangeGuard.Check(
            Saver(TestData.LocalAdminsSid), new AccessSettings(Array.Empty<GroupEntry>(), ""),
            new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.True(result.Allowed);
    }

    [Fact]
    public void EmergencyGroupChangeKeepsSaverAllowed()
    {
        var current = Settings(TestData.GroupSid);
        var candidate = new AccessSettings(new[] { new GroupEntry(TestData.GroupName, TestData.GroupSid) },
            TestData.OtherGroupSid);

        var result = AccessChangeGuard.Check(Saver(TestData.GroupSid), current, candidate);

        Assert.True(result.Allowed);
    }

    [Fact]
    public void RefusalMessageNamesTheFix()
    {
        var result = AccessChangeGuard.Check(
            Saver(TestData.GroupSid), Settings(TestData.GroupSid),
            new AccessSettings(Array.Empty<GroupEntry>(), TestData.EmergencySid));

        Assert.False(result.Allowed);
        Assert.Contains("emergency administrator", result.Message);
    }

    [Fact]
    public void SaverWithNoAccessTodayIsNotABootstrapSaver()
    {
        var empty = new AccessSettings(Array.Empty<GroupEntry>(), "");

        var result = AccessChangeGuard.Check(Saver(), empty, empty);

        Assert.False(result.Allowed);
    }
}
