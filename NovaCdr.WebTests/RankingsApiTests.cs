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
    public async Task RankingsFakeThrowsTimeout_503()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        host.Calls.Fail = new TimeoutException("boom");
        var client = await host.SignedInClientAsync();

        var response = await client.GetAsync("/api/reports/rankings?from=2026/12/05&by=callers");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}