using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class EccProxySmokeTests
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

    [Fact]
    public async Task PrefixStrippedAndKeyAdded()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentLength = 0;
            return Task.CompletedTask;
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        var key = host.KeyStore.GetKey()!;

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping?x=1");
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, "STATUS=" + r.StatusCode + " BODY=" + body);
        Assert.Single(ecc.Requests);
        Assert.Equal("/api/ping", ecc.Requests[0].Path);
        Assert.Equal("?x=1", ecc.Requests[0].Query);
        Assert.Equal(key, ecc.Requests[0].PortalKey);
    }

    [Fact]
    public async Task CookieAndAuthNotForwarded()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        client.DefaultRequestHeaders.Add("Cookie", "nova.portal=secret");
        client.DefaultRequestHeaders.Add("Authorization", "Negotiate abc");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "1.2.3.4");
        var r = await client.GetAsync("/ecc-ui/api/ping");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var h = ecc.Requests[0].HeaderNames;
        Assert.DoesNotContain("Cookie", h, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Authorization", h, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("X-Forwarded-For", h, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoKeyReturns503Page()
    {
        await using var ecc = await FakeEccServer.StartAsync();
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        // no key stored
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        var body = await r.Content.ReadAsStringAsync();
        Assert.Contains("ECC is not connected", body);
        Assert.Empty(ecc.Requests);
    }

    [Fact]
    public async Task UnauthenticatedGetsChallenge()
    {
        await using var ecc = await FakeEccServer.StartAsync();
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        var r = await host.Client().GetAsync("/ecc-ui/");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Contains("Negotiate", r.Headers.GetValues("WWW-Authenticate").Single());
        Assert.Empty(ecc.Requests);
    }

    [Fact]
    public async Task LocationRewriteAbsolutePath()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "/foo";
            return Task.CompletedTask;
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        // 302 with location rewritten
        Assert.Equal(HttpStatusCode.Found, r.StatusCode);
        Assert.Equal("/ecc-ui/foo", r.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Ecc401Becomes502Problem()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 401;
            return ctx.Response.WriteAsync("login page");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        var body = await r.Content.ReadAsStringAsync();
        Assert.Contains("ECC rejected the portal key", body);
    }

    [Fact]
    public async Task CspHeadersOnEccUi()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.Headers["Content-Security-Policy"] = "default-src *";
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/ecc-ui/api/ping");
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("unsafe-inline", csp);
        Assert.Equal("SAMEORIGIN", r.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task StrictHeadersElsewhere()
    {
        await using var host = await TestHost.StartAsync();
        var r = await host.Client().GetAsync("/api/portal/state");
        // unauth returns 401 but headers set by middleware
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Fact]
    public async Task DenyListPathNothingReachesEcc()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/ecc-ui/api/portal/key")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Empty(ecc.Requests);
    }

    [Fact]
    public async Task CsrfMissingOriginReturns403()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());

        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/ecc-ui/api/ping")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Empty(ecc.Requests);
    }
}