using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NovaCdr.Core.Data;

namespace NovaCdr.WebTests;

public class RankingsApiTests
{
    [Fact]
    public async Task RankingsWithoutSession_401()
    {
        await using var host = await TestHost.StartAsync(setUp: true);

        var response = await host.NewClient().GetAsync("/api/reports/rankings?from=2026/12/05&by=callers");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("top=0")]
    [InlineData("top=101")]
    [InlineData("by=xyz")]
    [InlineData("")]
    [InlineData("from=2026/12/05")]
    [InlineData("from=2026/12/05&by=callers&metric=nope")]
    [InlineData("from=2026/12/05&by=callers&group=xyz")]
    public async Task RankingsWithBadInput_400(string query)
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await response.Content.ReadAsStringAsync())));
    }

    [Fact]
    public async Task RankingsSignedIn_ValidRequest_200WithRows()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.RankRows.Add(new RankRow("123", "Ali", "Sales", 5, 3, 120));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?from=2026/12/05&by=callers");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = doc.RootElement.GetProperty("rows");
        Assert.Equal(1, rows.GetArrayLength());
        var r = rows[0];
        Assert.Equal("123", r.GetProperty("key").GetString());
        Assert.Equal("Ali", r.GetProperty("name").GetString());
        Assert.Equal("Sales", r.GetProperty("department").GetString());
        Assert.Equal(5, r.GetProperty("calls").GetInt32());
        Assert.Equal(3, r.GetProperty("answeredCalls").GetInt32());
        Assert.Equal(120, r.GetProperty("talkSeconds").GetInt32());
    }

    [Fact]
    public async Task RankingsByCalled_MetricSeconds_DirectionOutgoing_Top5_DatesReachFake()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?by=called&metric=seconds&direction=outgoing&top=5&from=2026/12/01&to=2026/12/05");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var q = host.Calls.LastRankQuery!;
        Assert.Equal("called", q.By);
        Assert.Equal("seconds", q.Metric);
        Assert.Equal(NovaCdr.Core.Numbering.Direction.Outgoing, q.Direction);
        Assert.Equal(5, q.Top);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), q.FromUtc);
        Assert.Equal(new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc), q.ToUtcExclusive);
    }

    [Fact]
    public async Task RankingsGroup_ReachesTheFake()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?from=2026/12/05&by=callers&group=person");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("person", host.Calls.LastRankQuery!.Group);
    }

    [Fact]
    public async Task RankingsLongest_200WithItsOwnRows()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.LongestRows.Add(new LongestRow(
            new DateTime(2026, 12, 5, 8, 30, 0, DateTimeKind.Utc), "301", "Ali", "09120000000", "Outside", 120));
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?from=2026/12/05&by=longest&top=5&metric=nope&group=xyz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var q = host.Calls.LastRankQuery!;
        Assert.Equal("longest", q.By);
        Assert.Equal(5, q.Top);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = doc.RootElement.GetProperty("rows");
        Assert.Equal(1, rows.GetArrayLength());
        var r = rows[0];
        Assert.Equal("2026/12/05 08:30:00", r.GetProperty("time").GetString());
        Assert.Equal("301", r.GetProperty("calling").GetString());
        Assert.Equal("Ali", r.GetProperty("callingName").GetString());
        Assert.Equal("09120000000", r.GetProperty("finalCalled").GetString());
        Assert.Equal("Outside", r.GetProperty("calledName").GetString());
        Assert.Equal(120, r.GetProperty("durationSeconds").GetInt32());
    }

    [Fact]
    public async Task RankingsFakeThrowsTimeout_503()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new TimeoutException("boom");
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?from=2026/12/05&by=callers");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}