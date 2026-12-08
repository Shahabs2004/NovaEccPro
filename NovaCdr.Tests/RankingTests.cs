using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Tests;

public sealed class RankingTests : IAsyncLifetime
{
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _database = "NovaCdrTest_" + Guid.NewGuid().ToString("N");
    private string? _server;
    private string _connection = string.Empty;

    private CdrStore Store => new(_connection);
    private RankStore Ranks => new(_connection);

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server)) return;

        _connection = new SqlConnectionStringBuilder(_server) { InitialCatalog = _database }.ConnectionString;
        await Store.EnsureSchemaAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server)) return;

        SqlConnection.ClearAllPools();
        var master = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            $"IF DB_ID(N'{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END",
            connection);
        await command.ExecuteNonQueryAsync();
    }

    private static CdrRecord Row(string pkid, string calling = "301", string final = "302",
        DateTime? at = null, bool connected = true, int seconds = 30, string cluster = "C1",
        int cm = 1, long callId = 7, string origDevice = "PhoneA", int origCause = 0, int destCause = 16)
    {
        var start = at ?? Day.AddHours(8);
        return new CdrRecord(cluster, pkid, cm, callId, start, connected ? start : null, start.AddSeconds(seconds), seconds,
            calling, final, final, "", "", "", origDevice, "PhoneB", origCause, destCause, 0, "");
    }

    private Task Save(params CdrRecord[] rows) => Store.ImportAsync("t.txt", rows, CancellationToken.None);

    [SqlFact]
    public async Task OneCallWithThreeRows_CountsOnceAndSecondsSummed()
    {
        await Save(
            Row("a", calling: "301", final: "302", seconds: 10),
            Row("b", calling: "301", final: "302", seconds: 10),
            Row("c", calling: "301", final: "302", seconds: 10));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        Assert.Single(page.Rows);
        Assert.Equal("301", page.Rows[0].Key);
        Assert.Equal(1, page.Rows[0].Calls);
        Assert.Equal(30, page.Rows[0].TalkSeconds);
        Assert.Equal(1, page.Rows[0].AnsweredCalls);
    }

    [SqlFact]
    public async Task SystemAttempts_AreNotCounted()
    {
        var settings = new NumberingSettings { SystemNumbers = { "999" } };
        await Save(
            Row("a", calling: "999", final: "302", connected: false, seconds: 0),
            Row("b", calling: "301", final: "302", seconds: 30));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20),
            settings, CancellationToken.None);

        Assert.DoesNotContain(page.Rows, r => r.Key == "999");
        Assert.Contains(page.Rows, r => r.Key == "301");
    }

    [SqlFact]
    public async Task ExternalCaller_DoesNotAppearUnderCallers()
    {
        await Save(Row("a", calling: "09120000000", final: "302", seconds: 30));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        Assert.DoesNotContain(page.Rows, r => r.Key == "09120000000");
    }

    [SqlFact]
    public async Task Ties_AreOrderedByKey()
    {
        await Save(
            Row("a", calling: "301", final: "302", seconds: 30),
            Row("b", calling: "302", final: "303", seconds: 30, cluster: "C2"));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20),
            new NumberingSettings { InternalMaxDigits = 5 }, CancellationToken.None);

        Assert.True(page.Rows.Count >= 2);
        var keys = page.Rows.Select(r => r.Key).ToList();
        Assert.Equal(keys.OrderBy(k => k).ToList(), keys);
    }

    [SqlFact]
    public async Task Called_SkipsEmptyAndConferenceIds()
    {
        await Save(
            Row("a", calling: "301", final: "", seconds: 30),
            Row("b", calling: "301", final: "b123", seconds: 30, cluster: "C2"));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "called", Metric: "calls", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        Assert.DoesNotContain(page.Rows, r => r.Key == "");
        Assert.DoesNotContain(page.Rows, r => r.Key == "b123");
    }

    [SqlFact]
    public async Task DirectionFilter_Applies()
    {
        await Save(Row("a", calling: "301", final: "09120000000", seconds: 30));

        var outgoing = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Direction: Direction.Outgoing),
            new NumberingSettings(), CancellationToken.None);

        Assert.Contains(outgoing.Rows, r => r.Key == "301");
    }

    [SqlFact]
    public async Task MetricSeconds_OrdersBySeconds()
    {
        await Save(
            Row("a", calling: "301", final: "302", seconds: 10),
            Row("b", calling: "302", final: "303", seconds: 100, cluster: "C2"));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "seconds", Top: 20),
            new NumberingSettings { InternalMaxDigits = 5 }, CancellationToken.None);

        Assert.True(page.Rows.Count >= 2);
        Assert.Equal("302", page.Rows[0].Key);
    }

    [SqlFact]
    public async Task Top_LimitsRows()
    {
        await Save(
            Row("a", calling: "301", final: "302", seconds: 10, cluster: "C1"),
            Row("b", calling: "302", final: "303", seconds: 20, cluster: "C2"),
            Row("c", calling: "303", final: "304", seconds: 30, cluster: "C3"));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 2),
            new NumberingSettings { InternalMaxDigits = 5 }, CancellationToken.None);

        Assert.Equal(2, page.Rows.Count);
    }

    [SqlFact]
    public async Task NameAndDepartment_ComeFromExtension()
    {
        await Store.EnsureSchemaAsync(CancellationToken.None);
        // insert extension row
        var extStore = new ExtensionStore(_connection);
        await extStore.UpsertAsync(new[] { new Extension("301", "Alice", "Sales", "person", "", "", ExtensionSource.Manual) }, CancellationToken.None);

        await Save(Row("a", calling: "301", final: "302", seconds: 30));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        Assert.Equal("Alice", page.Rows[0].Name);
        Assert.Equal("Sales", page.Rows[0].Department);
    }
}