using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Tests;

public sealed class CallStreamTests : IAsyncLifetime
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
        DateTime? at = null, bool connected = true, int seconds = 30)
    {
        var start = at ?? Day.AddHours(8);
        return new CdrRecord("C1", id, 1, 1, start, connected ? start : null, start.AddSeconds(seconds), seconds,
            calling, original, final ?? original, "", "", "", "PhoneA", "PhoneB", 0, 16, 0, "");
    }

    private static CallQuery Query(string[]? numbers = null, Direction? direction = null, bool? answered = null,
        int page = 1, int size = 500) =>
        new(Day, Day.AddDays(1), numbers ?? Array.Empty<string>(), Array.Empty<string>(),
            direction, answered, null, null, false, page, size);

    private Task Save(params CdrRecord[] rows) => Store.ImportAsync("t.txt", rows, CancellationToken.None);

    private async Task<List<CdrRecord>> StreamAsync(CallQuery query)
    {
        var rows = new List<CdrRecord>();
        await foreach (var row in Store.StreamAsync(query, new NumberingSettings(), CancellationToken.None))
            rows.Add(row);
        return rows;
    }

    [SqlFact]
    public async Task StreamedRowsAreTheSearchRowsInTheSameOrder()
    {
        await Save(Enumerable.Range(0, 620).Select(i => Row(
            "r" + i.ToString("000"),
            calling: i % 3 == 0 ? "09120000000" : "301",
            original: i % 5 == 0 ? "400" : "302",
            connected: i % 7 != 0,
            seconds: i % 60,
            at: Day.AddMinutes(i))).ToArray());

        foreach (var query in new[]
                 {
                     Query(),
                     Query(numbers: new[] { "301" }),
                     Query(numbers: new[] { "400" }),
                     Query(direction: Direction.Outgoing),
                     Query(answered: false)
                 })
        {
            var first = await Store.SearchAsync(query with { Page = 1 }, new NumberingSettings(), CancellationToken.None);
            var second = await Store.SearchAsync(query with { Page = 2 }, new NumberingSettings(), CancellationToken.None);
            var expected = first.Rows.Concat(second.Rows).Select(r => r.Pkid).ToList();

            var streamed = await StreamAsync(query);

            Assert.Equal(first.Total, streamed.Count);
            Assert.Equal(expected, streamed.Select(r => r.Pkid).ToList());
        }
    }

    [SqlFact]
    public async Task StreamedRecordsCarryTheSameValuesAsSearch()
    {
        await Save(Row("a", at: Day.AddHours(9), seconds: 1234));

        var searched = (await Store.SearchAsync(Query(), new NumberingSettings(), CancellationToken.None)).Rows.Single();
        var streamed = (await StreamAsync(Query())).Single();

        Assert.Equal(searched, streamed);
    }

    [SqlFact]
    public async Task StreamingStopsWhenTheCallerCancels()
    {
        await Save(Enumerable.Range(0, 3000).Select(i => Row("r" + i.ToString("0000"), at: Day.AddSeconds(i))).ToArray());
        using var cts = new CancellationTokenSource();
        var pulled = 0;

        var error = await Record.ExceptionAsync(async () =>
        {
            await foreach (var _ in Store.StreamAsync(Query(), new NumberingSettings(), cts.Token))
            {
                pulled++;
                if (pulled == 20) cts.Cancel();
            }
        }).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotNull(error);
        Assert.True(error is OperationCanceledException or SqlException, error!.GetType().Name + ": " + error.Message);
        Assert.True(pulled < 3000, $"pulled {pulled} rows");
    }
}
