using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class CdrProblemPageTests
{
    private static void Configured(PortalSettings s, string cdrBase)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
        s.CdrBaseUrl = cdrBase;
    }

    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    private static Task<TestHost> ClosedPortHostAsync()
    {
        var host = TestHost.StartAsync(s => Configured(s, "http://127.0.0.1:1"), KnownGroups);
        return host;
    }

    [Fact]
    public async Task NoKeyPageHasHtmlContentType()
    {
        await using var host = await TestHost.StartAsync(s => Configured(s, "http://127.0.0.1:1"), KnownGroups);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/cdr-ui/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(CdrProxy.NotConnectedPageHtml, body);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DidNotAnswerPageHasContentTypeRetryAndNoScript()
    {
        await using var host = await ClosedPortHostAsync();
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/cdr-ui/");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
        Assert.Contains(CdrProxy.DidNotAnswerMessage, body);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"10\">", body);
        Assert.Contains("Try again", body);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RejectedKeyPage()
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("{\"error\":\"Sign in first.\"}");
        });
        var host = await TestHost.StartAsync(s => Configured(s, cdr.Address.ToString().TrimEnd('/')), KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/");
            var body = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
            Assert.Contains(CdrProxy.RejectedKeyMessage, body);
            Assert.DoesNotContain("<meta http-equiv=\"refresh\"", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ApiPathGetsJsonNotHtml()
    {
        await using var host = await ClosedPortHostAsync();
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/cdr-ui/api/calls");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains(CdrProxy.DidNotAnswerMessage, body);
    }

    [Fact]
    public async Task ApiPathGetsJsonWhenNoKey()
    {
        await using var host = await TestHost.StartAsync(s => Configured(s, "http://127.0.0.1:1"), KnownGroups);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/cdr-ui/api/calls");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains("CDR is not connected", body);
    }
}
