using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

/// <summary>
/// The portal session cookie must survive the ECC proxy. ECC's own cookies
/// are still stripped, but the portal's own Set-Cookie (added at sign-in) is not.
/// </summary>
public class EccProxySessionCookieTests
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

    private static HttpClient CookielessClient(TestHost host)
    {
        var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false };
        var client = new HttpClient(handler) { BaseAddress = host.Address };
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, TestData.UserName);
        client.DefaultRequestHeaders.Add(TestAuthHandler.SidsHeader, TestData.GroupSid);
        return client;
    }

    private static string? PortalCookieValue(IEnumerable<string> setCookies)
    {
        foreach (var sc in setCookies)
        {
            var first = sc.Split(';', 2)[0].Trim();
            var eq = first.IndexOf('=');
            if (eq > 0 && first.Substring(0, eq) == PortalSessions.CookieName)
                return first.Substring(eq + 1);
        }
        return null;
    }

    private static int CountSignins(TestHost host)
    {
        if (!Directory.Exists(host.Audit.Folder)) return 0;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(host.Audit.Folder, "audit-*.log"))
            foreach (var line in File.ReadAllLines(f))
                if (line.Contains("\"signin\"", StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    [Fact]
    public async Task FirstEccRequestReturnsPortalCookie()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync("<!doctype html><html><body>ECC</body></html>");
        });
        await using var host = await StartHostAsync(ecc);

        using var client = CookielessClient(host);
        var r = await client.GetAsync("/ecc-ui/");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(r.Headers.Contains("Set-Cookie"), "expected Set-Cookie header");
        var values = r.Headers.GetValues("Set-Cookie").ToList();
        Assert.NotNull(PortalCookieValue(values));

        // second request reusing the cookie must not create another session/signin
        var cookieValue = PortalCookieValue(values)!;
        var before = CountSignins(host);
        var req = new HttpRequestMessage(HttpMethod.Get, "/ecc-ui/");
        req.Headers.Add("Cookie", PortalSessions.CookieName + "=" + cookieValue);
        var r2 = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.False(r2.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, CountSignins(host));
    }

    [Fact]
    public async Task EccCookieStrippedPortalCookieKept()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Set-Cookie"] = "ecc_session=ecc-cookie-value; Path=/; HttpOnly";
            await ctx.Response.WriteAsync("ok");
        });
        await using var host = await StartHostAsync(ecc);

        using var client = CookielessClient(host);
        var r = await client.GetAsync("/ecc-ui/");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True(r.Headers.Contains("Set-Cookie"));
        var values = r.Headers.GetValues("Set-Cookie").ToList();
        Assert.NotNull(PortalCookieValue(values));
        Assert.DoesNotContain(values, v => v.Contains("ecc_session", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RejectedUpstreamKeepsPortalCookieStripsEcc()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 401;
            ctx.Response.ContentType = "text/x-ecc-login";
            ctx.Response.Headers["Set-Cookie"] = "ecc_session=ecc-cookie-value; Path=/; HttpOnly";
            await ctx.Response.WriteAsync("UPSTREAM_LOGIN_MARKER");
        });
        await using var host = await StartHostAsync(ecc);

        using var client = CookielessClient(host);
        var r = await client.GetAsync("/ecc-ui/");

        Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
        Assert.True(r.Headers.Contains("Set-Cookie"));
        var values = r.Headers.GetValues("Set-Cookie").ToList();
        Assert.NotNull(PortalCookieValue(values));
        Assert.DoesNotContain(values, v => v.Contains("ecc_session", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpstreamFailureKeepsPortalCookie()
    {
        // Point at a port with no listener so the proxy fails to reach ECC.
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
            using var client = CookielessClient(host);
            var r = await client.GetAsync("/ecc-ui/");

            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            Assert.True(r.Headers.Contains("Set-Cookie"));
            var values = r.Headers.GetValues("Set-Cookie").ToList();
            Assert.NotNull(PortalCookieValue(values));
            Assert.DoesNotContain(values, v => v.Contains("ecc_session", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ExistingCookieGetsNoSetCookie()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync("ok");
        });
        await using var host = await StartHostAsync(ecc);

        // warm up: sign in once via /api/portal/state using a cookie-aware client
        var warmClient = host.Client(TestData.UserName, TestData.GroupSid);
        var warm = await warmClient.GetAsync("/api/portal/state");
        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        // reuse the same cookie-aware client for the ECC request
        var r = await warmClient.GetAsync("/ecc-ui/");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(r.Headers.Contains("Set-Cookie"));
    }
}
