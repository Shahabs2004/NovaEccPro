using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using NovaEccPro;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

public class PortalKeyEndpointTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";

    [Fact]
    public async Task GetPortalKey_WithoutSession_Returns401()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        var response = await client.GetAsync("api/portal/key");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetPortalKey_WithSession_ReturnsSetFalse()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        // sign in with default password
        var login = await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        Assert.True(login.IsSuccessStatusCode);
        var response = await client.GetAsync("api/portal/key");
        Assert.True(response.IsSuccessStatusCode);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.NotNull(body);
        Assert.False(((JsonElement)body!["set"]).GetBoolean());
    }

    [Fact]
    public async Task PostPortalKey_ShortKey_Returns400()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        var response = await client.PostAsJsonAsync("api/portal/key", new { key = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PostPortalKey_WhitespaceKey_Returns400()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        var response = await client.PostAsJsonAsync("api/portal/key", new { key = "   has space   " });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PostPortalKey_ValidKey_SetsHash()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        var response = await client.PostAsJsonAsync("api/portal/key", new { key = FakeKey });
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task GetPortalKey_AfterSet_ReturnsSetTrue()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        await client.PostAsJsonAsync("api/portal/key", new { key = FakeKey });
        var response = await client.GetAsync("api/portal/key");
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.True(((JsonElement)body!["set"]).GetBoolean());
    }

    [Fact]
    public async Task DeletePortalKey_ClearsHash()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        await client.PostAsJsonAsync("api/portal/key", new { key = FakeKey });
        var del = await client.DeleteAsync("api/portal/key");
        Assert.True(del.IsSuccessStatusCode);
        var response = await client.GetAsync("api/portal/key");
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.False(((JsonElement)body!["set"]).GetBoolean());
    }

    [Fact]
    public async Task PortalAuthenticatedRequest_Gets403_OnGetPortalKey()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", FakeKey);
        var response = await client.GetAsync("api/portal/key");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CookieAndWrongKeyHeaderIsAccepted()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", "wrong-key-value-1234567890");
        var response = await client.GetAsync("api/portal/key");
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task KeyHeaderOnlyGets403()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", FakeKey);
        var response = await client.GetAsync("api/portal/key");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task NeitherGets401()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        var response = await client.GetAsync("api/portal/key");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PortalAuthenticatedRequest_PassesExistingGates()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", FakeKey);
        var response = await client.GetAsync("api/ping");
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task PortalAuthenticatedRequestPassesDashboardTokenGate()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(s => s.Security.DashboardToken = "secret-token", portalKeyHash: hash);
        var client = host.Client();
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", FakeKey);
        // no X-Dashboard-Token header
        var response = await client.GetAsync("api/ping");
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task WrongKeyWithTokenConfiguredIsStillRefused()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(s => s.Security.DashboardToken = "secret-token", portalKeyHash: hash);
        var client = host.Client();
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", "wrong");
        var response = await client.GetAsync("api/ping");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PortalKeyDoesNotAffectSettingsSave()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        // load settings
        var get = await client.GetAsync("api/settings");
        var json = await get.Content.ReadAsStringAsync();
        Assert.DoesNotContain("portalKeyHash", json, StringComparison.OrdinalIgnoreCase);
        // save settings (empty dto-ish) and ensure hash preserved
        var dto = new Dictionary<string, object> { ["mode"] = "SQL" };
        // Use a minimal valid settings payload by reading current then posting back.
        var current = await client.GetFromJsonAsync<Dictionary<string, object>>("api/settings");
        var res = await client.PostAsJsonAsync("api/settings", current);
        // hash should still be set
        var pk = await client.GetAsync("api/portal/key");
        var body = await pk.Content.ReadFromJsonAsync<Dictionary<string, object>>();
        Assert.True(((JsonElement)body!["set"]).GetBoolean());
    }

    [Fact]
    public async Task EccPath_WithoutSessionOrKey_ReturnsOk()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        var response = await client.GetAsync("ecc");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task EccPath_WithPortalKeyHeader_Unchanged()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        var r1 = await client.GetAsync("ecc");
        client.DefaultRequestHeaders.Add("X-Nova-Portal-Key", FakeKey);
        var r2 = await client.GetAsync("ecc");
        Assert.Equal(r1.StatusCode, r2.StatusCode);
    }

    [Fact]
    public async Task UnauthenticatedBrowserGet_RedirectsToLoginHtml()
    {
        await using var host = await EccTestHost.StartAsync();
        var client = host.Client();
        // Do not follow redirects.
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var c = new HttpClient(handler) { BaseAddress = host.Address };
        var response = await c.GetAsync("");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var loc = response.Headers.Location?.ToString();
        Assert.NotNull(loc);
        Assert.Contains("login.html", loc);
        // relative, not absolute
        Assert.False(loc!.StartsWith("http", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task KeyAndHashNeverInApiResponses()
    {
        var key = "super-secret-fake-key-abcdefghijklmnopqrstuvwxyz";
        var hash = PortalKeyGate.HashKey(key);
        await using var host = await EccTestHost.StartAsync(portalKeyHash: hash);
        var client = host.Client();
        await client.PostAsJsonAsync("api/login", new { password = "P@ssw0rd" });
        // set the key via endpoint using the fake key
        await client.PostAsJsonAsync("api/portal/key", new { key });

        var endpoints = new[] { "api/portal/key", "api/settings", "api/status" };
        foreach (var ep in endpoints)
        {
            var resp = await client.GetAsync(ep);
            var text = await resp.Content.ReadAsStringAsync();
            Assert.DoesNotContain(key, text);
            Assert.DoesNotContain(hash, text);
        }

        // error body
        var bad = await client.PostAsJsonAsync("api/portal/key", new { key = "short" });
        var badText = await bad.Content.ReadAsStringAsync();
        Assert.DoesNotContain(key, badText);
        Assert.DoesNotContain(hash, badText);
    }
}
