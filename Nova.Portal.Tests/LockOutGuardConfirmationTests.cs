using System.Net;

namespace Nova.Portal.Tests;

public class LockOutGuardConfirmationTests
{
    private static AccessContext Saver(params string[] sids) =>
        new(true, TestData.UserName, sids, IPAddress.Loopback, IPAddress.Loopback);

    private static AccessSettings Settings(params string[] sids) => new(
        sids.Select(sid => new GroupEntry(TestData.GroupName, sid)).ToList(), TestData.EmergencySid);

    [Fact]
    public void BootstrapSaverRealLockoutIsConfirmable()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");
        var candidate = Settings(TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid), current, candidate, confirmed: false);

        Assert.False(result.Allowed);
        Assert.True(result.Confirmable);
        Assert.Equal(AccessChangeGuard.ConfirmLockoutMessage, result.Message);
        Assert.NotEqual(AccessChangeGuard.LockOutMessage, result.Message);
    }

    [Fact]
    public void BootstrapSaverRealLockoutAllowedWhenConfirmed()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");
        var candidate = Settings(TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid), current, candidate, confirmed: true);

        Assert.True(result.Allowed);
        Assert.False(result.Confirmable);
    }

    [Fact]
    public void EmergencySaverRealLockoutIsConfirmable()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), TestData.EmergencySid);
        var candidate = new AccessSettings(Array.Empty<GroupEntry>(), TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.EmergencySid), current, candidate, confirmed: false);

        Assert.False(result.Allowed);
        Assert.True(result.Confirmable);
        Assert.Equal(AccessChangeGuard.ConfirmLockoutMessage, result.Message);
    }

    [Fact]
    public void EmergencySaverAllowedAfterSaveNeedsNoConfirmation()
    {
        var current = Settings(TestData.GroupSid);
        var candidate = new AccessSettings(Array.Empty<GroupEntry>(), TestData.EmergencySid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.GroupSid, TestData.EmergencySid), current, candidate, confirmed: false);

        Assert.True(result.Allowed);
        Assert.False(result.Confirmable);
    }

    [Fact]
    public void BootstrapSaverStillAllowedAfterClearingListNeedsNoConfirmation()
    {
        var empty = new AccessSettings(Array.Empty<GroupEntry>(), "");

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid), empty, empty, confirmed: false);

        Assert.True(result.Allowed);
        Assert.False(result.Confirmable);
    }

    [Fact]
    public void BootstrapSaverStillAllowedThroughEmergencyGroupNeedsNoConfirmation()
    {
        var current = new AccessSettings(Array.Empty<GroupEntry>(), "");
        var candidate = Settings(TestData.OtherGroupSid);

        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.LocalAdminsSid, TestData.EmergencySid), current, candidate, confirmed: false);

        Assert.True(result.Allowed);
        Assert.False(result.Confirmable);
    }

    [Fact]
    public void DomainSaverRefusedEvenWithConfirmationAndNotConfirmable()
    {
        var result = AccessChangeGuard.CheckWithConfirmation(
            Saver(TestData.GroupSid), Settings(TestData.GroupSid),
            Settings(TestData.OtherGroupSid), confirmed: true);

        Assert.False(result.Allowed);
        Assert.False(result.Confirmable);
        Assert.Equal(AccessChangeGuard.LockOutMessage, result.Message);
    }
}
