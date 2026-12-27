using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class EccProxyProblemPageTests
{
    private static void Configured(PortalSettings s, Uri eccBase)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
        s.EccBaseUrl = eccBase.ToString().TrimEnd('/');
    }

    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    private static async Task<TestHost> StartHostAsync(FakeEccServer ecc)
    {
        var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        return host;
    }

    // a. Content-Type on HTML problem pages.

    [Fact]
    public async Task HtmlContentType_NoKey()
    {
        await using var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        // no key set
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task HtmlContentType_ConnectionRefused()
    {
        var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/");
            Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
        }
    }

    [Fact]
    public async Task HtmlContentType_Rejected()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("login page");
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task HtmlContentType_BadLocation()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "http://evil.example/foo";
            return Task.CompletedTask;
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
    }

    // b. Body content checks.

    [Fact]
    public async Task ConnectionRefusedPageBody()
    {
        var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/");
            var body = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            Assert.Contains(EccProxy.DidNotAnswerMessage, body);
            Assert.Contains("<meta http-equiv=\"refresh\" content=\"10\">", body);
            Assert.Contains("Try again", body);
            Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("style=\"", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task RejectedPageBody()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("login page");
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains(EccProxy.RejectedKeyMessage, body);
        Assert.DoesNotContain("<meta http-equiv=\"refresh\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=\"", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoKeyPageBody()
    {
        await using var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        // no key
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal(EccProxy.ProblemPageHtml, body);
        Assert.DoesNotContain("<meta http-equiv=\"refresh\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=\"", body, StringComparison.OrdinalIgnoreCase);
    }

    // bad location page body uses DidNotAnswerMessage + refresh
    [Fact]
    public async Task BadLocationPageBody()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "http://evil.example/foo";
            return Task.CompletedTask;
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Contains(EccProxy.DidNotAnswerMessage, body);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"10\">", body);
        Assert.Contains("Try again", body);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style=\"", body, StringComparison.OrdinalIgnoreCase);
    }

    // c. API JSON responses.

    [Fact]
    public async Task ApiJson_NoKey()
    {
        await using var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains("ECC is not connected", body);
    }

    [Fact]
    public async Task ApiJson_ConnectionRefused()
    {
        var host = await TestHost.StartAsync(s =>
        {
            s.EmergencyGroupName = TestData.EmergencyGroupName;
            s.EmergencyGroupSid = TestData.EmergencySid;
            s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
            s.EccBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/ecc-ui/api/ping");
            var body = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
            Assert.Contains(EccProxy.DidNotAnswerMessage, body);
        }
    }

    [Fact]
    public async Task ApiJson_Rejected()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("login page");
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains(EccProxy.RejectedKeyMessage, body);
    }

    [Fact]
    public async Task ApiJson_BadLocation()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "http://evil.example/foo";
            return Task.CompletedTask;
        });
        await using var host = await StartHostAsync(ecc);
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        var body = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        Assert.Contains(EccProxy.DidNotAnswerMessage, body);
    }
}
