using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace NovaCdr.WebTests;

public class ConnectionTests
{
    [Fact]
    public async Task ConnectionWithoutDatabaseIsRefusedWithAClearMessage()
    {
        await using var host = await TestHost.StartAsync(setUp: true);
        var client = await host.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/connection",
            new { connectionString = "Server=(localdb)\\NovaCdrTest;Integrated Security=true" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString();
        Assert.Contains("Database", error);
    }

    [Fact]
    public async Task SetupWithoutDatabaseIsRefusedAndNothingIsStored()
    {
        await using var host = await TestHost.StartAsync();

        var response = await host.NewClient().PostAsJsonAsync("/api/setup",
            new { password = "a-long-enough-password", connectionString = "Server=db;Integrated Security=true" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(host.Settings.Current.IsSetUp);
    }
}
