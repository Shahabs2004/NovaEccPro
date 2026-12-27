using System.Net;
using System.Text;
using System.Text.Json;

namespace Nova.Portal.Tests;

public class EccEndpointTests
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

    [Fact]
    public async Task KeyEndpointRequiresAccessGate()
    {
        await using var host = await HostAsync();
        var r = await host.Client().PostAsync("/api/portal/ecc/key", JsonBody(new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task KeyEndpointRequiresHeaderAndJson()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        // no header
        var r1 = await client.PostAsync("/api/portal/ecc/key", JsonBody(new { }));
        Assert.Equal(HttpStatusCode.Forbidden, r1.StatusCode);
        // wrong content type
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/portal/ecc/key")
        {
            Content = new StringContent("{}", Encoding.UTF8, "text/plain")
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r2 = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, r2.StatusCode);
    }

    [Fact]
    public async Task KeyGenerateReturnsKeyOnceWithNoStore()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/portal/ecc/key")
        {
            Content = JsonBody(new { })
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("no-store", r.Headers.CacheControl?.ToString());
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("key").GetString();
        Assert.False(string.IsNullOrWhiteSpace(key));
        // GET on same path does not return a key
        var g = await client.GetAsync("/api/portal/ecc/key");
        Assert.NotEqual(HttpStatusCode.OK, g.StatusCode); // no such GET endpoint -> 404/405
    }

    [Fact]
    public async Task KeyAbsentFromAudit()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/portal/ecc/key")
        {
            Content = JsonBody(new { })
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(req);
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("key").GetString()!;
        // audit file must not contain the key
        var path = host.Audit.FileFor(host.Clock.GetUtcNow());
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            Assert.DoesNotContain(key, text);
        }
    }

    [Fact]
    public async Task StatusNoKey()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/ecc/status");
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("no-key", doc.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task SettingsGetAndPut()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var r = await client.GetAsync("/api/portal/ecc/settings");
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.Equal("http://127.0.0.1:8080", doc.RootElement.GetProperty("eccBaseUrl").GetString());

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/portal/ecc/settings")
        {
            Content = JsonBody(new { eccBaseUrl = "http://localhost:9090" })
        };
        put.Headers.Add(PortalApi.HeaderName, "1");
        var r2 = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
    }

    [Fact]
    public async Task SettingsPutInvalidReturns400()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/portal/ecc/settings")
        {
            Content = JsonBody(new { eccBaseUrl = "https://example.com" })
        };
        put.Headers.Add(PortalApi.HeaderName, "1");
        var r = await client.SendAsync(put);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task SecondGenerateReplacesKey()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        async Task<string> GenAsync()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/portal/ecc/key")
            {
                Content = JsonBody(new { })
            };
            req.Headers.Add(PortalApi.HeaderName, "1");
            var r = await client.SendAsync(req);
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("key").GetString()!;
        }
        var k1 = await GenAsync();
        var k2 = await GenAsync();
        Assert.NotEqual(k1, k2);
        Assert.Equal(k2, host.KeyStore.GetKey());
    }

    [Fact]
    public async Task GenerateDoesNotChangeSettings()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);
        var before = host.Settings.Current.EccBaseUrl;
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/portal/ecc/key")
        {
            Content = JsonBody(new { })
        };
        req.Headers.Add(PortalApi.HeaderName, "1");
        await client.SendAsync(req);
        Assert.Equal(before, host.Settings.Current.EccBaseUrl);
    }

    [Fact]
    public async Task BadFileDisablesEccNoAccessFallback()
    {
        // write a settings.json with bad EccBaseUrl but otherwise valid
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{\"EccBaseUrl\":\"ftp://evil.com\"}");
        var store = new PortalSettingsStore(folder);
        Assert.NotNull(store.EccProblem);
        Assert.Null(store.Problem); // no access fallback
    }
}