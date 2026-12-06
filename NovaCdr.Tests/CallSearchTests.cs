using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Tests;

public sealed class CallSearchTests : IAsyncLifetime
{
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _database = "NovaCdrTest_" + Guid.NewGuid().ToString("N");
    private string? _server;
    private string _connection = string.Empty;

    private CdrStore Store => new(_connection);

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
        // _database is generated above and always starts with NovaCdrTest_.
        await using var command = new SqlCommand(
            $"IF DB_ID(N'{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END",
            connection);
        await command.ExecuteNonQueryAsync();
    }

    private static CdrRecord Row(string id, string calling = "301", string original = "302", string? final = null,
        string redirect = "", DateTime? at = null, bool connected = true, int seconds = 30, string device = "PhoneA")
    {
        var start = at ?? Day.AddHours(8);
        return new CdrRecord("C1", id, 1, 1, start, connected ? start : null, start.AddSeconds(seconds), seconds,
            calling, original, final ?? original, redirect, "", "", device, "PhoneB", 0, 16, 0, "");
    }

    private static CallQuery Query(string[]? numbers = null, string[]? others = null, Direction? direction = null,
        bool? answered = null, int? min = null, int? max = null, bool system = false, int page = 1, int size = 100) =>
        new(Day, Day.AddDays(1), numbers ?? Array.Empty<string>(), others ?? Array.Empty<string>(),
            direction, answered, min, max, system, page, size);

    private Task Save(params CdrRecord[] rows) => Store.ImportAsync("t.txt", rows, CancellationToken.None);

    private Task<CallPage> Search(CallQuery query, NumberingSettings? numbering = null) =>
        Store.SearchAsync(query, numbering ?? new NumberingSettings(), CancellationToken.None);

    private static string Ids(CallPage page) => string.Join(",", page.Rows.Select(r => r.Pkid).OrderBy(x => x));

    [SqlFact]
    public async Task FindsMadeReceivedAndForwarded()
    {
        await Save(Row("a", calling: "400"), Row("b", original: "400"), Row("c", original: "302", final: "400"),
            Row("d", redirect: "400"), Row("e"));

        Assert.Equal("a,b,c,d", Ids(await Search(Query(new[] { "400" }))));
    }

    [SqlFact]
    public async Task BlankAndNullNumbersAreIgnored()
    {
        await Save(Row("a", calling: "400"), Row("b"));

        Assert.Equal("a", Ids(await Search(Query(new[] { "400", "", "  ", null! }))));
        Assert.Equal("a,b", Ids(await Search(Query(new[] { "", null! }))));
    }

    [SqlFact]
    public async Task OtherNumberNarrowsTheResult()
    {
        await Save(Row("a", calling: "400", original: "500"), Row("b", calling: "400", original: "600"));

        Assert.Equal("a", Ids(await Search(Query(new[] { "400" }, new[] { "500" }))));
    }

    [SqlFact]
    public async Task RangeEndIsExclusive()
    {
        await Save(Row("first", at: Day), Row("end", at: Day.AddDays(1)), Row("before", at: Day.AddSeconds(-1)));

        var page = await Search(Query());
        Assert.Equal("first", Ids(page));
        Assert.Equal(DateTimeKind.Utc, page.Rows[0].OriginationUtc.Kind);
    }

    [SqlFact]
    public async Task UnansweredMeansNoConnectTime()
    {
        await Save(Row("missed", connected: false, seconds: 0), Row("short", seconds: 0));

        Assert.Equal("missed", Ids(await Search(Query(answered: false))));
        Assert.Equal("short", Ids(await Search(Query(answered: true))));
    }

    [SqlFact]
    public async Task DurationLimitsAreInclusive()
    {
        await Save(Row("a", seconds: 9), Row("b", seconds: 10), Row("c", seconds: 20), Row("d", seconds: 21));

        Assert.Equal("b,c", Ids(await Search(Query(min: 10, max: 20))));
    }

    [SqlFact]
    public async Task SystemAttemptsHiddenByDefault()
    {
        var settings = new NumberingSettings { SystemNumbers = new() { "990" }, SystemDevicePatterns = new() { "voice_*" } };
        await Save(Row("number", calling: "990", connected: false, seconds: 0),
            Row("device", device: "Voice_1", seconds: 0),
            Row("talked", calling: "990"),
            Row("notWildcard", device: "VoiceX1", seconds: 0),
            Row("staff", connected: false, seconds: 0));

        Assert.Equal("notWildcard,staff,talked", Ids(await Search(Query(), settings)));
        Assert.Equal(5, (await Search(Query(system: true), settings)).Total);
    }

    [SqlFact]
    public async Task DirectionAgreesWithClassifier()
    {
        var rows = new[]
        {
            Row("internal", "301", "302"), Row("outgoing", "301", "09120000000"), Row("incoming", "09120000000", "301"),
            Row("other", "09120000000", "09130000000"), Row("empty", "", "301"), Row("plus", "301", "+123"),
            Row("conference", "301", "b001"), Row("persian", "۳۰۱", "302"), Row("space", "12345 ", "302")
        };
        await Save(rows);
        var classifier = new CallClassifier(new NumberingSettings());

        foreach (var direction in Enum.GetValues<Direction>())
        {
            var expected = string.Join(",", rows.Where(r => classifier.GetDirection(r.Calling, r.FinalCalled) == direction)
                .Select(r => r.Pkid).OrderBy(x => x));
            Assert.Equal(expected, Ids(await Search(Query(direction: direction))));
        }
    }

    [SqlFact]
    public async Task DirectionFilterAppliesBeforePaging()
    {
        await Save(Row("a", "301", "09120000000"), Row("b", "301", "09120000000"), Row("c", "301", "09120000000"), Row("d"));

        var page = await Search(Query(direction: Direction.Outgoing, size: 2, page: 2));
        Assert.Equal(3, page.Total);
        Assert.Single(page.Rows);
    }

    [SqlFact]
    public async Task NumberWithQuoteCharacter_IsTreatedAsText()
    {
        await Save(Row("a"));

        Assert.Equal(0, (await Search(Query(new[] { "301' OR '1'='1" }))).Total);
        Assert.Equal(0, (await Search(Query(new[] { new string('3', 100) }))).Total);
    }

    [SqlFact]
    public async Task PageSizeCappedAt500()
    {
        await Save(Enumerable.Range(0, 501).Select(i => Row("r" + i)).ToArray());

        var page = await Search(Query(size: 100000));
        Assert.Equal(501, page.Total);
        Assert.Equal(500, page.Rows.Count);
    }
}
