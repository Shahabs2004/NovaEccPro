using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

/// <summary>
/// Guards the ECC deny list for credential and access routes. A portal user must never reach
/// these ECC routes through /ecc-ui/, on any HTTP method, and ECC must never be called for them.
/// </summary>
public class EccDenyCredentialTests
{
    private const string UpstreamMarker = "UPSTREAM-CONTENT-MARKER";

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

    private static async Task<(FakeEccServer Ecc, TestHost Host)> StartAsync()
    {
        var ecc = await FakeEccServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            await ctx.Response.WriteAsync(UpstreamMarker);
        });
        var host = await TestHost.StartAsync(s => Configured(s, ecc.Address), KnownGroups);
        host.KeyStore.SetKey(EccKeyStore.GenerateKey());
        return (ecc, host);
    }

    private static async Task<string> WaitForDeniedAuditAsync(TestHost host)
    {
        var file = host.Audit.FileFor(host.Clock.GetUtcNow());
        var text = "";
        for (var i = 0; i < 100; i++)
        {
            try
            {
                if (File.Exists(file))
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    text = reader.ReadToEnd();
                }
            }
            catch (IOException) { }
            if (text.Contains("\"ecc-request\"") && text.Contains("\"upstreamStatus\":403")) return text;
            await Task.Delay(10);
        }
        return text;
    }

    private static HttpRequestMessage Request(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method != "GET" && method != "HEAD" && method != "OPTIONS")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        request.Headers.Add(PortalApi.HeaderName, "1");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return request;
    }

    public static IEnumerable<object[]> AllMethodDeniedRoutes()
    {
        var routes = new[]
        {
            "/ecc-ui/api/settings",
            "/ecc-ui/api/settings/test",
            "/ecc-ui/api/cucm/axl/test",
            "/ecc-ui/api/cucm/uds/test",
            "/ecc-ui/api/portal/key",
        };
        var methods = new[] { "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD", "OPTIONS" };
        foreach (var route in routes)
            foreach (var method in methods)
                yield return new object[] { route, method };
    }

    [Theory]
    [MemberData(nameof(AllMethodDeniedRoutes))]
    public async Task DeniedRoute_AllMethods_Refused_UpstreamNeverCalled(string path, string method)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.SendAsync(Request(method, path));

            Assert.True(r.StatusCode == HttpStatusCode.Forbidden,
                "Expected 403 for " + method + " " + path + ", got " + (int)r.StatusCode + ".");
            Assert.Empty(ecc.Requests);

            if (method != "HEAD")
            {
                var body = await r.Content.ReadAsStringAsync();
                Assert.Contains(EccProxy.DeniedApiMessage, body);
                Assert.DoesNotContain(UpstreamMarker, body);
            }

            var audit = await WaitForDeniedAuditAsync(host);
            Assert.True(audit.Contains("\"ecc-request\""), "Missing ecc-request audit line: " + audit);
            Assert.True(audit.Contains("\"upstreamStatus\":403"), "Missing 403 audit status: " + audit);
        }
    }

    [Theory]
    [InlineData("/ecc-ui/api/service/install", "POST")]
    [InlineData("/ecc-ui/api/service/install", "DELETE")]
    [InlineData("/ecc-ui/api/service/uninstall", "POST")]
    [InlineData("/ecc-ui/api/service/uninstall", "DELETE")]
    public async Task DeniedServiceRoute_Refused_UpstreamNeverCalled(string path, string method)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.SendAsync(Request(method, path));

            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(ecc.Requests);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains(EccProxy.DeniedApiMessage, body);
            Assert.DoesNotContain(UpstreamMarker, body);
        }
    }

    public static IEnumerable<object[]> DeniedRoutesAndSimpleVariants()
    {
        var routes = new[]
        {
            "/ecc-ui/api/settings",
            "/ecc-ui/api/settings/test",
            "/ecc-ui/api/cucm/axl/test",
            "/ecc-ui/api/cucm/uds/test",
            "/ecc-ui/api/portal/key",
        };
        foreach (var route in routes)
        {
            yield return new object[] { route + "/" };
            yield return new object[] { route.ToUpperInvariant() };
            yield return new object[] { "/ecc-ui/" + route["/ecc-ui/".Length..].Replace("/", "//") };
            yield return new object[] { route + "?x=1" };
        }
    }

    [Theory]
    [MemberData(nameof(DeniedRoutesAndSimpleVariants))]
    public async Task DeniedRoute_PathVariants_Refused_UpstreamNeverCalled(string path)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync(path);

            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Empty(ecc.Requests);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains(EccProxy.DeniedApiMessage, body);
            Assert.DoesNotContain(UpstreamMarker, body);
        }
    }

    public static IEnumerable<object[]> DeniedRoutesAndUnsafeVariants()
    {
        var routes = new[]
        {
            "/ecc-ui/api/settings",
            "/ecc-ui/api/settings/test",
            "/ecc-ui/api/cucm/axl/test",
            "/ecc-ui/api/cucm/uds/test",
            "/ecc-ui/api/portal/key",
        };
        foreach (var route in routes)
        {
            var stripped = route["/ecc-ui".Length..];
            yield return new object[] { route + "%2f" };
            yield return new object[] { route + "%00" };
            yield return new object[] { route + "%252f" };
            yield return new object[] { "/ecc-ui/%2e%2e" + stripped };
            yield return new object[] { "/ecc-ui/.." + stripped };
            yield return new object[] { "/ecc-ui/api%2f" + stripped.TrimStart('/') };
        }
    }

    [Theory]
    [MemberData(nameof(DeniedRoutesAndUnsafeVariants))]
    public async Task DeniedRoute_EncodedOrDotSegmentForms_Refused_UpstreamNeverCalled(string path)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            HttpResponseMessage r;
            try { r = await client.GetAsync(path); }
            catch (Exception) { Assert.Empty(ecc.Requests); return; }

            Assert.True((int)r.StatusCode >= 400,
                "Encoded or dot-segment form must be refused: " + path + " got " + (int)r.StatusCode);
            Assert.Empty(ecc.Requests);
        }
    }

    [Theory]
    [InlineData("/ecc-ui/api/settings-x")]
    [InlineData("/ecc-ui/api/settings-x/test")]
    [InlineData("/ecc-ui/api/settings/extra")]
    public async Task PathThatOnlyStartsWithDeniedRoute_IsNotDenied(string path)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync(path);

            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains(UpstreamMarker, body);
            var forwarded = Assert.Single(ecc.Requests);
            Assert.Equal(path["/ecc-ui".Length..], forwarded.Path);
        }
    }

    [Theory]
    [InlineData("GET", "/ecc-ui/api/ping")]
    [InlineData("GET", "/ecc-ui/api/status")]
    [InlineData("GET", "/ecc-ui/api/contacts")]
    [InlineData("GET", "/ecc-ui/api/rules")]
    [InlineData("POST", "/ecc-ui/api/cucm/axl/refresh")]
    public async Task AllowedEccRoute_StillPassesThrough(string method, string path)
    {
        var (ecc, host) = await StartAsync();
        await using (ecc) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.SendAsync(Request(method, path));

            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var body = await r.Content.ReadAsStringAsync();
            Assert.Contains(UpstreamMarker, body);
            var forwarded = Assert.Single(ecc.Requests);
            Assert.Equal(method, forwarded.Method);
            Assert.Equal(path["/ecc-ui".Length..], forwarded.Path);
        }
    }
}
