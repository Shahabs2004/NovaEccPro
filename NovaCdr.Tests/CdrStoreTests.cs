using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;

namespace NovaCdr.Tests;

public sealed class CdrStoreTests : IAsyncLifetime
{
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
        // _database is generated above and always starts with NovaCdrTest_.
        await ExecuteAsync(master,
            $"IF DB_ID(N'{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END");
    }

    private static CdrRecord Record(string pkid, string calling = "301", bool connected = true)
    {
        var at = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        return new CdrRecord("C1", pkid, 1, 1, at, connected ? at : null, at.AddSeconds(30), connected ? 30 : 0,
            calling, "302", "302", "", "user-a", "کاربر", "PhoneA", "PhoneB", 0, 16, 0, "");
    }

    private Task<ImportResult> Import(params CdrRecord[] records) =>
        Store.ImportAsync("sample.txt", records, CancellationToken.None);

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static Task ExecuteAsync(string connectionString, string sql) => ScalarAsync(connectionString, sql);

    private async Task<int> Count(string table) =>
        (int)(await ScalarAsync(_connection, $"SELECT COUNT(*) FROM {table}"))!;

    [SqlFact]
    public async Task ImportsRows()
    {
        Assert.Equal(new ImportResult(3, 0), await Import(Record("a"), Record("b"), Record("c", connected: false)));
        Assert.Equal(3, await Count("dbo.[Call]"));
        Assert.Equal(1, await Count("dbo.[Call] WHERE ConnectUtc IS NULL"));
        Assert.Equal(3, await Count("dbo.[Call] WHERE CalledUser = N'کاربر'"));
    }

    [SqlFact]
    public async Task SameFileTwice_AddsNothing()
    {
        await Import(Record("a"), Record("b"), Record("c"));
        Assert.Equal(new ImportResult(0, 3), await Import(Record("a"), Record("b"), Record("c")));
        Assert.Equal(3, await Count("dbo.[Call]"));
    }

    [SqlFact]
    public async Task DuplicateInsideOneFile_CountedOnce()
    {
        Assert.Equal(new ImportResult(1, 1), await Import(Record("a"), Record("a")));
        Assert.Equal(1, await Count("dbo.[Call]"));
    }

    [SqlFact]
    public async Task OverLongField_ThrowsAndStoresNothing()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(Record("a"), Record("b", new string('9', 65))));
        Assert.Equal(0, await Count("dbo.[Call]"));
        Assert.Equal(0, await Count("dbo.ImportFile"));
    }

    [SqlFact]
    public async Task FailureRollsBack()
    {
        await ExecuteAsync(_connection, "CREATE TRIGGER dbo.FailCall ON dbo.[Call] AFTER INSERT AS THROW 50000, 'forced', 1;");

        await Assert.ThrowsAsync<SqlException>(() => Import(Record("a"), Record("b")));

        Assert.Equal(0, await Count("dbo.[Call]"));
        Assert.Equal(0, await Count("dbo.ImportFile"));
    }

    [SqlFact]
    public async Task EmptyFile_IsRecorded()
    {
        Assert.Equal(new ImportResult(0, 0), await Import());
        Assert.Equal(1, await Count("dbo.ImportFile"));
    }

    [SqlFact]
    public async Task EnsureSchemaTwice_Succeeds()
    {
        await Store.EnsureSchemaAsync(CancellationToken.None);
        Assert.Equal(0, await Count("dbo.[Call]"));
    }
}
