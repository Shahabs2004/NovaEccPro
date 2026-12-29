using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NovaCdr;

namespace NovaCdr.WebTests;

public class PortalKeyEndpointTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";
    private const string WrongKey = "wrong-key-value-1234567890";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static HttpClient WithKey(HttpClient client, string key)
    {
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, key);
        return client;
    }

    [Fact]
    public async Task GetPortalKey_WithoutSession_Returns403()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var response = await host.NewClient().GetAsync("/api/portal/key");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PortalKeyEndpoints_WithoutSessionOrKey_Return403()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/portal/key")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("/api/portal/key", new { key = FakeKey })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/portal/key")).StatusCode);
        Assert.Equal("", host.Settings.Current.Security.PortalKeyHash);
    }

    [Fact]
    public async Task GetPortalKey_WithSession_ReturnsSetFalse()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/portal/key");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((await Json(response)).GetProperty("set").GetBoolean());
    }

    [Fact]
    public async Task PostPortalKey_ShortKey_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/portal/key", new { key = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await Json(response)).GetProperty("error").GetString()));
        Assert.Equal("", host.Settings.Current.Security.PortalKeyHash);
    }

    [Fact]
    public async Task PostPortalKey_TooLongKey_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/portal/key", new { key = new string('a', 201) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("", host.Settings.Current.Security.PortalKeyHash);
    }

    [Fact]
    public async Task PostPortalKey_KeyWithWhitespace_Returns400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        const string withSpace = "this-is-a-fake-test-key-with space-1234";

        var response = await client.PostAsJsonAsync("/api/portal/key", new { key = withSpace });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("", host.Settings.Current.Security.PortalKeyHash);
    }

    [Fact]
    public async Task PostPortalKey_ValidKey_StoresOnlyTheHash()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/portal/key", new { key = FakeKey });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await Json(response)).GetProperty("ok").GetBoolean());
        Assert.Equal(PortalKeyGate.HashKey(FakeKey), host.Settings.Current.Security.PortalKeyHash);
        Assert.NotEqual(FakeKey, host.Settings.Current.Security.PortalKeyHash);
        Assert.DoesNotContain(FakeKey, await File.ReadAllTextAsync(Path.Combine(host.Folder, "settings.json")));
    }

    [Fact]
    public async Task GetPortalKey_AfterSet_ReturnsSetTrue()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await client.PostAsJsonAsync("/api/portal/key", new { key = FakeKey });

        var response = await client.GetAsync("/api/portal/key");

        Assert.True((await Json(response)).GetProperty("set").GetBoolean());
    }

    [Fact]
    public async Task DeletePortalKey_ClearsHashAndLogsFixedText()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await client.PostAsJsonAsync("/api/portal/key", new { key = FakeKey });

        var response = await client.DeleteAsync("/api/portal/key");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await Json(response)).GetProperty("ok").GetBoolean());
        Assert.Equal("", host.Settings.Current.Security.PortalKeyHash);
        Assert.False((await Json(await client.GetAsync("/api/portal/key"))).GetProperty("set").GetBoolean());
        Assert.Contains("Portal key set", host.Logs);
        Assert.Contains("Portal key cleared", host.Logs);
        foreach (var line in host.Logs)
        {
            Assert.DoesNotContain(FakeKey, line);
            Assert.DoesNotContain(PortalKeyGate.HashKey(FakeKey), line);
        }
    }

    [Fact]
    public async Task PostPortalKey_WithoutJson_Returns415()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsync("/api/portal/key",
            new StringContent("{\"key\":\"" + FakeKey + "\"}", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task PortalKeyHeaderOnly_IsForbiddenOnEveryPortalKeyMethod()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = hash);
        var client = WithKey(host.NewClient(), FakeKey);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/portal/key")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("/api/portal/key", new { key = WrongKey })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/portal/key")).StatusCode);
        Assert.Equal(hash, host.Settings.Current.Security.PortalKeyHash);
    }

    [Fact]
    public async Task WrongKeyHeaderOnly_IsForbiddenOnPortalKeyEndpoints()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = hash);
        var client = WithKey(host.NewClient(), WrongKey);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/portal/key")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PostAsJsonAsync("/api/portal/key", new { key = WrongKey })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/portal/key")).StatusCode);
    }

    [Fact]
    public async Task CookieWithWrongKeyHeader_StillWorks()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = hash);
        var client = await host.SignedInClientAsync();
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, WrongKey);

        var response = await client.GetAsync("/api/portal/key");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await Json(response)).GetProperty("set").GetBoolean());
    }

    [Fact]
    public async Task KeyAndHashNeverInPortalKeyResponses()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await client.PostAsJsonAsync("/api/portal/key", new { key = FakeKey });
        var hash = PortalKeyGate.HashKey(FakeKey);

        foreach (var path in new[] { "/api/portal/key", "/api/state", "/api/status", "/api/axl" })
        {
            var text = await client.GetStringAsync(path);
            Assert.DoesNotContain(FakeKey, text);
            Assert.DoesNotContain(hash, text);
        }

        var shortKey = await client.PostAsJsonAsync("/api/portal/key", new { key = "short" });
        var badText = await shortKey.Content.ReadAsStringAsync();
        Assert.DoesNotContain(FakeKey, badText);
        Assert.DoesNotContain(hash, badText);
    }

    [Fact]
    public async Task TheServedPage_HasThePortalKeyCard()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var html = await host.NewClient().GetStringAsync("/");

        Assert.Contains("portal-key-status", html);
        Assert.Contains("portal-key-input", html);
        Assert.Contains("portal-key-save", html);
        Assert.Contains("portal-key-clear", html);
        Assert.Contains("Not set", html);
    }

    [Fact]
    public void SettingsFileWithoutSecurity_LoadsWithEmptyHash()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novacdr-pk-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"TimeZoneId\":\"UTC\",\"Calendar\":\"Jalali\"}");

            var store = new SettingsStore(path, new FakeProtector());

            Assert.NotNull(store.Current.Security);
            Assert.Equal("", store.Current.Security.PortalKeyHash);
            Assert.Equal("UTC", store.Current.TimeZoneId);
            Assert.Equal(NovaCdr.Core.Time.CalendarKind.Jalali, store.Current.Calendar);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void SettingsFileWithNullSecurity_LoadsWithEmptyHash()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novacdr-pk-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, "{\"Security\":null}");

            var store = new SettingsStore(path, new FakeProtector());
            store.Update(s => s.Port = 8091);

            var reloaded = new SettingsStore(path, new FakeProtector());
            Assert.Equal("", reloaded.Current.Security.PortalKeyHash);
            Assert.Equal(8091, reloaded.Current.Port);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
