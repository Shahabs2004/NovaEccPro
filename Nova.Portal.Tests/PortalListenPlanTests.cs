using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Nova.Portal.Tests;

public class PortalListenPlanTests
{
    [Fact]
    public void NoCertificateEmptyAddressUsesLoopbackHttp()
    {
        var plan = PortalListenPlan.Plan("", 8443, "");

        Assert.Null(plan.Error);
        Assert.Equal("http://127.0.0.1:8443", plan.Url);
        Assert.Equal("127.0.0.1", plan.BindAddress);
        Assert.False(plan.UseHttps);
    }

    [Fact]
    public void NoCertificateLoopbackAddressUsesLoopbackHttp()
    {
        var plan = PortalListenPlan.Plan("127.0.0.1", 8443, "");

        Assert.Null(plan.Error);
        Assert.Equal("http://127.0.0.1:8443", plan.Url);
        Assert.False(plan.UseHttps);
    }

    [Fact]
    public void NoCertificateNonLoopbackRefusesToStart()
    {
        var any = PortalListenPlan.Plan("0.0.0.0", 8443, "");
        var specific = PortalListenPlan.Plan("192.0.2.10", 8443, "");

        Assert.NotNull(any.Error);
        Assert.NotNull(specific.Error);
        Assert.Contains("certificate", specific.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CertificateWithEmptyAddressUsesHttpsAllInterfaces()
    {
        var plan = PortalListenPlan.Plan("", 8443, "ABC123", _ => true);

        Assert.Null(plan.Error);
        Assert.Equal("https://*:8443", plan.Url);
        Assert.Equal("", plan.BindAddress);
        Assert.True(plan.UseHttps);
    }

    [Fact]
    public void CertificateWithAddressUsesHttpsOnThatAddress()
    {
        var plan = PortalListenPlan.Plan("portal.example.test", 8443, "ABC123", _ => true);

        Assert.Null(plan.Error);
        Assert.Equal("https://portal.example.test:8443", plan.Url);
        Assert.True(plan.UseHttps);
    }

    [Fact]
    public void CertificateWithIpAddressBindsThatAddress()
    {
        var plan = PortalListenPlan.Plan("192.0.2.10", 8443, "ABC123", _ => true);

        Assert.Null(plan.Error);
        Assert.Equal("192.0.2.10", plan.BindAddress);
    }

    [Fact]
    public void MissingCertificateRefusesToStart()
    {
        var plan = PortalListenPlan.Plan("", 8443, "ABC123", _ => false);

        Assert.NotNull(plan.Error);
        Assert.False(plan.CanStart);
    }

    [Fact]
    public void PlanAlwaysUsesHttp1()
    {
        var plan = PortalListenPlan.Plan("", 8443, "");

        Assert.Equal(HttpProtocols.Http1, plan.Protocols);
    }

    [Fact]
    public void InvalidPortIsRefused()
    {
        Assert.NotNull(PortalListenPlan.Plan("", 0, "").Error);
        Assert.NotNull(PortalListenPlan.Plan("", 70000, "").Error);
    }
}
