using System.Net;
using System.Text.Json;
using NovaCdr.Core.Data;

namespace NovaCdr.WebTests;

public class NamesApiTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static Extension Ext(string dn, string name, string department = "", string kind = "person") =>
        new(dn, name, department, kind, "", "", ExtensionSource.Manual);

    [Fact]
    public async Task RowsCarryNamesAndDepartments()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.Add(Ext("301", "Test Person", "Sales"));
        host.Calls.Rows.Add(TestHost.Call("a", calling: "301", called: "302"));
        var client = await host.SignedInClientAsync();

        var row = (await Json(await client.GetAsync("/api/calls?from=2026/12/05"))).GetProperty("rows")[0];

        Assert.Equal("Test Person", row.GetProperty("callingName").GetString());
        Assert.Equal("Sales", row.GetProperty("callingDepartment").GetString());
        Assert.Equal("", row.GetProperty("calledName").GetString());
        Assert.Equal("", row.GetProperty("calledDepartment").GetString());
        Assert.Equal("", row.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task OriginalRedirectAndKindOfTheFinalNumberAreFilledIn()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.Add(Ext("302", "Original Person"));
        host.Extensions.Rows.Add(Ext("8400", "Mobile Shortcut", "", "shortcut"));
        var record = TestHost.Call("a", calling: "301", called: "8400", original: "302") with { LastRedirect = "302" };
        host.Calls.Rows.Add(record);
        var client = await host.SignedInClientAsync();

        var row = (await Json(await client.GetAsync("/api/calls?from=2026/12/05"))).GetProperty("rows")[0];

        Assert.Equal("Original Person", row.GetProperty("originalCalledName").GetString());
        Assert.Equal("Original Person", row.GetProperty("redirectName").GetString());
        Assert.Equal("Mobile Shortcut", row.GetProperty("calledName").GetString());
        Assert.Equal("shortcut", row.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task NameFilterBecomesNumbers()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.AddRange(new[] { Ext("301", "Test Person"), Ext("305", "Other Person"), Ext("309", "Somebody") });
        var client = await host.SignedInClientAsync();

        (await client.GetAsync("/api/calls?from=2026/12/05&name=per")).EnsureSuccessStatusCode();

        Assert.Equal(new[] { "301", "305" }, host.Calls.LastQuery!.Numbers.ToArray());
    }

    [Fact]
    public async Task DepartmentAndNumberCombineAsEither()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.AddRange(new[] { Ext("301", "A", "Sales"), Ext("302", "B", "Sales"), Ext("303", "C", "Support") });
        var client = await host.SignedInClientAsync();

        (await client.GetAsync("/api/calls?from=2026/12/05&department=Sales&number=400")).EnsureSuccessStatusCode();

        Assert.Equal(new[] { "400", "301", "302" }, host.Calls.LastQuery!.Numbers.OrderBy(n => n == "400" ? 0 : 1).ThenBy(n => n).ToArray());
        Assert.Equal(3, host.Calls.LastQuery.Numbers.Count);
    }

    [Fact]
    public async Task NoMatchingExtensionGivesEmptyResultWithoutSearching()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Rows.Add(TestHost.Call("a"));
        var client = await host.SignedInClientAsync();

        var body = await Json(await client.GetAsync("/api/calls?from=2026/12/05&name=nobody"));

        Assert.Equal(0, body.GetProperty("total").GetInt32());
        Assert.Equal(0, body.GetProperty("rows").GetArrayLength());
        Assert.Null(host.Calls.LastQuery);
    }

    [Fact]
    public async Task NoMatchStillSearchesTheTypedNumber()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        (await client.GetAsync("/api/calls?from=2026/12/05&name=nobody&number=400")).EnsureSuccessStatusCode();

        Assert.Equal(new[] { "400" }, host.Calls.LastQuery!.Numbers.ToArray());
    }

    [Fact]
    public async Task MoreThanThousandMatchesIs400WithMessage()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.ForcedFind = Enumerable.Range(0, 1001).Select(i => "n" + i).ToList();
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&name=a");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Narrow", (await Json(response)).GetProperty("error").GetString());
        Assert.Null(host.Calls.LastQuery);
    }

    [Fact]
    public async Task MatchesPlusTypedNumbersAboveTheCapIs400()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.ForcedFind = Enumerable.Range(0, 1000).Select(i => "n" + i).ToList();
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/calls?from=2026/12/05&name=a&number=400");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(host.Calls.LastQuery);
    }

    [Fact]
    public async Task DepartmentsEndpointNeedsSession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.NewClient().GetAsync("/api/departments")).StatusCode);
    }

    [Fact]
    public async Task DepartmentsEndpointReturnsTheList()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Extensions.Rows.AddRange(new[] { Ext("1", "A", "Sales"), Ext("2", "B", "Accounts"), Ext("3", "C", "Sales"), Ext("4", "D") });
        var client = await host.SignedInClientAsync();

        var list = await Json(await client.GetAsync("/api/departments"));

        Assert.Equal(new[] { "Accounts", "Sales" }, list.EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task NamesAreLookedUpOnceForAllRows()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        for (var i = 0; i < 20; i++) host.Calls.Rows.Add(TestHost.Call("p" + i, calling: "30" + i % 5));
        var client = await host.SignedInClientAsync();

        (await client.GetAsync("/api/calls?from=2026/12/05")).EnsureSuccessStatusCode();

        Assert.Equal(1, host.Extensions.GetCalls);
    }
}
