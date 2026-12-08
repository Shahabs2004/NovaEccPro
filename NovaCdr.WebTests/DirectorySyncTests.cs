using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NovaCdr.Core.Cucm;
using NovaCdr.Core.Data;

namespace NovaCdr.WebTests;

public class DirectorySyncTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static AxlDirectoryRow Row(string dn, string first = "", string last = "", bool device = true, string forward = "") =>
        new(dn, "", "", "", "", first, last, device, forward);

    private static object Body(string host = "cucm.example", object? port = null, string password = "S3cret!pw",
        int minutes = 0, string thumbprint = "") =>
        new { host, port = port ?? 8443, version = "15.0", user = "axluser", password, trustedThumbprint = thumbprint, syncMinutes = minutes };

    private static async Task Configure(HttpClient client, string password = "S3cret!pw") =>
        (await client.PutAsJsonAsync("/api/axl", Body(password: password))).EnsureSuccessStatusCode();

    [Fact]
    public async Task SyncSavesMappedRowsAndRecordsCount()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);
        host.Axl.Rows.Add(Row("301", "Test", "Person"));
        host.Axl.Rows.Add(Row("8400", device: false, forward: "0912000000"));

        var outcome = await Json(await client.PostAsync("/api/axl/sync", null));

        Assert.True(outcome.GetProperty("ok").GetBoolean());
        Assert.Equal(2, outcome.GetProperty("rows").GetInt32());
        Assert.Equal(2, host.Extensions.Rows.Count);
        Assert.Equal("Test Person", host.Extensions.Rows.Single(r => r.Dn == "301").Name);
        Assert.Equal("shortcut", host.Extensions.Rows.Single(r => r.Dn == "8400").Kind);
        Assert.Equal(2, host.Sync.Status.Rows);
        Assert.Null(host.Sync.Status.Error);
    }

    [Fact]
    public async Task FailureIsRecordedAndNothingSaved()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);
        host.Axl.Rows.Add(Row("301"));
        host.Axl.Failure = new AxlException("Cannot connect to cucm.example:8443: refused");

        var outcome = await Json(await client.PostAsync("/api/axl/sync", null));

        Assert.False(outcome.GetProperty("ok").GetBoolean());
        Assert.Contains("refused", outcome.GetProperty("message").GetString());
        Assert.Empty(host.Extensions.Rows);
        Assert.Contains("refused", host.Sync.Status.Error);
    }

    [Fact]
    public async Task UnexpectedErrorShowsGenericMessage()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);
        host.Axl.Failure = new InvalidOperationException("secret internal detail S3cret!pw");

        var outcome = await Json(await client.PostAsync("/api/axl/sync", null));

        Assert.False(outcome.GetProperty("ok").GetBoolean());
        Assert.DoesNotContain("S3cret", outcome.GetProperty("message").GetString());
    }

    [Fact]
    public async Task RunsNeverOverlap()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);
        host.Axl.Hold = new TaskCompletionSource();
        host.Axl.Rows.Add(Row("301"));

        var first = host.Sync.RunAsync(CancellationToken.None);
        while (host.Axl.QueryCalls == 0) await Task.Delay(10);
        var second = await host.Sync.RunAsync(CancellationToken.None);
        host.Axl.Hold.SetResult();
        var firstOutcome = await first;

        Assert.False(second.Ok);
        Assert.Contains("already running", second.Message);
        Assert.True(firstOutcome.Ok);
        Assert.Equal(1, host.Axl.QueryCalls);
    }

    [Fact]
    public async Task NotConfiguredDoesNothingAndSaysSo()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var outcome = await Json(await client.PostAsync("/api/axl/sync", null));

        Assert.False(outcome.GetProperty("ok").GetBoolean());
        Assert.Contains("not set up", outcome.GetProperty("message").GetString());
        Assert.Equal(0, host.Axl.QueryCalls);
    }

    [Fact]
    public async Task PutAxlStoresPasswordProtectedAndGetNeverReturnsIt()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        await Configure(client);
        var raw = await client.GetStringAsync("/api/axl");
        var get = JsonDocument.Parse(raw).RootElement;
        var file = File.ReadAllText(Path.Combine(host.Folder, "settings.json"));

        Assert.DoesNotContain("S3cret", raw);
        Assert.DoesNotContain("S3cret", file);
        Assert.True(get.GetProperty("hasPassword").GetBoolean());
        Assert.Equal("cucm.example", get.GetProperty("host").GetString());
        Assert.Equal("axluser", get.GetProperty("user").GetString());
        Assert.Equal("S3cret!pw", host.Settings.Protector.Unprotect(host.Settings.Current.Axl.PasswordProtected));
    }

    [Fact]
    public async Task EmptyPasswordKeepsTheOldOne()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);

        (await client.PutAsJsonAsync("/api/axl", Body(host: "other.example", password: ""))).EnsureSuccessStatusCode();
        host.Axl.Rows.Add(Row("301"));
        await client.PostAsync("/api/axl/sync", null);

        Assert.Equal("other.example", host.Axl.LastSettings!.Host);
        Assert.Equal("S3cret!pw", host.Axl.LastSettings.Password);
    }

    [Fact]
    public async Task BadPortIs400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        foreach (var port in new[] { 0, 70000, -1 })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/axl", Body(port: port))).StatusCode);

        Assert.Equal("", host.Settings.Current.Axl.Host);
    }

    [Fact]
    public async Task OtherBadValuesAre400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/axl", Body(host: "a/b"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/axl", Body(thumbprint: "12AB"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/axl", Body(minutes: -5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/axl", Body(minutes: 5000))).StatusCode);
    }

    [Fact]
    public async Task AxlEndpointsNeedASession()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = host.NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/axl")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync("/api/axl", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/axl/test", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/axl/sync", null)).StatusCode);
    }

    [Fact]
    public async Task TestUsesTypedValues()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);

        var result = await Json(await client.PostAsJsonAsync("/api/axl/test", Body(host: "typed.example", password: "")));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Contains("typed.example", result.GetProperty("message").GetString());
        Assert.Equal("typed.example", host.Axl.LastSettings!.Host);
        Assert.Equal("S3cret!pw", host.Axl.LastSettings.Password);
        Assert.Equal("cucm.example", host.Settings.Current.Axl.Host);
    }

    [Fact]
    public async Task TestReportsFailureAsMessageNotError()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        host.Axl.Failure = new AxlException("CUCM refused the AXL user name or password.");

        var response = await client.PostAsJsonAsync("/api/axl/test", Body());
        var result = await Json(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Contains("user name or password", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task SyncNowReturnsOutcomeAndStatusShowsDirectory()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();
        await Configure(client);
        host.Axl.Rows.Add(Row("301"));

        await client.PostAsync("/api/axl/sync", null);
        var status = (await Json(await client.GetAsync("/api/status"))).GetProperty("directory");

        Assert.Equal(1, status.GetProperty("rows").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, status.GetProperty("lastSync").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("error").ValueKind);
    }
}
