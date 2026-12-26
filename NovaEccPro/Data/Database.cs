using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using NovaEccPro.Web;

namespace NovaEccPro.Data;

public sealed record DbStatus(bool Online, string Message, string? ServerVersion, DateTimeOffset CheckedAt);

public sealed record ImportReport(int Rows, int Inserted, int Updated, int Skipped, int Duplicates, string Message);

public sealed record ContactEntry(int Id, string CallerNumber, string PhoneName, DateTime UpdatedAt);

public sealed record ContactPage(IReadOnlyList<ContactEntry> Items, int Total, int Page, int PageSize, string? Message);

public class Database
{
    private const string CreateSchemaSql = """
        IF OBJECT_ID(N'dbo.PhoneBook', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.PhoneBook
            (
                Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PhoneBook PRIMARY KEY,
                CallerNumber NVARCHAR(64)      NOT NULL,
                PhoneName    NVARCHAR(256)     NOT NULL,
                UpdatedAt    DATETIME2(0)      NOT NULL CONSTRAINT DF_PhoneBook_UpdatedAt DEFAULT SYSUTCDATETIME()
            );
            CREATE UNIQUE INDEX UX_PhoneBook_CallerNumber ON dbo.PhoneBook (CallerNumber);
        END

        IF OBJECT_ID(N'dbo.CallRule', N'U') IS NULL
        BEGIN
            CREATE TABLE dbo.CallRule
            (
                Id                  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CallRule PRIMARY KEY,
                Name                NVARCHAR(128) NOT NULL,
                Priority            INT           NOT NULL CONSTRAINT DF_CallRule_Priority DEFAULT 100,
                Enabled             BIT           NOT NULL CONSTRAINT DF_CallRule_Enabled DEFAULT 1,
                MatchOn             NVARCHAR(16)  NOT NULL CONSTRAINT DF_CallRule_MatchOn DEFAULT 'caller',
                MatchType           NVARCHAR(16)  NOT NULL CONSTRAINT DF_CallRule_MatchType DEFAULT 'wildcard',
                Pattern             NVARCHAR(128) NOT NULL,
                Action              NVARCHAR(16)  NOT NULL CONSTRAINT DF_CallRule_Action DEFAULT 'permit',
                Destination         NVARCHAR(64)  NULL,
                Reason              NVARCHAR(256) NULL,
                AnnouncementId      NVARCHAR(64)  NULL,
                ResetHistory        NVARCHAR(16)  NULL,
                ModifyCallingNumber NVARCHAR(64)  NULL,
                UpdatedAt           DATETIME2(0)  NOT NULL CONSTRAINT DF_CallRule_UpdatedAt DEFAULT SYSUTCDATETIME()
            );
            CREATE INDEX IX_CallRule_Priority ON dbo.CallRule (Priority, Id);
        END
        """;

    private const string UpsertSql = """
        MERGE dbo.PhoneBook AS target
        USING (SELECT @number AS CallerNumber, @name AS PhoneName) AS source
        ON target.CallerNumber = source.CallerNumber
        WHEN MATCHED THEN
            UPDATE SET PhoneName = source.PhoneName, UpdatedAt = SYSUTCDATETIME()
        WHEN NOT MATCHED THEN
            INSERT (CallerNumber, PhoneName) VALUES (source.CallerNumber, source.PhoneName)
        OUTPUT $action;
        """;

    private readonly SettingsStore _settings;
    private readonly ILogger<Database> _logger;
    private readonly object _cacheGate = new();

    private DbStatus _cachedStatus = new(false, "Not checked yet", null, DateTimeOffset.MinValue);
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    public Database(SettingsStore settings, ILogger<Database> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public static string BuildConnectionString(SqlSettings sql, string? database)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = sql.Server,
            InitialCatalog = string.IsNullOrWhiteSpace(database) ? "master" : database,
            IntegratedSecurity = sql.IntegratedSecurity,
            Encrypt = sql.Encrypt,
            TrustServerCertificate = sql.TrustServerCertificate,
            ConnectTimeout = Math.Clamp(sql.ConnectTimeoutSeconds, 1, 120),
            ApplicationName = "NOVA ECC Pro"
        };

        if (!sql.IntegratedSecurity)
        {
            builder.UserID = sql.User;
            builder.Password = sql.Password;
        }

        return builder.ConnectionString;
    }

    private async Task NormalizeStoredNumbersAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var rows = new List<(int Id, string Number)>();

        try
        {
            await using var select = new SqlCommand("SELECT Id, CallerNumber FROM dbo.PhoneBook", connection) { CommandTimeout = 30 };
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                rows.Add((reader.GetInt32(0), reader.GetString(1)));
        }
        catch
        {
            return;
        }

        foreach (var (id, number) in rows)
        {
            var normalized = PhoneNormalizer.Normalize(number);
            if (string.IsNullOrWhiteSpace(normalized) || string.Equals(normalized, number, StringComparison.Ordinal))
                continue;

            try
            {
                await using var update = new SqlCommand(
                    "UPDATE dbo.PhoneBook SET CallerNumber = @number, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id;",
                    connection) { CommandTimeout = 30 };
                update.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = normalized;
                update.Parameters.Add("@id", SqlDbType.Int).Value = id;
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                // Normalized key already exists; leave the original row untouched.
            }
            catch
            {
                // Best effort only.
            }
        }
    }

    public async Task<int> NormalizeAllNumbersAsync(CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return 0;

        var sql = _settings.Current.Sql;
        var rows = new List<(int Id, string Number)>();

        await using (var connection = new SqlConnection(BuildConnectionString(sql, sql.Database)))
        {
            await connection.OpenAsync(cancellationToken);
            await using (var select = new SqlCommand("SELECT Id, CallerNumber FROM dbo.PhoneBook", connection) { CommandTimeout = 30 })
            await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
                while (await reader.ReadAsync(cancellationToken))
                    rows.Add((reader.GetInt32(0), reader.GetString(1)));

            var updated = 0;
            foreach (var (id, number) in rows)
            {
                var normalized = PhoneNormalizer.Normalize(number);
                if (string.IsNullOrWhiteSpace(normalized) || string.Equals(normalized, number, StringComparison.Ordinal))
                    continue;

                try
                {
                    await using var update = new SqlCommand(
                        "UPDATE dbo.PhoneBook SET CallerNumber = @number, UpdatedAt = SYSUTCDATETIME() WHERE Id = @id;",
                        connection) { CommandTimeout = 30 };
                    update.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = normalized;
                    update.Parameters.Add("@id", SqlDbType.Int).Value = id;
                    if (await update.ExecuteNonQueryAsync(cancellationToken) > 0) updated++;
                }
                catch (SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    // skip duplicates
                }
            }

            ResetStatusCache();
            EccHandler.InvalidateCache();
            return updated;
        }
    }

    public async Task<IReadOnlyList<ContactEntry>> GetAllContactsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<ContactEntry>();
        var page = 1;
        while (true)
        {
            var result = await ListContactsAsync(null, page, 200, cancellationToken);
            list.AddRange(result.Items);
            if (list.Count >= result.Total || result.Items.Count == 0) break;
            page++;
        }
        return list;
    }

    public void ResetStatusCache()
    {
        lock (_cacheGate) _cachedAt = DateTimeOffset.MinValue;
    }

    public virtual async Task<DbStatus> GetStatusAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        lock (_cacheGate)
        {
            if (!force && _cachedStatus.CheckedAt != DateTimeOffset.MinValue &&
                DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromSeconds(10))
                return _cachedStatus;
        }

        var sql = _settings.Current.Sql;
        DbStatus status;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);
            status = new DbStatus(true, "Connected", connection.ServerVersion, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            status = new DbStatus(false, ex.Message, null, DateTimeOffset.UtcNow);
        }

        lock (_cacheGate)
        {
            _cachedStatus = status;
            _cachedAt = DateTimeOffset.UtcNow;
        }

        return status;
    }

    /// <summary>Creates the database when missing, then makes sure dbo.PhoneBook exists.</summary>
    public async Task<(bool Ok, string Message)> EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        var sql = _settings.Current.Sql;

        if (string.IsNullOrWhiteSpace(sql.Server))
            return (false, "SQL Server address is not configured.");
        if (string.IsNullOrWhiteSpace(sql.Database))
            return (false, "Database name is not configured.");

        var created = false;

        try
        {
            await using (var master = new SqlConnection(BuildConnectionString(sql, "master")))
            {
                await master.OpenAsync(cancellationToken);

                await using var create = new SqlCommand("""
                    IF DB_ID(@db) IS NULL
                    BEGIN
                        DECLARE @statement nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db);
                        EXEC (@statement);
                        SELECT 1;
                    END
                    ELSE SELECT 0;
                    """, master)
                {
                    CommandTimeout = Math.Max(30, sql.ConnectTimeoutSeconds * 3)
                };

                create.Parameters.Add("@db", SqlDbType.NVarChar, 128).Value = sql.Database;
                created = Convert.ToInt32(await create.ExecuteScalarAsync(cancellationToken)) == 1;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not verify or create database {Database}", sql.Database);
            return (false, $"Could not reach SQL Server: {ex.Message}");
        }

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var database = new SqlConnection(BuildConnectionString(sql, sql.Database));
                await database.OpenAsync(cancellationToken);

                await using var schema = new SqlCommand(CreateSchemaSql, database) { CommandTimeout = 30 };
                await schema.ExecuteNonQueryAsync(cancellationToken);

                await NormalizeStoredNumbersAsync(database, cancellationToken);
                break;
            }
            catch (SqlException) when (attempt < 4)
            {
                // A freshly created database can take a moment to come online.
                await Task.Delay(750, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not create the PhoneBook schema");
                return (false, $"Database reachable but schema creation failed: {ex.Message}");
            }
        }

        ResetStatusCache();

        var message = created
            ? $"Database '{sql.Database}' was created and dbo.PhoneBook is ready."
            : $"Database '{sql.Database}' verified, dbo.PhoneBook is ready.";

        _logger.LogInformation("{Message}", message);
        return (true, message);
    }

    /// <summary>Resolves a display name for a calling number using the configured statement.</summary>
    public virtual async Task<(string? Name, string? Error)> LookupAsync(string number, CancellationToken cancellationToken = default)
    {
        var settings = _settings.Current;
        var query = settings.Lookup.Query;

        if (string.IsNullOrWhiteSpace(query))
            return (null, "The lookup query is not configured.");
        if (!query.Contains("@number", StringComparison.OrdinalIgnoreCase))
            return (null, "The lookup query must contain the @number parameter.");

        var candidates = PhoneNormalizer.NormalizeCandidates(number).ToList();
        if (candidates.Count == 0) candidates.Add((number ?? string.Empty).Trim());

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(settings.Sql, settings.Sql.Database));
            await connection.OpenAsync(cancellationToken);

            string? lastError = null;

            foreach (var candidate in candidates)
            {
                await using var command = new SqlCommand(query, connection)
                {
                    CommandTimeout = Math.Clamp(settings.Lookup.CommandTimeoutSeconds, 1, 120)
                };
                command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = candidate;

                try
                {
                    var value = await command.ExecuteScalarAsync(cancellationToken);
                    if (value is not null and not DBNull)
                        return (Convert.ToString(value)?.Trim(), null);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Lookup failed for candidate {Candidate} (number {Number})", candidate, number);
                    lastError = ex.Message;
                    // Try the next candidate form.
                }
            }

            return (null, lastError);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not run the lookup query (number {Number})", number);
            return (null, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> TestAsync(SqlSettings sql, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, "master"));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("SELECT @@VERSION", connection);
            var version = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken)) ?? string.Empty;
            var firstLine = version.Split('\n').FirstOrDefault()?.Trim() ?? version;

            return (true, $"Connected to {sql.Server}: {firstLine}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<ImportReport> ImportAsync(IReadOnlyList<ContactRow> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
            return new ImportReport(0, 0, 0, 0, 0, "Nothing to import.");

        var sql = _settings.Current.Sql;
        var inserted = 0;
        var updated = 0;
        var skipped = 0;
        var duplicates = rows
            .Select(r => PhoneNormalizer.Normalize(r.Number))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .GroupBy(n => n, StringComparer.Ordinal)
            .Count(g => g.Count() > 1);

        await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
        await connection.OpenAsync(cancellationToken);

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

        try
        {
            await using var command = new SqlCommand(UpsertSql, connection, transaction) { CommandTimeout = 180 };
            var numberParameter = command.Parameters.Add("@number", SqlDbType.NVarChar, 64);
            var nameParameter = command.Parameters.Add("@name", SqlDbType.NVarChar, 256);

            foreach (var row in rows)
            {
                var number = PhoneNormalizer.Normalize(row.Number);
                var name = row.Name?.Trim();

                if (string.IsNullOrWhiteSpace(number) || string.IsNullOrWhiteSpace(name))
                {
                    skipped++;
                    continue;
                }

                numberParameter.Value = number;
                nameParameter.Value = name;

                var action = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken));

                if (string.Equals(action, "INSERT", StringComparison.OrdinalIgnoreCase)) inserted++;
                else if (string.Equals(action, "UPDATE", StringComparison.OrdinalIgnoreCase)) updated++;
                else skipped++;
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        ResetStatusCache();

        var message = $"Imported {inserted + updated} contacts ({inserted} new, {updated} updated" +
                      (skipped > 0 ? $", {skipped} skipped" : string.Empty) +
                      (duplicates > 0 ? $", {duplicates} duplicate number(s) in file" : string.Empty) + ").";

        _logger.LogInformation("{Message}", message);
        return new ImportReport(rows.Count, inserted, updated, skipped, duplicates, message);
    }

    /// <summary>Idempotent: makes sure dbo.PhoneBook exists before CRUD operations.</summary>
    public async Task<(bool Ok, string Message)> EnsureTableAsync(CancellationToken cancellationToken = default)
    {
        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand(CreateSchemaSql, connection) { CommandTimeout = 30 };
            await command.ExecuteNonQueryAsync(cancellationToken);

            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<ContactPage> ListContactsAsync(
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 5, 200);

        var sql = _settings.Current.Sql;
        var trimmedSearch = search?.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedSearch) && PhoneNormalizer.IsPhoneLike(trimmedSearch))
            trimmedSearch = PhoneNormalizer.Normalize(trimmedSearch);
        var searchTerm = string.IsNullOrWhiteSpace(trimmedSearch) ? null : $"%{trimmedSearch}%";

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var count = new SqlCommand("""
                SELECT COUNT(*)
                FROM dbo.PhoneBook
                WHERE @search IS NULL OR CallerNumber LIKE @search OR PhoneName LIKE @search;
                """, connection) { CommandTimeout = 30 };
            count.Parameters.Add("@search", SqlDbType.NVarChar, 300).Value = (object?)searchTerm ?? DBNull.Value;

            var total = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken));

            await using var query = new SqlCommand("""
                SELECT Id, CallerNumber, PhoneName, UpdatedAt
                FROM dbo.PhoneBook
                WHERE @search IS NULL OR CallerNumber LIKE @search OR PhoneName LIKE @search
                ORDER BY CallerNumber
                OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;
                """, connection) { CommandTimeout = 30 };
            query.Parameters.Add("@search", SqlDbType.NVarChar, 300).Value = (object?)searchTerm ?? DBNull.Value;
            query.Parameters.Add("@skip", SqlDbType.Int).Value = (page - 1) * pageSize;
            query.Parameters.Add("@take", SqlDbType.Int).Value = pageSize;

            var items = new List<ContactEntry>();

            await using var reader = await query.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new ContactEntry(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)));
            }

            return new ContactPage(items, total, page, pageSize, null);
        }
        catch (Exception ex)
        {
            return new ContactPage(Array.Empty<ContactEntry>(), 0, page, pageSize, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> AddContactAsync(
        string number,
        string name,
        CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        number = PhoneNormalizer.Normalize(number);
        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand(
                "INSERT INTO dbo.PhoneBook (CallerNumber, PhoneName) VALUES (@number, @name);",
                connection) { CommandTimeout = 30 };
            command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = number;
            command.Parameters.Add("@name", SqlDbType.NVarChar, 256).Value = name;

            await command.ExecuteNonQueryAsync(cancellationToken);
            ResetStatusCache();

            return (true, "Contact added.");
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return (false, "That caller number already exists in the phone book.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UpdateContactAsync(
        int id,
        string number,
        string name,
        CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        var sql = _settings.Current.Sql;

        number = PhoneNormalizer.Normalize(number);

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("""
                UPDATE dbo.PhoneBook
                SET CallerNumber = @number, PhoneName = @name, UpdatedAt = SYSUTCDATETIME()
                WHERE Id = @id;
                """, connection) { CommandTimeout = 30 };
            command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = number;
            command.Parameters.Add("@name", SqlDbType.NVarChar, 256).Value = name;
            command.Parameters.Add("@id", SqlDbType.Int).Value = id;

            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            if (affected == 0) return (false, "That contact no longer exists.");

            ResetStatusCache();
            return (true, "Contact updated.");
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return (false, "Another contact already uses that caller number.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public virtual async Task<List<CallRule>> ListRulesAsync(CancellationToken cancellationToken = default)
    {
        var sql = _settings.Current.Sql;
        var rules = new List<CallRule>();

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("""
                SELECT Id, Name, Priority, Enabled, MatchOn, MatchType, Pattern, Action,
                       Destination, Reason, AnnouncementId, ResetHistory, ModifyCallingNumber, UpdatedAt
                FROM dbo.CallRule
                ORDER BY Priority, Id;
                """, connection) { CommandTimeout = 30 };

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rules.Add(new CallRule(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetBoolean(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    DateTime.SpecifyKind(reader.GetDateTime(13), DateTimeKind.Utc)));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the rule table");
            throw;
        }

        return rules;
    }

    public async Task<(bool Ok, string Message)> AddRuleAsync(CallRuleInput input, CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("""
                INSERT INTO dbo.CallRule
                    (Name, Priority, Enabled, MatchOn, MatchType, Pattern, Action,
                     Destination, Reason, AnnouncementId, ResetHistory, ModifyCallingNumber)
                VALUES
                    (@name, @priority, @enabled, @matchOn, @matchType, @pattern, @action,
                     @destination, @reason, @announcementId, @resetHistory, @modifyCallingNumber);
                """, connection) { CommandTimeout = 30 };

            AddRuleParameters(command, input);
            await command.ExecuteNonQueryAsync(cancellationToken);

            return (true, "Rule added.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> UpdateRuleAsync(int id, CallRuleInput input, CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("""
                UPDATE dbo.CallRule SET
                    Name = @name, Priority = @priority, Enabled = @enabled, MatchOn = @matchOn,
                    MatchType = @matchType, Pattern = @pattern, Action = @action,
                    Destination = @destination, Reason = @reason, AnnouncementId = @announcementId,
                    ResetHistory = @resetHistory, ModifyCallingNumber = @modifyCallingNumber,
                    UpdatedAt = SYSUTCDATETIME()
                WHERE Id = @id;
                """, connection) { CommandTimeout = 30 };

            AddRuleParameters(command, input);
            command.Parameters.Add("@id", SqlDbType.Int).Value = id;

            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            return affected == 0 ? (false, "That rule no longer exists.") : (true, "Rule updated.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> DeleteRuleAsync(int id, CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("DELETE FROM dbo.CallRule WHERE Id = @id;", connection)
            {
                CommandTimeout = 30
            };
            command.Parameters.Add("@id", SqlDbType.Int).Value = id;

            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            return affected == 0 ? (false, "That rule no longer exists.") : (true, "Rule deleted.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void AddRuleParameters(SqlCommand command, CallRuleInput input)
    {
        static object Db(string? value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value.Trim();

        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = input.Name;
        command.Parameters.Add("@priority", SqlDbType.Int).Value = input.Priority;
        command.Parameters.Add("@enabled", SqlDbType.Bit).Value = input.Enabled;
        command.Parameters.Add("@matchOn", SqlDbType.NVarChar, 16).Value = input.MatchOn;
        command.Parameters.Add("@matchType", SqlDbType.NVarChar, 16).Value = input.MatchType;
        command.Parameters.Add("@pattern", SqlDbType.NVarChar, 128).Value = input.Pattern;
        command.Parameters.Add("@action", SqlDbType.NVarChar, 16).Value = input.Action;
        command.Parameters.Add("@destination", SqlDbType.NVarChar, 64).Value = Db(input.Destination);
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 256).Value = Db(input.Reason);
        command.Parameters.Add("@announcementId", SqlDbType.NVarChar, 64).Value = Db(input.AnnouncementId);
        command.Parameters.Add("@resetHistory", SqlDbType.NVarChar, 16).Value = Db(input.ResetHistory);
        command.Parameters.Add("@modifyCallingNumber", SqlDbType.NVarChar, 64).Value = Db(input.ModifyCallingNumber);
    }

    public async Task<(bool Ok, string Message)> DeleteContactAsync(int id, CancellationToken cancellationToken = default)
    {
        var prepared = await EnsureTableAsync(cancellationToken);
        if (!prepared.Ok) return (false, prepared.Message);

        var sql = _settings.Current.Sql;

        try
        {
            await using var connection = new SqlConnection(BuildConnectionString(sql, sql.Database));
            await connection.OpenAsync(cancellationToken);

            await using var command = new SqlCommand("DELETE FROM dbo.PhoneBook WHERE Id = @id;", connection)
            {
                CommandTimeout = 30
            };
            command.Parameters.Add("@id", SqlDbType.Int).Value = id;

            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            if (affected == 0) return (false, "That contact no longer exists.");

            ResetStatusCache();
            return (true, "Contact deleted.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
