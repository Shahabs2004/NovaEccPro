using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NovaCdr;

namespace NovaCdr.WebTests;

public class PortalAccessTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";
    private const string WrongKey = "wrong-key-value-1234567890";

    private static string Hash => PortalKeyGate.HashKey(FakeKey);

    private static HttpClient WithKey(HttpClient client, string key = FakeKey)
    {
        client.DefaultRequestHeaders.Add(PortalKeyGate.HeaderName, key);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task ValidKey_Loopback_ReachesEveryProtectedGetEndpoint()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        host.Calls.Rows.Add(TestHost.Call("a"));
        host.Extensions.Rows.Add(new NovaCdr.Core.Data.Extension("301", "Fake Person", "Sales", "person", "", "", NovaCdr.Core.Data.ExtensionSource.Manual));
        var client = WithKey(host.NewClient());

        var state = await Json(await client.GetAsync("/api/state"));
        Assert.False(state.GetProperty("setupRequired").GetBoolean());
        Assert.True(state.GetProperty("signedIn").GetBoolean());

        var endpoints = new[]
        {
            "/api/calls?from=2026/12/05",
            "/api/departments",
            "/api/status",
            "/api/axl",
            "/api/extensions",
            "/api/extensions.csv",
            "/api/calls/export.xlsx?from=2026/12/05",
            "/api/reports/rankings?from=2026/12/05&by=callers"
        };
        foreach (var path in endpoints)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task ValidKey_AllowsApiWrites()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = WithKey(host.NewClient());

        var connection = await client.PostAsJsonAsync("/api/connection",
            new { connectionString = "Server=db2;Database=NovaCdr" });
        Assert.Equal(HttpStatusCode.OK, connection.StatusCode);
        Assert.Equal("Server=db2;Database=NovaCdr", host.Settings.ConnectionString);

        var put = await client.PutAsJsonAsync("/api/extensions/301", new { name = "Fake Person" });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var delete = await client.DeleteAsync("/api/extensions/301");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task WrongOrNonLoopbackKey_LooksExactlyLikeNotSignedIn()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);

        var plain = host.NewClient();
        var plainStatus = await plain.GetAsync("/api/status");
        var plainStatusBody = await plainStatus.Content.ReadAsStringAsync();
        var plainStateBody = await plain.GetStringAsync("/api/state");

        var wrong = WithKey(host.NewClient(), WrongKey);
        var wrongStatus = await wrong.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongStatus.StatusCode);
        Assert.Equal(plainStatusBody, await wrongStatus.Content.ReadAsStringAsync());
        Assert.Equal(plainStateBody, await wrong.GetStringAsync("/api/state"));

        host.Remote = IPAddress.Parse("192.0.2.10");
        var remoteKey = WithKey(host.NewClient());
        var remoteStatus = await remoteKey.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, remoteStatus.StatusCode);
        Assert.Equal(plainStatusBody, await remoteStatus.Content.ReadAsStringAsync());
        Assert.Equal(plainStateBody, await remoteKey.GetStringAsync("/api/state"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await remoteKey.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
    }

    [Fact]
    public async Task ForwardedHeaders_NeverGrantOrBlockPortalKey()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);

        // A non-loopback caller claiming to be loopback in forwarded headers is still refused.
        host.Remote = IPAddress.Parse("192.0.2.10");
        var remote = host.NewClient();
        var remoteRequest = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        remoteRequest.Headers.TryAddWithoutValidation(PortalKeyGate.HeaderName, FakeKey);
        remoteRequest.Headers.TryAddWithoutValidation("X-Forwarded-For", "127.0.0.1");
        remoteRequest.Headers.TryAddWithoutValidation("Forwarded", "for=127.0.0.1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await remote.SendAsync(remoteRequest)).StatusCode);

        // A loopback caller with forwarded headers is still accepted: the gate never reads them.
        host.Remote = IPAddress.Loopback;
        var local = host.NewClient();
        var localRequest = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        localRequest.Headers.TryAddWithoutValidation(PortalKeyGate.HeaderName, FakeKey);
        localRequest.Headers.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.10");
        localRequest.Headers.TryAddWithoutValidation("Forwarded", "for=192.0.2.10");
        Assert.Equal(HttpStatusCode.OK, (await local.SendAsync(localRequest)).StatusCode);
    }

    [Fact]
    public async Task InvalidStoredHash_RefusesValidKey()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = "not-a-sha256");
        var client = WithKey(host.NewClient());

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task PortalKey_WhenNotSetUp_ReportsNotSetUpAndNeverSignedIn()
    {
        await using var host = await TestHost.StartAsync(configure: s => s.Security.PortalKeyHash = Hash);
        var client = WithKey(host.NewClient());

        var state = await Json(await client.GetAsync("/api/state"));

        Assert.True(state.GetProperty("setupRequired").GetBoolean());
        Assert.False(state.GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/calls?from=2026/12/05")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/portal/key")).StatusCode);
    }

    [Fact]
    public async Task Setup_WithPortalKeyHeader_IsForbiddenBeforeLoopbackCheck()
    {
        await using var host = await TestHost.StartAsync(configure: s => s.Security.PortalKeyHash = Hash);

        // Loopback with the right key, the wrong key, and an empty header value.
        foreach (var key in new[] { FakeKey, WrongKey, "" })
        {
            var client = host.NewClient();
            var get = new HttpRequestMessage(HttpMethod.Get, "/api/setup");
            get.Headers.TryAddWithoutValidation(PortalKeyGate.HeaderName, key);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(get)).StatusCode);

            var post = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
            {
                Content = new StringContent(
                    "{\"password\":\"" + TestHost.Password + "\"}", Encoding.UTF8, "application/json")
            };
            post.Headers.TryAddWithoutValidation(PortalKeyGate.HeaderName, key);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(post)).StatusCode);
        }

        // Non-loopback with the right key.
        host.Remote = IPAddress.Parse("192.0.2.10");
        var remote = new HttpRequestMessage(HttpMethod.Get, "/api/setup");
        remote.Headers.TryAddWithoutValidation(PortalKeyGate.HeaderName, FakeKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.NewClient().SendAsync(remote)).StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }

    [Fact]
    public async Task Setup_WithRealSessionAndPortalKeyHeader_IsAlsoForbidden()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = WithKey(await host.SignedInClientAsync());

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/setup")).StatusCode);
        var post = await client.PostAsJsonAsync("/api/setup", new { password = "another long password" });
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
    }

    [Fact]
    public async Task DirectPasswordLogin_StillWorksTheSameWay()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);
        var client = host.NewClient();

        Assert.False((await Json(await client.GetAsync("/api/state"))).GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/login", new { password = "not the password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/login", new { password = TestHost.Password })).StatusCode);

        var state = await Json(await client.GetAsync("/api/state"));
        Assert.True(state.GetProperty("signedIn").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/portal/key")).StatusCode);
    }

    [Fact]
    public async Task KeyAndHashNeverAppearInLogLines()
    {
        await using var host = await TestHost.StartAsync(setUp: true, configure: s => s.Security.PortalKeyHash = Hash);

        var good = WithKey(host.NewClient());
        await good.GetAsync("/api/status");

        var wrong = WithKey(host.NewClient(), WrongKey);
        await wrong.GetAsync("/api/status");

        host.Remote = IPAddress.Parse("192.0.2.10");
        var remote = WithKey(host.NewClient());
        await remote.GetAsync("/api/status");

        Assert.NotEmpty(host.Logs);
        Assert.Contains(host.Logs, line => line.Contains("Portal key rejected"));
        foreach (var line in host.Logs)
        {
            Assert.DoesNotContain(FakeKey, line);
            Assert.DoesNotContain(WrongKey, line);
            Assert.DoesNotContain(Hash, line);
        }
    }

    [Fact]
    public async Task PortalKeyResponses_NeverContainStoredSqlOrAxlSecrets()
    {
        const string fakeAxlPassword = "FAKE-DO-NOT-USE-AXL-PW-456";
        const string fakeConnection =
            "Server=fake-sql-host.invalid;Database=FakeCdrDb;User Id=fake-sql-user;Password=FAKE-DO-NOT-USE-SQL-PW-123;Encrypt=True";
        var protector = new FakeProtector();

        await using var host = await TestHost.StartAsync(setUp: true, configure: s =>
        {
            s.Security.PortalKeyHash = Hash;
            s.ConnectionStringProtected = protector.Protect(fakeConnection);
            s.Axl.Host = "fake-cucm.invalid";
            s.Axl.User = "fake-axl-user";
            s.Axl.PasswordProtected = protector.Protect(fakeAxlPassword);
        });
        host.Calls.Rows.Add(TestHost.Call("a"));
        host.Extensions.Rows.Add(new NovaCdr.Core.Data.Extension("301", "Fake Person", "Sales", "person", "", "", NovaCdr.Core.Data.ExtensionSource.Manual));
        Assert.Equal(fakeConnection, host.Settings.ConnectionString);

        var client = WithKey(host.NewClient());
        var secrets = new[]
        {
            fakeConnection,
            "FAKE-DO-NOT-USE-SQL-PW-123",
            fakeAxlPassword,
            "Password=FAKE",
            "User Id=fake-sql-user"
        };

        var endpoints = new (string Path, int Status)[]
        {
            ("/", 200),
            ("/index.html", 200),
            ("/app.js", 200),
            ("/styles.css", 200),
            ("/favicon.ico", 204),
            ("/api/state", 200),
            ("/api/setup", 403),
            ("/api/calls?from=2026/12/05", 200),
            ("/api/departments", 200),
            ("/api/status", 200),
            ("/api/axl", 200),
            ("/api/extensions", 200),
            ("/api/extensions.csv", 200),
            ("/api/calls/export.xlsx?from=2026/12/05", 200),
            ("/api/reports/rankings?from=2026/12/05&by=callers", 200),
            ("/api/portal/key", 403)
        };

        foreach (var (path, expected) in endpoints)
        {
            var response = await client.GetAsync(path);
            Assert.Equal(expected, (int)response.StatusCode);
            var body = Encoding.Latin1.GetString(await response.Content.ReadAsByteArrayAsync());
            foreach (var secret in secrets)
                Assert.False(body.Contains(secret, StringComparison.Ordinal),
                    $"The response from {path} contains a stored secret.");
        }
    }
}
