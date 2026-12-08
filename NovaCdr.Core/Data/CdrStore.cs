using System.Data;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Core.Data;

public sealed record ImportResult(int Inserted, int Duplicates);

public sealed class CdrStore
{
    private sealed record Column(string Name, Type Type, int MaxLength, Func<CdrRecord, object?> Value);

    private static Column Text(string name, int max, Func<CdrRecord, string> value) => new(name, typeof(string), max, value);
    private static Column Of<T>(string name, Func<CdrRecord, object?> value) => new(name, typeof(T), 0, value);

    // Lengths must match Schema.sql.
    private static readonly Column[] Columns =
    {
        Text("ClusterId", 64, r => r.ClusterId),
        Text("Pkid", 64, r => r.Pkid),
        Of<int>("CallManagerId", r => r.CallManagerId),
        Of<long>("CallId", r => r.CallId),
        Of<DateTime>("OriginationUtc", r => r.OriginationUtc),
        Of<DateTime>("ConnectUtc", r => r.ConnectUtc),
        Of<DateTime>("DisconnectUtc", r => r.DisconnectUtc),
        Of<int>("DurationSeconds", r => r.DurationSeconds),
        Text("Calling", 64, r => r.Calling),
        Text("OriginalCalled", 64, r => r.OriginalCalled),
        Text("FinalCalled", 64, r => r.FinalCalled),
        Text("LastRedirect", 64, r => r.LastRedirect),
        Text("CallingUser", 128, r => r.CallingUser),
        Text("CalledUser", 128, r => r.CalledUser),
        Text("OrigDevice", 129, r => r.OrigDevice),
        Text("DestDevice", 129, r => r.DestDevice),
        Of<int>("OrigCause", r => r.OrigCause),
        Of<int>("DestCause", r => r.DestCause),
        Of<int>("LastRedirectReason", r => r.LastRedirectReason),
        Text("HuntPilot", 64, r => r.HuntPilot)
    };

    private static readonly string ColumnList = string.Join(", ", Columns.Select(c => c.Name));

    private readonly string _connectionString;

    public CdrStore(string connectionString) => _connectionString = connectionString;

    /// <summary>Creates the database (when missing and permitted) and its tables.</summary>
    public async Task EnsureSchemaAsync(CancellationToken ct)
    {
        await CreateDatabaseIfMissingAsync(ct);

        await using var connection = await OpenAsync(_connectionString, ct);
        await using var command = new SqlCommand(ReadSchema(), connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Stores the records of one file in a single transaction, skipping those already stored.
    /// Throws <see cref="InvalidDataException"/> when a record cannot fit the database.
    /// </summary>
    public async Task<ImportResult> ImportAsync(string fileName, IReadOnlyList<CdrRecord> records, CancellationToken ct)
    {
        using var table = BuildTable(records);

        await using var connection = await OpenAsync(_connectionString, ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        await ExecuteAsync(connection, transaction, $"SELECT TOP (0) {ColumnList} INTO #Incoming FROM dbo.[Call];", ct);

        using (var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction))
        {
            bulk.DestinationTableName = "#Incoming";
            // The default of 30 seconds is too short for a file with hundreds of thousands of rows.
            bulk.BulkCopyTimeout = 600;
            bulk.BatchSize = 10_000;
            foreach (var column in Columns)
                bulk.ColumnMappings.Add(column.Name, column.Name);
            await bulk.WriteToServerAsync(table, ct);
        }

        var fileId = await InsertFileAsync(connection, transaction, fileName, ct);

        var insert = $"""
            INSERT INTO dbo.[Call] (ImportFileId, {ColumnList})
            SELECT @fileId, {ColumnList}
            FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY ClusterId, Pkid ORDER BY OriginationUtc) AS Copy
                  FROM #Incoming) AS i
            WHERE i.Copy = 1
              AND NOT EXISTS (SELECT 1 FROM dbo.[Call] AS c WITH (UPDLOCK, HOLDLOCK)
                              WHERE c.ClusterId = i.ClusterId AND c.Pkid = i.Pkid);
            """;

        int inserted;
        await using (var command = new SqlCommand(insert, connection, transaction) { CommandTimeout = 300 })
        {
            command.Parameters.Add("@fileId", SqlDbType.Int).Value = fileId;
            inserted = await command.ExecuteNonQueryAsync(ct);
        }

        var duplicates = records.Count - inserted;

        await using (var command = new SqlCommand(
            "UPDATE dbo.ImportFile SET Inserted = @inserted, Duplicates = @duplicates WHERE Id = @id; DROP TABLE #Incoming;",
            connection, transaction))
        {
            command.Parameters.Add("@inserted", SqlDbType.Int).Value = inserted;
            command.Parameters.Add("@duplicates", SqlDbType.Int).Value = duplicates;
            command.Parameters.Add("@id", SqlDbType.Int).Value = fileId;
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new ImportResult(inserted, duplicates);
    }

    /// <summary>One page of matching rows, newest first, and the number of all matches.</summary>
    public async Task<CallPage> SearchAsync(CallQuery q, NumberingSettings n, CancellationToken ct)
    {
        await using var connection = await OpenAsync(_connectionString, ct);
        var total = await CountAsync(connection, q, n, ct);

        var rows = new List<CdrRecord>();
        await using (var select = new SqlCommand { Connection = connection, CommandTimeout = 120 })
        {
            var where = CallSql.Where(q, n, select.Parameters);
            var size = Math.Clamp(q.PageSize, 1, CallQuery.MaxPageSize);
            var offset = (long)(Math.Max(q.Page, 1) - 1) * size;
            select.Parameters.Add("@offset", SqlDbType.BigInt).Value = offset;
            select.Parameters.Add("@size", SqlDbType.Int).Value = size;
            select.CommandText =
                $"SELECT {ColumnList} FROM dbo.[Call] {where} " +
                "ORDER BY OriginationUtc DESC, Id DESC OFFSET @offset ROWS FETCH NEXT @size ROWS ONLY;";

            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                rows.Add(ReadRecord(reader));
        }

        return new CallPage(total, rows);
    }

    /// <summary>The number of matching rows: the same count <see cref="SearchAsync"/> reports.</summary>
    public async Task<int> CountAsync(CallQuery q, NumberingSettings n, CancellationToken ct)
    {
        await using var connection = await OpenAsync(_connectionString, ct);
        return await CountAsync(connection, q, n, ct);
    }

    private static async Task<int> CountAsync(SqlConnection connection, CallQuery q, NumberingSettings n, CancellationToken ct)
    {
        await using var command = new SqlCommand { Connection = connection, CommandTimeout = 120 };
        var where = CallSql.Where(q, n, command.Parameters);
        command.CommandText = $"SELECT COUNT(*) FROM dbo.[Call] {where};";
        return (int)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// Every matching row, newest first, read from the server as the caller asks for them: the same
    /// WHERE clause and the same order as <see cref="SearchAsync"/>, but without OFFSET paging, so a
    /// result of any size can be written out without holding it in memory.
    /// </summary>
    public async IAsyncEnumerable<CdrRecord> StreamAsync(CallQuery q, NumberingSettings n,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = await OpenAsync(_connectionString, ct);
        await using var select = new SqlCommand { Connection = connection, CommandTimeout = 600 };
        var where = CallSql.Where(q, n, select.Parameters);
        select.CommandText = $"SELECT {ColumnList} FROM dbo.[Call] {where} ORDER BY OriginationUtc DESC, Id DESC;";

        await using var reader = await select.ExecuteReaderAsync(CommandBehavior.SequentialAccess | CommandBehavior.SingleResult, ct);
        while (await reader.ReadAsync(ct))
            yield return ReadRecord(reader);
    }

    // Ordinals follow Columns.
    private static CdrRecord ReadRecord(SqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3),
        Utc(r.GetDateTime(4)), r.IsDBNull(5) ? null : Utc(r.GetDateTime(5)), Utc(r.GetDateTime(6)),
        r.GetInt32(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11),
        r.GetString(12), r.GetString(13), r.GetString(14), r.GetString(15),
        r.GetInt32(16), r.GetInt32(17), r.GetInt32(18), r.GetString(19));

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DataTable BuildTable(IReadOnlyList<CdrRecord> records)
    {
        var table = new DataTable();
        foreach (var column in Columns)
            table.Columns.Add(column.Name, column.Type);

        foreach (var record in records)
        {
            var values = new object[Columns.Length];
            for (var i = 0; i < Columns.Length; i++)
            {
                var value = Columns[i].Value(record);
                if (value is string text && text.Length > Columns[i].MaxLength)
                    throw new InvalidDataException(
                        $"Record {record.Pkid}: {Columns[i].Name} is longer than {Columns[i].MaxLength} characters.");
                values[i] = value ?? DBNull.Value;
            }
            table.Rows.Add(values);
        }

        return table;
    }

    private static async Task<int> InsertFileAsync(SqlConnection connection, SqlTransaction transaction, string name, CancellationToken ct)
    {
        await using var command = new SqlCommand(
            "INSERT INTO dbo.ImportFile (Name, Inserted, Duplicates) OUTPUT INSERTED.Id VALUES (@name, 0, 0);",
            connection, transaction);
        command.Parameters.Add("@name", SqlDbType.NVarChar, 260).Value = name;
        return (int)(await command.ExecuteScalarAsync(ct))!;
    }

    private async Task CreateDatabaseIfMissingAsync(CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(_connectionString);
        var database = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException("The connection string must name a database.");

        builder.InitialCatalog = "master";
        await using var connection = await OpenAsync(builder.ConnectionString, ct);
        await using var command = new SqlCommand(
            "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql NVARCHAR(400) = N'CREATE DATABASE ' + QUOTENAME(@name); EXEC (@sql); END",
            connection);
        command.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = database;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string sql, CancellationToken ct)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string ReadSchema()
    {
        using var stream = typeof(CdrStore).Assembly.GetManifestResourceStream("NovaCdr.Core.Data.Schema.sql")
            ?? throw new InvalidOperationException("The embedded database schema is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
