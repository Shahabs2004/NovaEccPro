using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using NovaIvr.Data;

namespace NovaIvr.Data.Tests;

/// <summary>
/// Runs the runtime engine flow and the admin flow as two throwaway SQL logins that have only the
/// rights in docs/sql/ivr-engine-permissions.sql. The script is read from the repo so the tests
/// cannot drift from it. Passwords are random, kept in memory only and never logged.
/// </summary>
public sealed class RestrictedLoginTests : IAsyncLifetime
{
    private const string EnginePlaceholder = @"[DOMAIN\EngineServiceAccount]";
    private const string AdminPlaceholder = @"[DOMAIN\IvrAdmin]";

    private string? _server;
    private string _database = "";
    private string _ownerConnection = "";
    private string _engineConnection = "";
    private string _adminConnection = "";
    private string _engineLogin = "";
    private string _adminLogin = "";
    private bool _initialized;

    private IvrStore EngineStore => new(_engineConnection);

    private IvrStore AdminStore => new(_adminConnection);

    public async Task InitializeAsync()
    {
        _server = Environment.GetEnvironmentVariable(SqlFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        _database = "NovaIvrTest_" + Guid.NewGuid().ToString("N");
        _ownerConnection = new SqlConnectionStringBuilder(_server) { InitialCatalog = _database }.ConnectionString;
        await IvrDatabase.MigrateAsync(_ownerConnection);

        var suffix = Guid.NewGuid().ToString("N")[..12];
        _engineLogin = "NovaTestEngine_" + suffix;
        _adminLogin = "NovaTestAdmin_" + suffix;
        var enginePassword = NewPassword();
        var adminPassword = NewPassword();

        var master = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;
        await using (var connection = new SqlConnection(master))
        {
            await connection.OpenAsync();
            await ExecAsync(
                connection,
                $"CREATE LOGIN [{_engineLogin}] WITH PASSWORD = N'{enginePassword}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;");
            await ExecAsync(
                connection,
                $"CREATE LOGIN [{_adminLogin}] WITH PASSWORD = N'{adminPassword}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;");
        }

        await using (var connection = new SqlConnection(_ownerConnection))
        {
            await connection.OpenAsync();
            await ExecAsync(connection, $"CREATE USER [{_engineLogin}] FOR LOGIN [{_engineLogin}];");
            await ExecAsync(connection, $"CREATE USER [{_adminLogin}] FOR LOGIN [{_adminLogin}];");

            var script = await File.ReadAllTextAsync(FindPermissionsScript());
            var grants = script
                .Replace(EnginePlaceholder, $"[{_engineLogin}]", StringComparison.Ordinal)
                .Replace(AdminPlaceholder, $"[{_adminLogin}]", StringComparison.Ordinal);
            await ExecAsync(connection, grants);
        }

        _engineConnection = BuildLoginConnection(_server, _database, _engineLogin, enginePassword);
        _adminConnection = BuildLoginConnection(_server, _database, _adminLogin, adminPassword);
        _initialized = true;
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_server))
        {
            return;
        }

        SqlConnection.ClearAllPools();
        var master = new SqlConnectionStringBuilder(_server) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();

        if (!string.IsNullOrEmpty(_database))
        {
            await ExecAsync(
                connection,
                $"IF DB_ID(N'{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END");
        }

        if (!string.IsNullOrEmpty(_engineLogin))
        {
            await ExecAsync(
                connection,
                $"IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{_engineLogin}') DROP LOGIN [{_engineLogin}];");
        }

        if (!string.IsNullOrEmpty(_adminLogin))
        {
            await ExecAsync(
                connection,
                $"IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{_adminLogin}') DROP LOGIN [{_adminLogin}];");
        }
    }

    [SqlFact]
    public async Task EngineLogin_RuntimeFlow_SucceedsAndStoresCallData()
    {
        Assert.True(_initialized);

        var admin = AdminStore;
        var workflowId = await admin.CreateWorkflowAsync("engine-flow");
        await admin.SaveDraftAsync(workflowId, TestFlows.Valid);
        var published = await admin.PublishAsync(workflowId);
        Assert.True(published.Succeeded);
        await admin.SetEntryPointAsync("7001", workflowId, enabled: true);
        await admin.AddBlacklistAsync("5550001", "test entry");

        var engine = EngineStore;
        Assert.True(await engine.HasExpectedSchemaAsync());

        var loaded = await engine.GetPublishedByNameAsync("engine-flow");
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.VersionNumber);
        Assert.Equal(1, await engine.GetPublishedVersionNumberAsync("engine-flow"));

        var entryPoints = await engine.ListEntryPointsAsync();
        var entry = Assert.Single(entryPoints);
        Assert.Equal("7001", entry.CalledNumber);
        Assert.True(entry.Enabled);

        Assert.True(await engine.IsBlacklistedAsync("5550001"));
        Assert.False(await engine.IsBlacklistedAsync("5550002"));

        var start = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        var callId = Guid.NewGuid();
        var call = new CallData
        {
            Id = callId,
            SipCallId = "restricted-call-1@test",
            CallerNumber = "5551234",
            CalledNumber = "7001",
            StartUtc = start,
            AnswerUtc = start,
            WorkflowId = workflowId,
            WorkflowVersion = 1,
        };
        Assert.Equal(callId, await engine.StartCallAsync(call));

        call.EndUtc = start.AddSeconds(42);
        call.DurationSeconds = 42;
        call.Status = CallStatus.Completed;
        call.EndReason = "The workflow completed.";
        call.Variables = new List<CallVariable> { new("CallerID", "text", "5551234") };
        call.Events = new List<CallEvent>
        {
            new(start, "greeting", "PlayAudio", "success"),
            new(start.AddSeconds(42), "end", "HangUp", null),
        };
        await engine.FinishCallAsync(call);
        await AssertCallStored(callId, CallStatus.Completed, variables: 1, events: 2);

        var fallbackId = Guid.NewGuid();
        var fallback = new CallData
        {
            Id = fallbackId,
            SipCallId = "restricted-call-2@test",
            CallerNumber = "5551234",
            CalledNumber = "7001",
            StartUtc = start,
            AnswerUtc = null,
            EndUtc = start,
            DurationSeconds = 0,
            Status = CallStatus.Rejected,
            EndReason = "The called number is not a configured route.",
            WorkflowId = workflowId,
            WorkflowVersion = 1,
            Variables = new List<CallVariable> { new("CallerID", "text", "5551234") },
            Events = new List<CallEvent> { new(start, "end", "HangUp", null) },
        };
        Assert.Equal(fallbackId, await engine.SaveCallAsync(fallback));
        await AssertCallStored(fallbackId, CallStatus.Rejected, variables: 1, events: 1);
    }

    [SqlFact]
    public async Task AdminLogin_AdminFlow_Succeeds()
    {
        Assert.True(_initialized);
        var admin = AdminStore;

        Assert.True(await admin.HasExpectedSchemaAsync());

        var workflowId = await admin.CreateWorkflowAsync("admin-flow");
        await admin.SaveDraftAsync(workflowId, TestFlows.Valid, "tester");
        var first = await admin.PublishAsync(workflowId, "tester");
        Assert.True(first.Succeeded);
        Assert.Equal(1, first.Version!.VersionNumber);

        await admin.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion, "tester");
        var second = await admin.PublishAsync(workflowId, "tester");
        Assert.True(second.Succeeded);
        Assert.Equal(2, second.Version!.VersionNumber);

        await admin.AddBlacklistAsync("6660001", "note", "tester");
        Assert.Contains(await admin.ListBlacklistAsync(), b => b.Number == "6660001");
        Assert.True(await admin.RemoveBlacklistAsync("6660001"));
        Assert.DoesNotContain(await admin.ListBlacklistAsync(), b => b.Number == "6660001");

        await admin.SetEntryPointAsync("7100", workflowId, enabled: true);
        Assert.Contains(await admin.ListEntryPointsAsync(), e => e.CalledNumber == "7100" && e.Enabled);
        Assert.True(await admin.SetEntryPointEnabledAsync("7100", false));
        Assert.Contains(await admin.ListEntryPointsAsync(), e => e.CalledNumber == "7100" && !e.Enabled);
        Assert.True(await admin.SetEntryPointEnabledAsync("7100", true));
        Assert.True(await admin.RemoveEntryPointAsync("7100"));
        Assert.DoesNotContain(await admin.ListEntryPointsAsync(), e => e.CalledNumber == "7100");
    }

    [SqlFact]
    public async Task EngineLogin_CannotDeleteUpdateInsertOrAlter()
    {
        Assert.True(_initialized);
        var admin = AdminStore;
        var workflowId = await admin.CreateWorkflowAsync("deny-flow");
        await admin.SaveDraftAsync(workflowId, TestFlows.Valid);
        Assert.True((await admin.PublishAsync(workflowId)).Succeeded);

        var engine = EngineStore;
        var callId = Guid.NewGuid();
        await engine.StartCallAsync(new CallData
        {
            Id = callId,
            SipCallId = "deny-call@test",
            StartUtc = DateTime.UtcNow,
            WorkflowId = workflowId,
        });

        await AssertDenied(_engineConnection, $"DELETE FROM dbo.Call WHERE Id = '{callId}';");
        await AssertDenied(
            _engineConnection,
            $"UPDATE dbo.Workflow SET Description = N'blocked' WHERE Id = {workflowId};");
        await AssertDenied(
            _engineConnection,
            "INSERT INTO dbo.Blacklist (Number, Note, CreatedUtc, CreatedBy) VALUES (N'7770001', NULL, SYSUTCDATETIME(), NULL);");

        var alter = await Assert.ThrowsAsync<SqlException>(
            () => ExecNonQueryAsync(_engineConnection, $"ALTER DATABASE [{_database}] SET RECOVERY SIMPLE;"));
        Assert.True(
            alter.Number is 229 or 262 or 5011 or 15247,
            $"Unexpected SQL error {alter.Number}: {alter.Message}");
    }

    [SqlFact]
    public async Task AdminLogin_CannotReadCall()
    {
        Assert.True(_initialized);
        await AssertDenied(_adminConnection, "SELECT COUNT(*) FROM dbo.Call;");
    }

    private async Task AssertCallStored(Guid callId, CallStatus status, int variables, int events)
    {
        await using var connection = new SqlConnection(_ownerConnection);
        await connection.OpenAsync();

        await using (var command = new SqlCommand(
            "SELECT Status, DurationSeconds, EndUtc FROM dbo.Call WHERE Id = @id", connection))
        {
            command.Parameters.AddWithValue("@id", callId);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync(), "The call row was not stored.");
            Assert.Equal(status.ToString(), reader.GetString(0));
            Assert.False(reader.IsDBNull(1));
            Assert.False(reader.IsDBNull(2));
        }

        Assert.Equal(variables, await CountRows(connection, "dbo.CallVariable", callId));
        Assert.Equal(events, await CountRows(connection, "dbo.CallEvent", callId));
    }

    private static async Task<int> CountRows(SqlConnection connection, string table, Guid callId)
    {
        await using var command = new SqlCommand($"SELECT COUNT(*) FROM {table} WHERE CallId = @id", connection);
        command.Parameters.AddWithValue("@id", callId);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task AssertDenied(string connectionString, string sql)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => ExecNonQueryAsync(connectionString, sql));
        Assert.Equal(229, error.Number);
        Assert.Contains("permission was denied", error.Message, StringComparison.OrdinalIgnoreCase);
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

    private static string BuildLoginConnection(string server, string database, string login, string password)
        => new SqlConnectionStringBuilder(server)
        {
            InitialCatalog = database,
            IntegratedSecurity = false,
            UserID = login,
            Password = password,
            TrustServerCertificate = true,
        }.ConnectionString;

    private static string FindPermissionsScript()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "docs", "sql", "ivr-engine-permissions.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            "docs/sql/ivr-engine-permissions.sql was not found above the test output folder.");
    }
}
