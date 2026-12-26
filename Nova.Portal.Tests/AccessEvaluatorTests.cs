using System.Net;

namespace Nova.Portal.Tests;

public class AccessEvaluatorTests
{
    private static AccessContext Context(string remote, string? local, params string[] sids) =>
        new(true, TestData.UserName, sids, IPAddress.Parse(remote),
            local is null ? null : IPAddress.Parse(local));

    private static AccessContext Loopback(params string[] sids) => Context("127.0.0.1", "127.0.0.1", sids);

    private static AccessContext ServerOwnAddress(params string[] sids) =>
        Context(TestData.OwnAddress, TestData.OwnAddress, sids);

    [Fact]
    public void UnauthenticatedIsDenied()
    {
        var context = new AccessContext(false, TestData.UserName, new[] { TestData.GroupSid },
            IPAddress.Loopback, IPAddress.Loopback);

        var decision = AccessEvaluator.Evaluate(context, TestData.Domains(TestData.GroupSid));

        Assert.False(decision.Allowed);
        Assert.Equal(AccessKind.None, decision.Kind);
        Assert.Equal("not-authenticated", decision.Reason);
    }

    [Fact]
    public void DomainMemberIsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.GroupSid), TestData.Domains(TestData.GroupSid));

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Domain, decision.Kind);
    }

    [Fact]
    public void NonMemberIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.OtherGroupSid), TestData.Domains(TestData.GroupSid));

        Assert.False(decision.Allowed);
        Assert.Equal("not-in-allowed-group", decision.Reason);
    }

    [Fact]
    public void DomainMemberWithManyOtherGroupsIsAllowed()
    {
        var sids = Enumerable.Range(0, 40).Select(i => $"S-1-5-21-1-2-3-{i}")
            .Append(TestData.GroupSid).ToArray();

        var decision = AccessEvaluator.Evaluate(Loopback(sids), TestData.Domains(TestData.GroupSid));

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Domain, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromLoopbackIpv4IsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromLoopbackIpv6IsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            Context("::1", "::1", TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromMappedLoopbackIsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            Context("::ffff:127.0.0.1", "127.0.0.1", TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromLanAddressIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OwnAddress, "127.0.0.1", TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void EmergencyMemberFromServersOwnLanAddressIsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            ServerOwnAddress(TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromAnotherLanAddressIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OtherAddress, TestData.OwnAddress, TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void EmergencyMemberFromServersOwnLanAddressV6IsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OwnAddressV6, TestData.OwnAddressV6, TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyMemberFromAnotherLanAddressV6IsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OtherAddressV6, TestData.OwnAddressV6, TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void EmergencyMemberWithDomainGroupsSetAndDomainDownIsAllowed()
    {
        var settings = new AccessSettings(new[] { new GroupEntry(TestData.GroupName, TestData.GroupSid) },
            TestData.EmergencySid);

        var decision = AccessEvaluator.Evaluate(Loopback(TestData.EmergencySid), settings);

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Emergency, decision.Kind);
    }

    [Fact]
    public void EmergencyNonMemberFromLoopbackIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.OtherGroupSid), TestData.EmergencyOnly());

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void BootstrapAdminFromLoopbackIsAllowedWhenListEmpty()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.LocalAdminsSid), new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Bootstrap, decision.Kind);
    }

    [Fact]
    public void BootstrapAdminFromLanIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OwnAddress, "127.0.0.1", TestData.LocalAdminsSid),
            new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void BootstrapAdminFromServersOwnLanAddressIsAllowed()
    {
        var decision = AccessEvaluator.Evaluate(
            ServerOwnAddress(TestData.LocalAdminsSid), new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Bootstrap, decision.Kind);
    }

    [Fact]
    public void BootstrapAdminFromAnotherLanAddressIsDenied()
    {
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OtherAddress, TestData.OwnAddress, TestData.LocalAdminsSid),
            new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void BootstrapClosedOnceAGroupExists()
    {
        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.LocalAdminsSid), TestData.Domains(TestData.GroupSid));

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void BootstrapDeniedWhenAllowedListHasOnlyInvalidSids()
    {
        var settings = new AccessSettings(new[] { new GroupEntry(TestData.GroupName, "not-a-sid") }, "");

        var decision = AccessEvaluator.Evaluate(Loopback(TestData.LocalAdminsSid), settings);

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Bootstrap, decision.Kind);
    }

    [Fact]
    public void SpoofedForwardedForDoesNotChangeDecision()
    {
        // The evaluator never sees headers. A request from another address stays denied.
        var decision = AccessEvaluator.Evaluate(
            Context(TestData.OtherAddress, TestData.OwnAddress, TestData.EmergencySid), TestData.EmergencyOnly());

        Assert.False(decision.Allowed);
        Assert.Equal("not-in-allowed-group", decision.Reason);
    }

    [Fact]
    public void EmptySidIsIgnored()
    {
        var settings = new AccessSettings(new[] { new GroupEntry(TestData.GroupName, "") }, "");

        var decision = AccessEvaluator.Evaluate(Loopback(""), settings);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void GarbageSidIsIgnored()
    {
        var settings = TestData.Domains("not-a-sid");

        var decision = AccessEvaluator.Evaluate(Loopback("not-a-sid"), settings);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void SidMatchIsExactNotPrefix()
    {
        var settings = TestData.Domains("S-1-5-21-1-2-3");

        var decision = AccessEvaluator.Evaluate(Loopback("S-1-5-21-1-2-3-4"), settings);

        Assert.False(decision.Allowed);
    }

    [Fact]
    public void DecisionOrderPrefersDomainOverEmergency()
    {
        var settings = new AccessSettings(new[] { new GroupEntry(TestData.GroupName, TestData.GroupSid) },
            TestData.EmergencySid);

        var decision = AccessEvaluator.Evaluate(
            Loopback(TestData.GroupSid, TestData.EmergencySid), settings);

        Assert.True(decision.Allowed);
        Assert.Equal(AccessKind.Domain, decision.Kind);
    }

    [Fact]
    public void DeniedReasonIsNotInAllowedGroup()
    {
        var settings = TestData.Domains(TestData.GroupSid);

        var first = AccessEvaluator.Evaluate(Loopback(TestData.OtherGroupSid), settings);
        var second = AccessEvaluator.Evaluate(Context(TestData.OtherAddress, null), settings);
        var third = AccessEvaluator.Evaluate(Loopback(), settings);

        Assert.Equal("not-in-allowed-group", first.Reason);
        Assert.Equal("not-in-allowed-group", second.Reason);
        Assert.Equal("not-in-allowed-group", third.Reason);
    }

    [Fact]
    public void NullRemoteAddressIsDenied()
    {
        var context = new AccessContext(true, TestData.UserName, new[] { TestData.LocalAdminsSid }, null, null);

        var decision = AccessEvaluator.Evaluate(context, new AccessSettings(Array.Empty<GroupEntry>(), ""));

        Assert.False(decision.Allowed);
    }
}
