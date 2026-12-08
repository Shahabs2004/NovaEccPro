using Microsoft.Data.SqlClient;
using NovaCdr.Core.Data;

namespace NovaCdr.Tests;

public sealed class ExtensionStoreTests : IAsyncLifetime
{
    private readonly string _database = "NovaCdrTest_" + Guid.NewGuid().ToString("N");
    private string? _server;
    private string _connection = string.Empty;

    private ExtensionStore Store => new(_connection);

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server)) return;

        _connection = new SqlConnectionStringBuilder(_server) { InitialCatalog = _database }.ConnectionString;
        await new CdrStore(_connection).EnsureSchemaAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server)) return;

        SqlConnection.ClearAllPools();
        var master = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;
        // _database is generated above and always starts with NovaCdrTest_.
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            $"IF DB_ID(N'{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END",
            connection);
        await command.ExecuteNonQueryAsync();
    }

    private static Extension E(string dn, string name = "", string department = "", string kind = "person",
        string label = "", string destination = "", ExtensionSource source = ExtensionSource.Manual) =>
        new(dn, name, department, kind, label, destination, source);

    private Task<int> Save(params Extension[] rows) => Store.UpsertAsync(rows, CancellationToken.None);

    private async Task<Extension?> One(string dn) =>
        (await Store.GetAsync(new[] { dn }, CancellationToken.None)).GetValueOrDefault(dn);

    [SqlFact]
    public async Task UpsertInsertsAndUpdates()
    {
        Assert.Equal(1, await Save(E("301", "Test Person")));
        Assert.Equal(1, await Save(E("301", "Renamed Person", "Sales")));

        var row = await One("301");
        Assert.Equal("Renamed Person", row!.Name);
        Assert.Equal("Sales", row.Department);
        Assert.Equal(1, (await Store.ListAsync(new ExtensionFilter(null, null, null, 1, 100), CancellationToken.None)).Total);
    }

    [SqlFact]
    public async Task LowerRankNeverOverwrites()
    {
        await Save(E("301", "Kept"));

        Assert.Equal(0, await Save(E("301", "From csv", source: ExtensionSource.Csv)));
        Assert.Equal(0, await Save(E("301", "From axl", source: ExtensionSource.Axl)));
        Assert.Equal("Kept", (await One("301"))!.Name);

        Assert.Equal(1, await Save(E("301", "Manual again")));
        Assert.Equal("Manual again", (await One("301"))!.Name);
    }

    [SqlFact]
    public async Task HigherRankReplacesLower()
    {
        await Save(E("301", "From axl", source: ExtensionSource.Axl));

        await Save(E("301", "From csv", source: ExtensionSource.Csv));

        var row = await One("301");
        Assert.Equal("From csv", row!.Name);
        Assert.Equal(ExtensionSource.Csv, row.Source);
    }

    [SqlFact]
    public async Task EqualRankReplaces()
    {
        await Save(E("301", "First", source: ExtensionSource.Csv));

        await Save(E("301", "Second", source: ExtensionSource.Csv));

        Assert.Equal("Second", (await One("301"))!.Name);
    }

    [SqlFact]
    public async Task LaterRowOfTheSameBatchWins()
    {
        await Save(E("301", "First"), E("301", "Second"));

        Assert.Equal("Second", (await One("301"))!.Name);
    }

    [SqlFact]
    public async Task ValuesAreTrimmedAndKindIsNormalised()
    {
        await Save(E("  301 ", "  Test Person ", kind: " Person "), E("302", kind: ""));

        Assert.Equal("Test Person", (await One("301"))!.Name);
        Assert.Equal("person", (await One("301"))!.Kind);
        Assert.Equal("other", (await One("302"))!.Kind);
    }

    [SqlFact]
    public async Task PersianTextRoundTrips()
    {
        await Save(E("301", "کاربر آزمایشی", "فروش"));

        var row = await One("301");
        Assert.Equal("کاربر آزمایشی", row!.Name);
        Assert.Equal("فروش", row.Department);
    }

    [SqlFact]
    public async Task GetChunksLargeRequests()
    {
        var rows = Enumerable.Range(1000, 1200).Select(i => E(i.ToString(), "Person " + i)).ToArray();
        await Save(rows);

        var found = await Store.GetAsync(rows.Select(r => r.Dn).ToList(), CancellationToken.None);

        Assert.Equal(1200, found.Count);
        Assert.Equal("Person 2199", found["2199"].Name);
    }

    [SqlFact]
    public async Task GetLeavesOutUnknownNumbersAndIgnoresCase()
    {
        await Save(E("b100", "Conference"));

        var found = await Store.GetAsync(new[] { "B100", "999", "", "999" }, CancellationToken.None);

        Assert.Equal(1, found.Count);
        Assert.Equal("Conference", found["B100"].Name);
    }

    [SqlFact]
    public async Task GetOfNothingReturnsNothing() =>
        Assert.Empty(await Store.GetAsync(Array.Empty<string>(), CancellationToken.None));

    [SqlFact]
    public async Task FindByNameAndDepartment()
    {
        await Save(E("301", "Test Person", "Sales"), E("302", "Other Person", "Support"), E("303", "Somebody", "Sales"),
            E("304", "100% Real_Name", "Support"));

        Assert.Equal(new[] { "301", "302" }, (await Find("per", null)).ToArray());
        Assert.Equal(new[] { "301", "303" }, (await Find(null, "sales")).ToArray());
        Assert.Equal(new[] { "301" }, (await Find("person", "Sales")).ToArray());
        Assert.Empty(await Find("nobody", null));
        Assert.Empty(await Find("person", "Nowhere"));
        Assert.Equal(new[] { "304" }, (await Find("100%", null)).ToArray());   // % and _ are not wildcards
        Assert.Equal(new[] { "304" }, (await Find("_", null)).ToArray());
        Assert.Equal(new[] { "304" }, (await Find("%", null)).ToArray());
        Assert.Equal(1, (await Store.FindDnsAsync("per", null, 1, CancellationToken.None)).Count);
    }

    private Task<IReadOnlyList<string>> Find(string? name, string? department) =>
        Store.FindDnsAsync(name, department, 100, CancellationToken.None);

    [SqlFact]
    public async Task FindNeedsAtLeastOneCondition() =>
        await Assert.ThrowsAsync<ArgumentException>(() => Store.FindDnsAsync(" ", null, 10, CancellationToken.None));

    [SqlFact]
    public async Task ListFiltersAndPages()
    {
        await Save(E("301", "Test Person", "Sales"), E("302", "Other Person", "Support", label: "Front desk"),
            E("303", kind: "shortcut", destination: "09120000000"));

        var all = await Store.ListAsync(new ExtensionFilter(null, null, null, 1, 100), CancellationToken.None);
        Assert.Equal(3, all.Total);
        Assert.Equal(new[] { "301", "302", "303" }, all.Rows.Select(r => r.Dn).ToArray());

        var page2 = await Store.ListAsync(new ExtensionFilter(null, null, null, 2, 2), CancellationToken.None);
        Assert.Equal(3, page2.Total);
        Assert.Equal(new[] { "303" }, page2.Rows.Select(r => r.Dn).ToArray());

        Assert.Equal(new[] { "302" }, (await Store.ListAsync(new ExtensionFilter("front", null, null, 1, 10), CancellationToken.None))
            .Rows.Select(r => r.Dn).ToArray());
        Assert.Equal(new[] { "303" }, (await Store.ListAsync(new ExtensionFilter(null, null, "Shortcut", 1, 10), CancellationToken.None))
            .Rows.Select(r => r.Dn).ToArray());
        Assert.Equal(new[] { "301" }, (await Store.ListAsync(new ExtensionFilter("301", "sales", null, 1, 10), CancellationToken.None))
            .Rows.Select(r => r.Dn).ToArray());
    }

    [SqlFact]
    public async Task ListSurvivesOddFilterTextAndPageNumbers()
    {
        await Save(E("301", "x'; DROP TABLE dbo.Extension;--"));

        var result = await Store.ListAsync(new ExtensionFilter("'; DROP", null, null, -5, 100000), CancellationToken.None);

        Assert.Equal(1, result.Total);
        Assert.Equal(1, (await Store.ListAsync(new ExtensionFilter(null, null, null, 1, 10), CancellationToken.None)).Total);
    }

    [SqlFact]
    public async Task DeleteRemovesRow()
    {
        await Save(E("301", "Test Person"));

        Assert.True(await Store.DeleteAsync("301", CancellationToken.None));
        Assert.False(await Store.DeleteAsync("301", CancellationToken.None));
        Assert.Null(await One("301"));
    }

    [SqlFact]
    public async Task DepartmentsAreDistinctAndSorted()
    {
        await Save(E("301", department: "Support"), E("302", department: "Sales"), E("303", department: "sales"),
            E("304", department: ""));

        var departments = await Store.DepartmentsAsync(CancellationToken.None);

        Assert.Equal(2, departments.Count);
        Assert.Equal("Sales", departments[0], ignoreCase: true);
        Assert.Equal("Support", departments[1]);
    }

    [SqlFact]
    public async Task InvalidRowsThrowAndStoreNothing()
    {
        var good = E("301", "Good");

        foreach (var bad in new[]
                 {
                     E("302", new string('x', 201)), E(new string('9', 65)), E(" "), E("303", kind: "robot"),
                     E("304", department: new string('d', 101)), E("305", destination: new string('1', 65)),
                     E("306", label: new string('l', 201))
                 })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Save(good, bad));
        }

        Assert.Null(await One("301"));
    }

    [SqlFact]
    public async Task ArabicAndPersianLettersFindEachOther()
    {
        // Stored with Arabic kaf and yeh, searched with the Persian forms, and the other way round.
        await Save(E("301", "\u0643\u0631\u064A\u0645\u064A", "\u0641\u0631\u0648\u0634"));
        await Save(E("302", "\u06A9\u0627\u0631\u0628\u0631", "\u067E\u0634\u062A\u06CC\u0628\u0627\u0646\u06CC"));

        Assert.Equal("\u06A9\u0631\u06CC\u0645\u06CC", (await One("301"))!.Name);   // stored in Persian forms
        Assert.Equal(new[] { "301" }, (await Find("\u06A9\u0631\u06CC\u0645\u06CC", null)).ToArray());
        Assert.Equal(new[] { "301" }, (await Find("\u0643\u0631\u064A\u0645\u064A", null)).ToArray());
        Assert.Equal(new[] { "302" }, (await Find("\u0643\u0627\u0631", null)).ToArray());
        Assert.Equal(new[] { "302" }, (await Find(null, "\u067E\u0634\u062A\u064A\u0628\u0627\u0646\u064A")).ToArray());
        Assert.Equal(1, (await Store.ListAsync(new ExtensionFilter("\u0643\u0631\u064A\u0645", null, null, 1, 10), CancellationToken.None)).Total);
    }

    [SqlFact]
    public async Task OverlappingBatchesAllSucceed()
    {
        var pool = Enumerable.Range(1000, 200).Select(i => E(i.ToString(), "Person " + i)).ToList();
        var random = new Random(7);

        var batches = Enumerable.Range(0, 20).Select(batch =>
            (IReadOnlyList<Extension>)pool.OrderBy(item => random.Next()).Take(150).ToList()).ToList();

        // Every call must succeed: rows are written in one order and a deadlock victim retries.
        await Task.WhenAll(batches.Select(b => Store.UpsertAsync(b, CancellationToken.None)));

        Assert.Equal(200, (await Store.ListAsync(new ExtensionFilter(null, null, null, 1, 1), CancellationToken.None)).Total);
    }
}
