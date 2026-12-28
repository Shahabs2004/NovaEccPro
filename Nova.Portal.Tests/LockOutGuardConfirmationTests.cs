using System.Net;

namespace Nova.Portal.Tests;

public class LockOutGuardConfirmationTests
{
    private static AccessContext Saver(params string[] sids) =>
        new(true, TestData.UserName, sids, IPAddress.Loopback, IPAddress.Loopback);

    private static AccessSettings Settings(params string[] sids) => new(
        sids.Select(sid => new GroupEntry(TestData.GroupName, sid)).ToList(), TestData.EmergencySid);

    private static AccessSettings Empty() => new(Array.Empty<GroupEntry>(), "");

    [Fact]
    public void BootstrapSaverLockoutRequiresConfirmation()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");
        var candidate = Settings(TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid), current, candidate, confirmed: false);

        Assert.False(result.Allowed);
        Assert.Equal(AccessChangeGuard.LockOutMessage, result.Message);
    }

    [Fact]
    public void BootstrapSaverLockoutAllowedWhenConfirmed()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");
        var candidate = Settings(TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid), current, candidate, confirmed: true);

        Assert.True(result.Allowed);
    }

    [Fact]
    public void EmergencySaverLockoutRequiresConfirmation()
    {
        var current = Settings(TestData.GroupSid);
        var candidate = Empty();

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.GroupSid, TestData.EmergencySid), current, candidate, confirmed: false);

        // Emergency saver clearing the domain list loses domain access; confirm required.
        Assert.False(result.Allowed);
    }

    [Fact]
    public void DomainSaverRefusedEvenWithConfirmation()
    {
        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.GroupSid), Settings(TestData.GroupSid),
            Settings(TestData.OtherGroupSid), confirmed: true);

        Assert.False(result.Allowed);
        Assert.Equal(AccessChangeGuard.LockOutMessage, result.Message);
    }
}