using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Nova.Portal.Tests;

public class CdrEndpointTests
{
    private static void Configured(PortalSettings s)
    {
        s.EmergencyGroupName = TestData.EmergencyGroupName;
        s.EmergencyGroupSid = TestData.EmergencySid;
        s.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
    }

    private static void KnownGroups(FakeGroupResolver r)
    {
        r.Map[TestData.GroupName] = TestData.GroupSid;
        r.Map[TestData.EmergencyGroupName] = TestData.EmergencySid;
    }

    private static Task<TestHost> HostAsync() => TestHost.StartAsync(Configured, KnownGroups);

    private static StringContent JsonBody(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string AuditText(TestHost host)
    {
        var file = host.Audit.FileFor(host.Clock.GetUtcNow());
        return File.Exists(file) ? File.ReadAllText(file) : "";
    }

    [Fact]
    public async Task KeyEndpointRequiresAccessGate()
    {
        await using var host = await HostAsync();
        var r = await host.Client().PostAsync("/api/portal/cdr/key", JsonBody(new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.False(host.CdrKeyStore.HasKey());
    }

    [Fact]
    public async Task KeyEndpointRequiresHeaderAndJson()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);

        var r1 = await client.PostAsync("/api/portal/cdr/key", JsonBody(new { }));
        Assert.Equal(HttpStatusCode.Forbidden, r1.StatusCode);

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/portal/cdr/key")
        {
            Content = new StringContent("{}", Encoding.UTF8, "text/plain")
        };
        request.Headers.Add(PortalApi.HeaderName, "1");
        var r2 = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, r2.StatusCode);
    }

    [Fact]
    public async Task KeyGenerateStoresOnlyTheCdrKey()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/portal/cdr/key")
        {
            Content = JsonBody(new { })
        };
        request.Headers.Add(PortalApi.HeaderName, "1");

        var r = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("no-store", r.Headers.CacheControl?.ToString());

        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("key").GetString()!;
        Assert.True(key.Length >= 32, "the generated key is too short for the CDR gate");
        Assert.Equal(key, host.CdrKeyStore.GetKey());
        Assert.True(File.Exists(Path.Combine(host.Folder, "cdr.key")));
        Assert.False(File.Exists(Path.Combine(host.Folder, "ecc.key")));
    }

    [Fact]
    public async Task KeyGenerateIsAuditedWithoutTheKey()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/portal/cdr/key")
        {
            Content = JsonBody(new { })
        };
        request.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(request);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("key").GetString()!;

        var audit = AuditText(host);
        Assert.Contains("\"cdr-key-generated\"", audit);
        Assert.DoesNotContain(key, audit);
    }

    [Fact]
    public async Task StatusIsNoKeyWithoutAKey()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/cdr/status");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("no-key", doc.RootElement.GetProperty("state").GetString());
    }

    [Theory]
    [InlineData(true, false, "not-set-up")]
    [InlineData(false, true, "connected")]
    [InlineData(false, false, "key-rejected")]
    public async Task StatusReadsStateWithTheKey(bool setupRequired, bool signedIn, string expected)
    {
        var cdr = await FakeCdrServer.StartAsync(async ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(new { setupRequired, signedIn }));
        });
        var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = cdr.Address.ToString().TrimEnd('/');
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var key = host.CdrKeyStore.GetKey()!;
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/api/portal/cdr/status");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            Assert.Equal(expected, doc.RootElement.GetProperty("state").GetString());
            var probe = Assert.Single(cdr.Requests);
            Assert.Equal("GET", probe.Method);
            Assert.Equal("/api/state", probe.Path);
            Assert.Equal(key, probe.PortalKey);
        }
    }

    [Fact]
    public async Task StatusIsUnreachableOnAServerError()
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 500;
            return Task.CompletedTask;
        });
        var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = cdr.Address.ToString().TrimEnd('/');
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/api/portal/cdr/status");
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            Assert.Equal("unreachable", doc.RootElement.GetProperty("state").GetString());
        }
    }

    [Fact]
    public async Task StatusIsUnreachableWhenNothingListens()
    {
        await using var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = "http://127.0.0.1:1";
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/cdr/status");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("unreachable", doc.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task SettingsDefaultIsTheCdrPort()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/cdr/settings");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("http://127.0.0.1:8090", doc.RootElement.GetProperty("cdrBaseUrl").GetString());
    }

    [Fact]
    public async Task SettingsPutSavesAndIsAudited()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/portal/cdr/settings")
        {
            Content = JsonBody(new { cdrBaseUrl = "http://localhost:9095" })
        };
        put.Headers.Add(PortalApi.HeaderName, "1");

        var r = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("http://localhost:9095", doc.RootElement.GetProperty("cdrBaseUrl").GetString());
        Assert.Equal("http://localhost:9095", host.Settings.Current.CdrBaseUrl);
        Assert.Equal("http://127.0.0.1:8080", host.Settings.Current.EccBaseUrl);

        var audit = AuditText(host);
        Assert.Contains("\"cdr-settings-changed\"", audit);
        Assert.Contains("http://localhost:9095", audit);
    }

    [Fact]
    public async Task SettingsPutRejectsANonLoopbackUrl()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/portal/cdr/settings")
        {
            Content = JsonBody(new { cdrBaseUrl = "http://cdr.example:8090" })
        };
        put.Headers.Add(PortalApi.HeaderName, "1");

        var r = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("loopback", await r.Content.ReadAsStringAsync());
        Assert.Equal("http://127.0.0.1:8090", host.Settings.Current.CdrBaseUrl);
    }

    [Fact]
    public async Task NonGetRequestsAreAuditedWithThePathOnly()
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("{\"ok\":true}");
        });
        var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = cdr.Address.ToString().TrimEnd('/');
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var request = new HttpRequestMessage(HttpMethod.Post, "/cdr-ui/api/axl/sync?secret=1")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            request.Headers.Add(PortalApi.HeaderName, "1");
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            var r = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            var audit = AuditText(host);
            Assert.Contains("\"cdr-request\"", audit);
            Assert.Contains("\"/api/axl/sync\"", audit);
            Assert.DoesNotContain("secret=1", audit);
            Assert.DoesNotContain(host.CdrKeyStore.GetKey()!, audit);
        }
    }

    [Theory]
    [InlineData("/cdr-ui/api/calls/export.xlsx?from=20260101", "/api/calls/export.xlsx")]
    [InlineData("/cdr-ui/api/extensions.csv?x=1", "/api/extensions.csv")]
    public async Task BothExportsAreAuditedWithThePathOnly(string url, string auditedPath)
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/csv";
            return ctx.Response.WriteAsync("a,b");
        });
        var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = cdr.Address.ToString().TrimEnd('/');
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            var audit = AuditText(host);
            Assert.Contains("\"cdr-request\"", audit);
            Assert.Contains("\"path\":\"" + auditedPath + "\"", audit);
            Assert.DoesNotContain("=", audit);
        }
    }

    [Fact]
    public async Task PlainReadsAreNotAudited()
    {
        var cdr = await FakeCdrServer.StartAsync(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return ctx.Response.WriteAsync("{\"ok\":true}");
        });
        var host = await TestHost.StartAsync(s =>
        {
            Configured(s);
            s.CdrBaseUrl = cdr.Address.ToString().TrimEnd('/');
        }, KnownGroups);
        host.CdrKeyStore.SetKey(EccKeyStore.GenerateKey());
        await using (cdr) await using (host)
        {
            var client = host.Client(TestData.UserName, TestData.GroupSid);
            var r = await client.GetAsync("/cdr-ui/api/calls?from=20260101");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.DoesNotContain("\"cdr-request\"", AuditText(host));
        }
    }
}
