using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Tests;

/// <summary>
/// Runs the real CDR store code as a throwaway SQL login that has only the rights in
/// docs/sql/cdr-permissions.sql. The script is read from the repo so the tests cannot drift from it.
/// Passwords are random, kept in memory only and never logged.
/// </summary>
public sealed class RestrictedLoginTests : IAsyncLifetime
{
    private const string Placeholder = @"DOMAIN\CdrServiceAccount";
    private static readonly DateTime Day = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private string? _server;
    private string _database = "";
    private string _otherDatabase = "";
    private string _deniedDatabase = "";
    private string _login = "";
    private string _password = "";
    private string _ownerConnection = "";
    private string _ownerMasterConnection = "";
    private string _restrictedConnection = "";
    private string _restrictedMasterConnection = "";
    private bool _initialized;

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        var suffix = Guid.NewGuid().ToString("N")[..12];
        _database = "NovaCdrTest_" + Guid.NewGuid().ToString("N");
        _login = "NovaTestCdr_" + suffix;
        _password = NewPassword();

        _ownerConnection = new SqlConnectionStringBuilder(_server) { InitialCatalog = _database }.ConnectionString;
        _ownerMasterConnection = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;

        // One-time admin preparation: create the existing database and its guarded schema.
        await new CdrStore(_ownerConnection).EnsureSchemaAsync(CancellationToken.None);

        await using (var master = new SqlConnection(_ownerMasterConnection))
        {
            await master.OpenAsync();
            await ExecAsync(
                master,
                $"CREATE LOGIN [{_login}] WITH PASSWORD = N'{_password}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;");
        }

        await using (var connection = new SqlConnection(_ownerConnection))
        {
            await connection.OpenAsync();
            var script = await File.ReadAllTextAsync(FindScript("cdr-permissions.sql"));
            var grants = script.Replace(Placeholder, _login, StringComparison.Ordinal);
            await ExecAsync(connection, grants);
            // Run again to prove the script is safe to run repeatedly.
            await ExecAsync(connection, grants);
        }

        _restrictedConnection = BuildLoginConnection(_server, _database, _login, _password);
        _restrictedMasterConnection = BuildLoginConnection(_server, "master", _login, _password);
        _initialized = true;
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(_ownerMasterConnection);
        await master.OpenAsync();

        await DropDatabaseIfExistsAsync(master, _otherDatabase);
        await DropDatabaseIfExistsAsync(master, _deniedDatabase);
        await DropDatabaseIfExistsAsync(master, _database);

        if (!string.IsNullOrEmpty(_login))
        {
            await ExecAsync(
                master,
                $"IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{_login}') DROP LOGIN [{_login}];");
        }
    }

    [SqlFact]
    public async Task CdrLogin_EnsureSchemaOnExistingDatabaseAndImport_Succeeds()
    {
        Assert.True(_initialized);
        var store = new CdrStore(_restrictedConnection);

        await store.EnsureSchemaAsync(CancellationToken.None);
        var result = await store.ImportAsync("sample.txt", new[] { Record("a"), Record("b") }, CancellationToken.None);

        Assert.Equal(new ImportResult(2, 0), result);
        Assert.Equal(2, Convert.ToInt32(await ScalarAsync(_ownerConnection, "SELECT COUNT(*) FROM dbo.[Call];")));
        Assert.Equal(2, Convert.ToInt32(await ScalarAsync(_ownerConnection, "SELECT Inserted FROM dbo.ImportFile;")));
    }

    [SqlFact]
    public async Task CdrLogin_ImportDuplicatePath_Succeeds()
    {
        Assert.True(_initialized);
        var store = new CdrStore(_restrictedConnection);

        Assert.Equal(
            new ImportResult(2, 0),
            await store.ImportAsync("first.txt", new[] { Record("a"), Record("b") }, CancellationToken.None));
        Assert.Equal(
            new ImportResult(1, 2),
            await store.ImportAsync("second.txt", new[] { Record("a"), Record("b"), Record("c") }, CancellationToken.None));
        Assert.Equal(
            new ImportResult(1, 1),
            await store.ImportAsync("third.txt", new[] { Record("d"), Record("d") }, CancellationToken.None));

        Assert.Equal(4, Convert.ToInt32(await ScalarAsync(_ownerConnection, "SELECT COUNT(*) FROM dbo.[Call];")));
        Assert.Equal(3, Convert.ToInt32(await ScalarAsync(_ownerConnection, "SELECT COUNT(*) FROM dbo.ImportFile;")));
    }

    [SqlFact]
    public async Task CdrLogin_SearchCountAndStream_Succeeds()
    {
        Assert.True(_initialized);
        await new CdrStore(_ownerConnection).ImportAsync(
            "seed.txt",
            new[]
            {
                Record("a", calling: "1001", final: "1002"),
                Record("b", calling: "1001", final: "1002"),
                Record("c", calling: "2001", final: "2002")
            },
            CancellationToken.None);

        var store = new CdrStore(_restrictedConnection);
        var numbering = new NumberingSettings();
        var query = new CallQuery(
            Day, Day.AddDays(1), new[] { "1001" }, Array.Empty<string>(),
            null, null, null, null, false, 1, 100);

        var page = await store.SearchAsync(query, numbering, CancellationToken.None);
        Assert.Equal(2, page.Total);
        Assert.Equal(new[] { "a", "b" }, page.Rows.Select(r => r.Pkid).OrderBy(x => x).ToArray());
        Assert.Equal(2, await store.CountAsync(query, numbering, CancellationToken.None));

        var streamed = new List<CdrRecord>();
        await foreach (var row in store.StreamAsync(query, numbering, CancellationToken.None))
        {
            streamed.Add(row);
        }

        Assert.Equal(new[] { "a", "b" }, streamed.Select(r => r.Pkid).OrderBy(x => x).ToArray());
    }

    [SqlFact]
    public async Task CdrLogin_ExtensionStoreCrud_Succeeds()
    {
        Assert.True(_initialized);
        var store = new ExtensionStore(_restrictedConnection);

        Assert.Equal(1, await store.UpsertAsync(new[] { E("1001", "Test Person", "Sales") }, CancellationToken.None));
        Assert.Equal(1, await store.UpsertAsync(new[] { E("1001", "Updated Person", "Support") }, CancellationToken.None));
        Assert.Equal(1, await store.UpsertAsync(new[] { E("1002", "Other Person", "Sales") }, CancellationToken.None));

        var one = (await store.GetAsync(new[] { "1001" }, CancellationToken.None))["1001"];
        Assert.Equal("Updated Person", one.Name);
        Assert.Equal("Support", one.Department);

        var list = await store.ListAsync(new ExtensionFilter(null, null, null, 1, 100), CancellationToken.None);
        Assert.Equal(2, list.Total);

        Assert.Equal(
            new[] { "1001" },
            (await store.FindDnsAsync("Updated", null, 10, CancellationToken.None)).ToArray());
        var departments = await store.DepartmentsAsync(CancellationToken.None);
        Assert.Contains("Sales", departments);
        Assert.Contains("Support", departments);

        Assert.True(await store.DeleteAsync("1002", CancellationToken.None));
        Assert.False(await store.DeleteAsync("1002", CancellationToken.None));
        Assert.Equal(1, (await store.ListAsync(new ExtensionFilter(null, null, null, 1, 100), CancellationToken.None)).Total);
    }

    [SqlFact]
    public async Task CdrLogin_RankStore_Succeeds()
    {
        Assert.True(_initialized);
        await new CdrStore(_ownerConnection).ImportAsync(
            "rank.txt", new[] { Record("a", calling: "1001", final: "1002") }, CancellationToken.None);
        await new ExtensionStore(_ownerConnection).UpsertAsync(
            new[]
            {
                new Extension("1001", "Test Caller", "Sales", "person", "", "", ExtensionSource.Manual),
                new Extension("1002", "Test Called", "Support", "person", "", "", ExtensionSource.Manual)
            },
            CancellationToken.None);

        var ranks = new RankStore(_restrictedConnection);
        var numbering = new NumberingSettings();

        var person = await ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "person"),
            numbering, CancellationToken.None);
        var personRow = Assert.Single(person.Rows);
        Assert.Equal("Test Caller", personRow.Key);
        Assert.Equal("Test Caller", personRow.Name);
        Assert.Equal("Sales", personRow.Department);
        Assert.Equal(1, personRow.Calls);

        var department = await ranks.GetRankingsAsync(
            new RankQuery(Day, Day.AddDays(1), By: "callers", Metric: "calls", Top: 20, Group: "department"),
            numbering, CancellationToken.None);
        var departmentRow = Assert.Single(department.Rows);
        Assert.Equal("Sales", departmentRow.Key);
        Assert.Equal(1, departmentRow.Calls);

        var longest = await ranks.GetLongestAsync(
            new RankQuery(Day, Day.AddDays(1), By: "longest", Top: 20),
            numbering, CancellationToken.None);
        var longestRow = Assert.Single(longest.Rows);
        Assert.Equal("Test Caller", longestRow.CallingName);
        Assert.Equal("Test Called", longestRow.CalledName);
    }

    [SqlFact]
    public async Task CdrLogin_NegativeRights_AreDenied()
    {
        Assert.True(_initialized);
        await new CdrStore(_ownerConnection).ImportAsync(
            "seed.txt", new[] { Record("a") }, CancellationToken.None);

        await AssertPermissionDenied(_restrictedConnection, "CREATE TABLE dbo.CdrShouldNotExist (Id int);");
        await AssertPermissionDenied(_restrictedConnection, "ALTER TABLE dbo.[Call] ADD ExtraColumn int NULL;");
        await AssertPermissionDenied(_restrictedConnection, "DROP TABLE dbo.Extension;");
        await AssertPermissionDenied(_restrictedConnection, "UPDATE dbo.[Call] SET DurationSeconds = 1;");
        await AssertPermissionDenied(_restrictedConnection, "DELETE FROM dbo.[Call];");
        await AssertPermissionDenied(_restrictedConnection, "DELETE FROM dbo.ImportFile;");

        _deniedDatabase = "NovaCdrDenied_" + Guid.NewGuid().ToString("N")[..12];
        await AssertPermissionDenied(_restrictedMasterConnection, $"CREATE DATABASE [{_deniedDatabase}];");

        foreach (var role in new[] { "db_owner", "db_datareader", "db_datawriter", "db_ddladmin", "db_securityadmin" })
        {
            await AssertPermissionDenied(_restrictedConnection, $"ALTER ROLE [{role}] ADD MEMBER [{_login}];");
        }
        await AssertPermissionDenied(_restrictedMasterConnection, $"ALTER SERVER ROLE [sysadmin] ADD MEMBER [{_login}];");

        // A second throwaway database with a NovaIVR-like object must stay closed to this login.
        _otherDatabase = "NovaIvrLikeCdr_" + Guid.NewGuid().ToString("N")[..12];
        await ExecNonQueryAsync(_ownerMasterConnection, $"CREATE DATABASE [{_otherDatabase}];");
        var otherOwner = new SqlConnectionStringBuilder(_server!) { InitialCatalog = _otherDatabase }.ConnectionString;
        await using (var connection = new SqlConnection(otherOwner))
        {
            await connection.OpenAsync();
            await ExecAsync(connection, "CREATE TABLE dbo.Workflow (Id int PRIMARY KEY, Name nvarchar(64) NOT NULL);");
            await ExecAsync(connection, "INSERT INTO dbo.Workflow (Id, Name) VALUES (1, N'Restricted');");
        }

        var otherRestricted = BuildLoginConnection(_server!, _otherDatabase, _login, _password);
        await AssertOtherDatabaseDenied(otherRestricted, "SELECT COUNT(*) FROM dbo.Workflow;");
        await AssertOtherDatabaseDenied(otherRestricted, "INSERT INTO dbo.Workflow (Id, Name) VALUES (2, N'Blocked');");

        Assert.Equal(1, Convert.ToInt32(await ScalarAsync(_ownerConnection, "SELECT COUNT(*) FROM dbo.[Call];")));
    }

    private static CdrRecord Record(
        string pkid, string calling = "1001", string final = "1002", int seconds = 30,
        bool connected = true, string cluster = "C1", int cm = 1, long callId = 7, DateTime? at = null)
    {
        var start = at ?? Day.AddHours(8);
        return new CdrRecord(
            cluster, pkid, cm, callId, start, connected ? start : null, start.AddSeconds(seconds), seconds,
            calling, final, final, "", "user-a", "user-b", "PhoneA", "PhoneB", 0, 16, 0, "");
    }

    private static Extension E(string dn, string name, string department) =>
        new(dn, name, department, "person", "", "", ExtensionSource.Manual);

    private static string BuildLoginConnection(string server, string database, string login, string password) =>
        new SqlConnectionStringBuilder(server)
        {
            InitialCatalog = database,
            IntegratedSecurity = false,
            UserID = login,
            Password = password,
            // Tests only: LocalDB uses a self-signed certificate. Production docs require
            // TrustServerCertificate=false and a trusted SQL Server certificate.
            TrustServerCertificate = true,
        }.ConnectionString;

    private static async Task AssertPermissionDenied(string connectionString, string sql)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => ExecNonQueryAsync(connectionString, sql));
        Assert.Contains("permission", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertOtherDatabaseDenied(string connectionString, string sql)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => ExecNonQueryAsync(connectionString, sql));
        Assert.True(
            error.Message.Contains("permission", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("Cannot open database", StringComparison.OrdinalIgnoreCase)
            || error.Message.Contains("login failed", StringComparison.OrdinalIgnoreCase),
            $"Unexpected SQL error {error.Number}: {error.Message}");
    }

    private static async Task DropDatabaseIfExistsAsync(SqlConnection master, string database)
    {
        if (string.IsNullOrEmpty(database))
        {
            return;
        }

        await ExecAsync(
            master,
            $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END");
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecNonQueryAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await ExecAsync(connection, sql);
    }

    private static async Task ExecAsync(SqlConnection connection, string sql)
    {
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string NewPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#%^*_-";
        var buffer = new char[24];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        }

        return new string(buffer);
    }

    private static string FindScript(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "docs", "sql", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"docs/sql/{name} was not found above the test output folder.");
    }
}
