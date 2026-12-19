using Microsoft.Data.SqlClient;

namespace NovaIvr.Data.Tests;

public sealed class DatabaseTests : IvrSqlTestBase
{
    [SqlFact]
    public async Task MigrationsCreateTheDatabaseFromNothing()
    {
        Assert.False(string.IsNullOrWhiteSpace(ConnectionString));

        var names = new List<string>();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT name FROM sys.tables WHERE schema_id = SCHEMA_ID(N'dbo') ORDER BY name", connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var name = reader.GetString(0);
            if (!name.StartsWith("__", StringComparison.Ordinal))
            {
                names.Add(name);   // __EFMigrationsHistory is the migration bookkeeping table
            }
        }

        Assert.Equal(
            new[] { "Blacklist", "Call", "CallEvent", "CallVariable", "EntryPoint", "Workflow", "WorkflowDraft", "WorkflowVersion" },
            names.ToArray());
    }

    [SqlFact]
    public async Task TheSchemaWorksAfterTheMigrations()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        var published = await Store.PublishAsync(workflowId);

        Assert.True(published.Succeeded);
        Assert.Single(await Store.ListVersionsAsync(workflowId));
    }

    [SqlFact]
    public async Task AnUnreachableDatabaseThrowsAClearException()
    {
        var connectionString =
            "Server=tcp:127.0.0.1,65001;Database=NovaIvrTest_Unreachable;User Id=nobody;Password=no-password;" +
            "TrustServerCertificate=true;Connect Timeout=2";

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var store = new IvrStore(connectionString);

        var error = await Assert.ThrowsAsync<IvrStoreException>(() => store.ListWorkflowsAsync());
        stopwatch.Stop();

        Assert.Contains("IVR database", error.Message);
        Assert.NotNull(error.InnerException);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Took {stopwatch.Elapsed}.");
    }

    [SqlFact]
    public async Task EveryCallStatusRoundTrips()
    {
        foreach (var status in Enum.GetValues<CallStatus>())
        {
            var id = Guid.NewGuid();
            await Store.SaveCallAsync(new CallData
            {
                Id = id,
                SipCallId = "status-" + status + "@test",
                StartUtc = new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc),
                Status = status,
            });

            Assert.Equal(status, (await Store.GetCallAsync(id))!.Status);
        }
    }
}
