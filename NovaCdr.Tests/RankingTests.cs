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

    private static Extension Dir(string dn, string name, string department = "") =>
        new(dn, name, department, "person", "", "", ExtensionSource.Manual);

    private Task SaveExtensions(params Extension[] rows) =>
        new ExtensionStore(_connection).UpsertAsync(rows, CancellationToken.None);

    [SqlFact]
    public async Task Person_TwoNumbersWithOneName_MergeAndACallBetweenThemCountsOnce()
    {
        await SaveExtensions(Dir("301", "Ali", "Sales"), Dir("302", "Ali", "Sales"));

        // One call (same cluster, call manager and call id) that two numbers of the same person took part in.
        await Save(
            Row("a", calling: "301", final: "302", seconds: 10),
            Row("b", calling: "302", final: "301", seconds: 20));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "person"),
            new NumberingSettings(), CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal("Ali", row.Key);
        Assert.Equal("Ali", row.Name);
        Assert.Equal("Sales", row.Department);
        Assert.Equal(1, row.Calls);
        Assert.Equal(1, row.AnsweredCalls);
        Assert.Equal(30, row.TalkSeconds);
    }

    [SqlFact]
    public async Task Person_ANumberWithoutAName_KeepsItsOwnRow()
    {
        await SaveExtensions(Dir("301", "Ali", "Sales"));

        await Save(
            Row("a", calling: "301", final: "401", seconds: 10, callId: 7),
            Row("b", calling: "302", final: "402", seconds: 10, callId: 8));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "person"),
            new NumberingSettings(), CancellationToken.None);

        Assert.Equal(2, page.Rows.Count);
        Assert.Contains(page.Rows, r => r.Key == "Ali" && r.Calls == 1);
        Assert.Contains(page.Rows, r => r.Key == "302" && r.Calls == 1);
    }

    [SqlFact]
    public async Task Person_DepartmentIsShownOnlyWhenAllItsNumbersShareIt()
    {
        await SaveExtensions(Dir("301", "Ali", "Sales"), Dir("302", "Ali", "Support"));

        await Save(Row("a", calling: "301", final: "401", seconds: 10, callId: 7));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "person"),
            new NumberingSettings(), CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal("Ali", row.Key);
        Assert.Equal("", row.Department);
    }

    [SqlFact]
    public async Task Department_NumbersWithoutADepartment_FormOneEmptyKeyRow()
    {
        await SaveExtensions(Dir("301", "Ali"), Dir("302", "Sara"));

        await Save(
            Row("a", calling: "301", final: "401", seconds: 10, callId: 7),
            Row("b", calling: "302", final: "402", seconds: 20, callId: 8));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "department"),
            new NumberingSettings(), CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal("", row.Key);
        Assert.Equal("", row.Name);
        Assert.Equal("", row.Department);
        Assert.Equal(2, row.Calls);
        Assert.Equal(30, row.TalkSeconds);
    }

    [SqlFact]
    public async Task Department_OneRowPerDepartment_WithTheDepartmentAsKey()
    {
        await SaveExtensions(Dir("301", "Ali", "Sales"), Dir("302", "Sara", "Sales"), Dir("303", "Reza", "Support"));

        await Save(
            Row("a", calling: "301", final: "401", seconds: 10, callId: 7),
            Row("b", calling: "302", final: "402", seconds: 10, callId: 8),
            Row("c", calling: "303", final: "403", seconds: 10, callId: 9));

        var page = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "department"),
            new NumberingSettings(), CancellationToken.None);

        Assert.Equal(2, page.Rows.Count);
        Assert.Equal("Sales", page.Rows[0].Key);
        Assert.Equal(2, page.Rows[0].Calls);
        Assert.Equal("", page.Rows[0].Name);
        Assert.Equal("Support", page.Rows[1].Key);
    }

    [SqlFact]
    public async Task Person_TiesAreOrderedByKeyAndTopLimitsTheGroups()
    {
        await SaveExtensions(Dir("301", "Sara"), Dir("302", "Ali"));

        await Save(
            Row("a", calling: "301", final: "401", seconds: 10, callId: 7),
            Row("b", calling: "302", final: "402", seconds: 10, callId: 8));

        var all = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "person"),
            new NumberingSettings(), CancellationToken.None);

        Assert.Equal(new[] { "Ali", "Sara" }, all.Rows.Select(r => r.Key).ToArray());

        var one = await Ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 1, Group: "person"),
            new NumberingSettings(), CancellationToken.None);

        Assert.Equal("Ali", Assert.Single(one.Rows).Key);
    }

    [SqlFact]
    public async Task Longest_AThreeRowCall_AppearsOnceWithItsLongestRow()
    {
        await Save(
            Row("a", calling: "301", final: "302", seconds: 10),
            Row("b", calling: "301", final: "302", seconds: 50),
            Row("c", calling: "301", final: "302", seconds: 20));

        var page = await Ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal(50, row.DurationSeconds);
        Assert.Equal("301", row.Calling);
    }

    [SqlFact]
    public async Task Longest_UnansweredCallsAndSystemAttempts_AreAbsent()
    {
        var settings = new NumberingSettings { SystemNumbers = { "999" } };

        await Save(
            Row("a", calling: "999", final: "302", seconds: 30, connected: false, callId: 7),
            Row("b", calling: "301", final: "302", seconds: 20, connected: false, callId: 8),
            Row("c", calling: "303", final: "304", seconds: 5, callId: 9));

        var page = await Ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 20),
            settings, CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal("303", row.Calling);
        Assert.Equal(5, row.DurationSeconds);
    }

    [SqlFact]
    public async Task Longest_OrdersByDurationThenNewestFirst_AndAppliesTop()
    {
        await Save(
            Row("a", calling: "301", final: "401", seconds: 60, callId: 7, at: Day.AddHours(8)),
            Row("b", calling: "302", final: "402", seconds: 60, callId: 8, at: Day.AddHours(10)),
            Row("c", calling: "303", final: "403", seconds: 120, callId: 9, at: Day.AddHours(9)));

        var page = await Ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 20),
            new NumberingSettings { InternalMaxDigits = 5 }, CancellationToken.None);

        Assert.Equal(new[] { "303", "302", "301" }, page.Rows.Select(r => r.Calling).ToArray());

        var one = await Ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 1),
            new NumberingSettings { InternalMaxDigits = 5 }, CancellationToken.None);

        Assert.Equal("303", Assert.Single(one.Rows).Calling);
    }

    [SqlFact]
    public async Task Longest_NamesComeFromTheExtensionDirectory()
    {
        await SaveExtensions(Dir("301", "Ali", "Sales"), Dir("302", "Sara", "Support"));
        await Save(Row("a", calling: "301", final: "302", seconds: 40));

        var page = await Ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 20),
            new NumberingSettings(), CancellationToken.None);

        var row = Assert.Single(page.Rows);
        Assert.Equal("Ali", row.CallingName);
        Assert.Equal("Sara", row.CalledName);
    }
}