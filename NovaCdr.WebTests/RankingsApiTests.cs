using System.Net;
using System.Net.Http.Json;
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
}