using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

/// <summary>
/// The ECC proxy must forward upstream response headers (Content-Type, Cache-Control,
/// ETag, ...) to the portal client. The portal still owns Set-Cookie, Location and the
/// ECC-area security headers. The test upstream returns documentation values only.
/// </summary>
public class EccProxyHeaderTests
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

    // Sign in first, so the portal session cookie is set once and the checks below only see ECC headers.
    private static async Task<HttpClient> SignedInClientAsync(TestHost host)
    {
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var warm = await client.GetAsync("/api/portal/state");
        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);
        return client;
    }

    [Fact]
    public async Task HtmlResponseHeadersAreForwarded()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-cache";
            ctx.Response.Headers["ETag"] = "\"ecc-page-v1\"";
            await ctx.Response.WriteAsync("<!doctype html><html><body>ECC</body></html>");
        });
        await using var host = await StartHostAsync(ecc);

        var client = await SignedInClientAsync(host);
        var r = await client.GetAsync("/ecc-ui/");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-cache", r.Headers.GetValues("Cache-Control").Single());
        Assert.Equal("\"ecc-page-v1\"", r.Headers.GetValues("ETag").Single());
    }

    [Fact]
    public async Task StaticAssetContentTypesAreForwarded()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            switch (ctx.Request.Path.Value)
            {
                case "/app.css":
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/css; charset=utf-8";
                    await ctx.Response.WriteAsync("body{margin:0}");
                    break;
                case "/app.js":
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/javascript";
                    await ctx.Response.WriteAsync("window.ecc=1;");
                    break;
                case "/logo.png":
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "image/png";
                    await ctx.Response.Body.WriteAsync(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
                    break;
                default:
                    ctx.Response.StatusCode = 404;
                    break;
            }
        });
        await using var host = await StartHostAsync(ecc);

        var client = await SignedInClientAsync(host);

        var css = await client.GetAsync("/ecc-ui/app.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);

        var js = await client.GetAsync("/ecc-ui/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Equal("application/javascript", js.Content.Headers.ContentType?.MediaType);

        var png = await client.GetAsync("/ecc-ui/logo.png");
        Assert.Equal(HttpStatusCode.OK, png.StatusCode);
        Assert.Equal("image/png", png.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task CookiesRemovedAndSecurityHeadersReplaced()
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Set-Cookie"] = "ecc_session=ecc-cookie-value; Path=/; HttpOnly";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src *";
            ctx.Response.Headers["X-Frame-Options"] = "ALLOWALL";
            await ctx.Response.WriteAsync("ok");
        });
        await using var host = await StartHostAsync(ecc);

        var client = await SignedInClientAsync(host);
        var r = await client.GetAsync("/ecc-ui/");

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(r.Headers.Contains("Set-Cookie"));
        Assert.Equal(EccProxy.EccAreaCsp, r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("SAMEORIGIN", r.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("text/html; charset=utf-8", r.Content.Headers.ContentType?.ToString());
    }

    [Fact]
    public async Task RelativeRedirectIsRewrittenAndNotOverwritten()
    {
        await using var ecc = await FakeEccServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "/foo";
            return Task.CompletedTask;
        });
        await using var host = await StartHostAsync(ecc);

        using var handler = new HttpClientHandler { UseCookies = true, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { BaseAddress = host.Address };
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, TestData.UserName);
        client.DefaultRequestHeaders.Add(TestAuthHandler.SidsHeader, TestData.GroupSid);
        var warm = await client.GetAsync("/api/portal/state");
        Assert.Equal(HttpStatusCode.OK, warm.StatusCode);

        var r = await client.GetAsync("/ecc-ui/api/ping");

        Assert.Equal(HttpStatusCode.Found, r.StatusCode);
        Assert.Equal("/ecc-ui/foo", r.Headers.GetValues("Location").Single());
    }

    [Theory]
    [InlineData(401, null)]
    [InlineData(403, null)]
    [InlineData(302, "/login.html")]
    public async Task RejectedUpstreamHeadersDoNotLeak(int upstreamStatus, string? upstreamLocation)
    {
        await using var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = upstreamStatus;
            ctx.Response.ContentType = "text/x-ecc-login";
            ctx.Response.Headers["Set-Cookie"] = "ecc_session=ecc-cookie-value; Path=/; HttpOnly";
            ctx.Response.Headers["WWW-Authenticate"] = "Negotiate";
            if (upstreamLocation is not null) ctx.Response.Headers.Location = upstreamLocation;
            await ctx.Response.WriteAsync("UPSTREAM_LOGIN_MARKER");
        });
        await using var host = await StartHostAsync(ecc);
        var client = await SignedInClientAsync(host);

        var page = await client.GetAsync("/ecc-ui/");
        var pageBody = await page.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, page.StatusCode);
        Assert.Contains(EccProxy.RejectedKeyMessage, pageBody);
        Assert.DoesNotContain("UPSTREAM_LOGIN_MARKER", pageBody);
        Assert.DoesNotContain("x-ecc-login", page.Content.Headers.ContentType?.ToString() ?? "");
        Assert.False(page.Headers.Contains("Set-Cookie"));
        Assert.False(page.Headers.Contains("WWW-Authenticate"));
        Assert.Null(page.Headers.Location);

        var api = await client.GetAsync("/ecc-ui/api/ping");
        var apiBody = await api.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, api.StatusCode);
        Assert.Contains(EccProxy.RejectedKeyMessage, apiBody);
        Assert.DoesNotContain("UPSTREAM_LOGIN_MARKER", apiBody);
        Assert.Equal("application/json", api.Content.Headers.ContentType?.MediaType);
        Assert.False(api.Headers.Contains("Set-Cookie"));
        Assert.False(api.Headers.Contains("WWW-Authenticate"));
        Assert.Null(api.Headers.Location);
    }
}
