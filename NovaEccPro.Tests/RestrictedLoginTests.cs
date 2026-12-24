using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Moq;
using NovaEccPro;
using NovaEccPro.Data;

namespace NovaEccPro.Tests;

/// <summary>
/// Runs the real ECC database code as a throwaway SQL login that has only the rights in
/// docs/sql/ecc-permissions.sql. The script is read from the repo so the tests cannot drift from it.
/// Passwords are random, kept in memory only and never logged.
/// </summary>
public sealed class RestrictedLoginTests : IAsyncLifetime
{
    private const string Placeholder = @"DOMAIN\EccServiceAccount";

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
    private SqlSettings _restrictedSql = null!;
    private Database _db = null!;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        var suffix = Guid.NewGuid().ToString("N")[..12];
        _database = "NovaEccTest_" + suffix;
        _login = "NovaTestEcc_" + suffix;
        _password = NewPassword();

        _ownerConnection = new SqlConnectionStringBuilder(_server) { InitialCatalog = _database }.ConnectionString;
        _ownerMasterConnection = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;

        // One-time admin preparation: create the existing database and its guarded schema.
        var ownerSettings = new AppSettings { Sql = OwnerSql(_database) };
        var owner = new Database(new SettingsStore(ownerSettings), Mock.Of<ILogger<Database>>());
        var created = await owner.EnsureCreatedAsync();
        if (!created.Ok)
        {
            throw new InvalidOperationException("Owner setup failed: " + created.Message);
        }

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
            var script = await File.ReadAllTextAsync(FindScript("ecc-permissions.sql"));
            var grants = script.Replace(Placeholder, _login, StringComparison.Ordinal);
            await ExecAsync(connection, grants);
            // Run again to prove the script is safe to run repeatedly.
            await ExecAsync(connection, grants);
        }

        _restrictedSql = RestrictedSql(_database);
        _restrictedConnection = Database.BuildConnectionString(_restrictedSql, _database);
        _restrictedMasterConnection = Database.BuildConnectionString(_restrictedSql, "master");
        _db = new Database(new SettingsStore(new AppSettings { Sql = _restrictedSql }), Mock.Of<ILogger<Database>>());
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
    public async Task EccLogin_StartupCheckAndLookup_Succeeds()
    {
        Assert.True(_initialized);

        // Seed a legacy value that normalization changes. Ensuring the value changed proves the
        // UPDATE path, because NormalizeStoredNumbersAsync hides SQL errors inside EnsureCreatedAsync.
        const string legacy = "0000000001";
        var expected = PhoneNormalizer.Normalize(legacy);
        Assert.NotEqual(legacy, expected);
        await ExecNonQueryAsync(
            _ownerConnection,
            $"INSERT INTO dbo.PhoneBook (CallerNumber, PhoneName) VALUES (N'{legacy}', N'Legacy Contact');");

        var test = await _db.TestAsync(_restrictedSql);
        Assert.True(test.Ok, test.Message);

        var ensure = await _db.EnsureCreatedAsync();
        Assert.True(ensure.Ok, ensure.Message);

        var stored = Convert.ToString(
            await ScalarAsync(_ownerConnection, "SELECT CallerNumber FROM dbo.PhoneBook WHERE PhoneName = N'Legacy Contact';"));
        Assert.Equal(expected, stored);

        var lookup = await _db.LookupAsync(legacy);
        Assert.Null(lookup.Error);
        Assert.Equal("Legacy Contact", lookup.Name);
    }

    [SqlFact]
    public async Task EccLogin_ContactCrudAndImport_Succeeds()
    {
        Assert.True(_initialized);

        var add = await _db.AddContactAsync("0000000101", "First Contact");
        Assert.True(add.Ok, add.Message);

        var page = await _db.ListContactsAsync("First Contact", 1, 25);
        Assert.Null(page.Message);
        var id = Assert.Single(page.Items).Id;

        var update = await _db.UpdateContactAsync(id, "0000000102", "Updated Contact");
        Assert.True(update.Ok, update.Message);

        var import = await _db.ImportAsync(new[]
        {
            new ContactRow("0000000102", "Imported Contact"),
            new ContactRow("0000000103", "Imported Two")
        });
        Assert.Equal(1, import.Inserted);
        Assert.Equal(1, import.Updated);

        var list = await _db.ListContactsAsync(null, 1, 25);
        Assert.Null(list.Message);
        Assert.Equal(2, list.Total);
        Assert.Contains(list.Items, c => c.PhoneName == "Imported Contact");
        Assert.Contains(list.Items, c => c.PhoneName == "Imported Two");

        var delete = await _db.DeleteContactAsync(id);
        Assert.True(delete.Ok, delete.Message);

        var after = await _db.ListContactsAsync(null, 1, 25);
        Assert.Null(after.Message);
        var remaining = Assert.Single(after.Items);
        Assert.Equal("Imported Two", remaining.PhoneName);
    }

    [SqlFact]
    public async Task EccLogin_RuleCrud_Succeeds()
    {
        Assert.True(_initialized);

        var add = await _db.AddRuleAsync(Rule("Rule One", 10));
        Assert.True(add.Ok, add.Message);

        var rules = await _db.ListRulesAsync();
        var id = Assert.Single(rules).Id;

        var update = await _db.UpdateRuleAsync(id, Rule("Rule Updated", 20));
        Assert.True(update.Ok, update.Message);

        rules = await _db.ListRulesAsync();
        var rule = Assert.Single(rules);
        Assert.Equal("Rule Updated", rule.Name);
        Assert.Equal(20, rule.Priority);

        var delete = await _db.DeleteRuleAsync(id);
        Assert.True(delete.Ok, delete.Message);
        Assert.Empty(await _db.ListRulesAsync());
    }

    [SqlFact]
    public async Task EccLogin_NegativeRights_AreDenied()
    {
        Assert.True(_initialized);

        await AssertPermissionDenied(_restrictedConnection, "CREATE TABLE dbo.EccShouldNotExist (Id int);");
        await AssertPermissionDenied(_restrictedConnection, "ALTER TABLE dbo.PhoneBook ADD ExtraColumn int NULL;");
        await AssertPermissionDenied(_restrictedConnection, "DROP TABLE dbo.PhoneBook;");

        _deniedDatabase = "NovaEccDenied_" + Guid.NewGuid().ToString("N")[..12];
        await AssertPermissionDenied(_restrictedMasterConnection, $"CREATE DATABASE [{_deniedDatabase}];");

        foreach (var role in new[] { "db_owner", "db_datareader", "db_datawriter", "db_ddladmin", "db_securityadmin" })
        {
            await AssertPermissionDenied(_restrictedConnection, $"ALTER ROLE [{role}] ADD MEMBER [{_login}];");
        }
        await AssertPermissionDenied(_restrictedMasterConnection, $"ALTER SERVER ROLE [sysadmin] ADD MEMBER [{_login}];");

        // A second throwaway database with a NovaIVR-like object must stay closed to this login.
        _otherDatabase = "NovaIvrLikeEcc_" + Guid.NewGuid().ToString("N")[..12];
        await ExecNonQueryAsync(_ownerMasterConnection, $"CREATE DATABASE [{_otherDatabase}];");
        var otherOwner = new SqlConnectionStringBuilder(_server!) { InitialCatalog = _otherDatabase }.ConnectionString;
        await using (var connection = new SqlConnection(otherOwner))
        {
            await connection.OpenAsync();
            await ExecAsync(connection, "CREATE TABLE dbo.Workflow (Id int PRIMARY KEY, Name nvarchar(64) NOT NULL);");
            await ExecAsync(connection, "INSERT INTO dbo.Workflow (Id, Name) VALUES (1, N'Restricted');");
        }

        var otherRestricted = Database.BuildConnectionString(_restrictedSql, _otherDatabase);
        await AssertOtherDatabaseDenied(otherRestricted, "SELECT COUNT(*) FROM dbo.Workflow;");
        await AssertOtherDatabaseDenied(otherRestricted, "INSERT INTO dbo.Workflow (Id, Name) VALUES (2, N'Blocked');");
    }

    private SqlSettings OwnerSql(string database)
    {
        var builder = new SqlConnectionStringBuilder(_server!) { InitialCatalog = database };
        return new SqlSettings
        {
            Server = builder.DataSource,
            Database = builder.InitialCatalog,
            IntegratedSecurity = builder.IntegratedSecurity,
            User = builder.UserID,
            Password = builder.Password,
            Encrypt = builder.Encrypt,
            TrustServerCertificate = builder.TrustServerCertificate,
            ConnectTimeoutSeconds = 15
        };
    }

    private SqlSettings RestrictedSql(string database)
    {
        var builder = new SqlConnectionStringBuilder(_server!) { InitialCatalog = database };
        return new SqlSettings
        {
            Server = builder.DataSource,
            Database = database,
            IntegratedSecurity = false,
            User = _login,
            Password = _password,
            Encrypt = builder.Encrypt,
            // Tests only: LocalDB uses a self-signed certificate. Production docs require
            // TrustServerCertificate=false and a trusted SQL Server certificate.
            TrustServerCertificate = true,
            ConnectTimeoutSeconds = 15
        };
    }

    private static CallRuleInput Rule(string name, int priority) =>
        new(name, priority, true, "caller", "prefix", "00000001", "permit", null, null, null, null, null);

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
