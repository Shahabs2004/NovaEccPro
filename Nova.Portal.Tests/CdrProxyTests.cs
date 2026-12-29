using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class CdrProxyTests
{
    private static void Configured(PortalSettings s, Uri cdrBase)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
        s.CdrBaseUrl = cdrBase.ToString().TrimEnd('/');
    }

    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    private static async Task<(FakeCdrServer cdr, TestHost host)> StartAsync(Func<HttpContext, Task>? handler = null, bool withKey = true)
    {
        var cdr = await FakeCdrServer.StartAsync(handler);
        var host = await TestHost.StartAsync(s => Configured(s, cdr.Address), KnownGroups);
        if (withKey) host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        return (cdr, host);
    }

    [Fact]
    public async Task PrefixStrippedAndKeyAdded()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var key = host.CdrKeyStore.GetKey()!;
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/state?x=1");
            var body = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode == HttpStatusCode.OK, "STATUS=" + r.StatusCode + " BODY=" + body);
            var request = Assert.Single(cdr.Requests);
            Assert.Equal("/api/state", request.Path);
            Assert.Equal("?x=1", request.Query);
            Assert.Equal(key, request.PortalKey);
        }
    }

    [Fact]
    public async Task CookieAuthorizationAndForwardedHeadersAreNotForwarded()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            client.DefaultRequestHeaders.Add("Cookie", "nova.portal=secret");
            client.DefaultRequestHeaders.Add("Authorization", "Negotiate abc");
            client.DefaultRequestHeaders.Add("Forwarded", "for=1.2.3.4");
            client.DefaultRequestHeaders.Add("X-Forwarded-For", "1.2.3.4");
            client.DefaultRequestHeaders.Add("X-Forwarded-Host", "evil.example");

            var r = await client.GetAsync("/cdr-ui/api/state");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            var headers = cdr.Requests[0].HeaderNames;
            Assert.DoesNotContain("Cookie", headers, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Authorization", headers, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Forwarded", headers, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("X-Forwarded-For", headers, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("X-Forwarded-Host", headers, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task UpstreamSetCookieIsRemoved()
    {
        var (cdr, host) = await StartAsync(ctx =>
        {
            ctx.Response.Headers.Append("Set-Cookie", "cdr.session=abc; Path=/");
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("ok");
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/state");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var cookies = r.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToList() : new List<string>();
            Assert.DoesNotContain(cookies, c => c.Contains("cdr.session"));
        }
    }

    [Fact]
    public async Task NoKeyReturns503PageAndNoUpstreamCall()
    {
        var (cdr, host) = await StartAsync(withKey: false);
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains("CDR is not connected", body);
            Assert.Empty(cdr.Requests);
        }
    }

    [Fact]
    public async Task UnauthenticatedGetsChallengeAndNoUpstreamCall()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var r = await host.Client().GetAsync("/cdr-ui/");
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Contains("Negotiate", r.Headers.GetValues("WWW-Authenticate").Single());
            Assert.Empty(cdr.Requests);
        }
    }

    [Fact]
    public async Task BarePrefixReachesTheRootOfCdr()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("/cdr-ui/", r.RequestMessage?.RequestUri?.AbsolutePath);
            Assert.Equal("/", cdr.Requests[0].Path);
        }
    }

    [Fact]
    public async Task LocationRewritesIntoPrefix()
    {
        var (cdr, host) = await StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "/foo";
            return Task.CompletedTask;
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/state");
            Assert.Equal(HttpStatusCode.Found, r.StatusCode);
            Assert.Equal("/cdr-ui/foo", r.Headers.Location?.ToString());
        }
    }

    [Fact]
    public async Task LocationToOwnBaseRewritesAndForeignBaseGivesProblemPage()
    {
        var (cdr, host) = await StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = ctx.Request.Headers["X-Test-Location"].ToString();
            return Task.CompletedTask;
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);

            var own = new HttpRequestMessage(HttpMethod.Get, "/cdr-ui/api/state");
            own.Headers.Add("X-Test-Location", cdr.Address.ToString().TrimEnd('/') + "/bar?q=1");
            var r1 = await client.SendAsync(own);
            Assert.Equal("/cdr-ui/bar?q=1", r1.Headers.Location?.ToString());

            var foreign = new HttpRequestMessage(HttpMethod.Get, "/cdr-ui/api/state");
            foreign.Headers.Add("X-Test-Location", "http://evil.example/foo");
            var r2 = await client.SendAsync(foreign);
            Assert.Equal(HttpStatusCode.BadGateway, r2.StatusCode);
        }
    }

    [Fact]
    public async Task CspAndFrameOptionsAreReplaced()
    {
        var (cdr, host) = await StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.Headers["Content-Security-Policy"] = "default-src *; frame-ancestors 'none'";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            return ctx.Response.WriteAsync("<html><body>cdr</body></html>");
        });
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/");
            Assert.Equal(CdrProxy.CdrAreaCsp, r.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("SAMEORIGIN", r.Headers.GetValues("X-Frame-Options").Single());
            Assert.DoesNotContain("default-src *", r.Headers.GetValues("Content-Security-Policy").Single());
        }
    }

    [Theory]
    [InlineData("/cdr-ui/api/setup", "GET")]
    [InlineData("/cdr-ui/api/setup", "POST")]
    [InlineData("/cdr-ui/api/setup", "PUT")]
    [InlineData("/cdr-ui/api/setup", "DELETE")]
    [InlineData("/cdr-ui/api/setup", "PATCH")]
    [InlineData("/cdr-ui/api/portal/key", "GET")]
    [InlineData("/cdr-ui/api/portal/key", "POST")]
    [InlineData("/cdr-ui/api/portal/key", "DELETE")]
    [InlineData("/cdr-ui/api/connection", "POST")]
    [InlineData("/cdr-ui/api/connection", "PUT")]
    [InlineData("/cdr-ui/api/connection", "GET")]
    [InlineData("/cdr-ui/api/password", "GET")]
    [InlineData("/cdr-ui/api/password", "POST")]
    [InlineData("/cdr-ui/api/password", "PUT")]
    [InlineData("/cdr-ui/api/password", "DELETE")]
    [InlineData("/cdr-ui/api/password", "PATCH")]
    public async Task DeniedPathsNeverReachUpstream(string path, string method)
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method != "GET") request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            request.Headers.Add(PortalApi.HeaderName, "1");
            request.Headers.Add("Sec-Fetch-Site", "same-origin");

            var r = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(cdr.Requests);
        }
    }

    [Fact]
    public async Task DeniedPathIsBlockedEvenWithNoKey()
    {
        var (cdr, host) = await StartAsync(withKey: false);
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/setup");
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(cdr.Requests);
        }
    }

    [Theory]
    [InlineData("/cdr-ui/api/setup%2f")]
    [InlineData("/cdr-ui//api//setup")]
    [InlineData("/cdr-ui/api/setup%00")]
    [InlineData("/cdr-ui/api%2fsetup")]
    [InlineData("/cdr-ui/api/%73etup")]
    public async Task PathBypassFormsNeverReachUpstream(string path)
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            HttpResponseMessage r;
            try { r = await client.GetAsync(path); }
            catch (Exception) { return; }
            Assert.Empty(cdr.Requests);
        }
    }

    [Fact]
    public async Task CsrfMissingOriginReturns403()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var request = new HttpRequestMessage(HttpMethod.Post, "/cdr-ui/api/state")
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Add(PortalApi.HeaderName, "1");
            var r = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(cdr.Requests);
        }
    }

    [Fact]
    public async Task SameOriginPostIsForwarded()
    {
        var (cdr, host) = await StartAsync();
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var request = new HttpRequestMessage(HttpMethod.Post, "/cdr-ui/api/axl/sync")
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Add(PortalApi.HeaderName, "1");
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            var r = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var record = Assert.Single(cdr.Requests);
            Assert.Equal("POST", record.Method);
            Assert.Equal("/api/axl/sync", record.Path);
        }
    }
}
