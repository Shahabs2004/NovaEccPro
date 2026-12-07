using System.Data;
using Microsoft.Data.SqlClient;

namespace NovaCdr.Core.Data;

public sealed record ExtensionFilter(string? Text, string? Department, string? Kind, int Page, int PageSize)
{
    public const int MaxPageSize = 500;
}

public sealed record ExtensionPage(int Total, IReadOnlyList<Extension> Rows);

/// <summary>
/// The directory of numbers. The tables are created by <see cref="CdrStore.EnsureSchemaAsync"/>.
/// Every value travels as a parameter.
/// </summary>
public sealed class ExtensionStore
{
    private const int LookupChunk = 500;
    private const int DeadlockVictim = 1205;
    private const int DeadlockAttempts = 5;

    // Case- and accent-insensitive whatever the database default is, and fine for Persian text.
    private const string Collation = "Latin1_General_100_CI_AI";

    // Sorts Persian names in Persian alphabetical order.
    private const string SortCollation = "Persian_100_CI_AI";

    private const string UpsertSql = """
        DECLARE @n INT;
        UPDATE dbo.Extension
           SET Name = @name, Department = @department, Kind = @kind, Label = @label,
               Destination = @destination, Source = @source, UpdatedUtc = SYSUTCDATETIME()
         WHERE Dn = @dn AND Source <= @source;
        SET @n = @@ROWCOUNT;
        IF @n = 0 AND NOT EXISTS (SELECT 1 FROM dbo.Extension WITH (UPDLOCK, HOLDLOCK) WHERE Dn = @dn)
        BEGIN
            INSERT INTO dbo.Extension (Dn, Name, Department, Kind, Label, Destination, Source)
            VALUES (@dn, @name, @department, @kind, @label, @destination, @source);
            SET @n = 1;
        END
        SELECT @n;
        """;

    private const string Columns = "Dn, Name, Department, Kind, Label, Destination, Source";

    private readonly string _connectionString;

    public ExtensionStore(string connectionString) => _connectionString = connectionString;

    /// <summary>
    /// Writes the rows in one transaction and returns how many were stored. A row whose DN is held by a
    /// higher source is skipped. Throws <see cref="InvalidDataException"/>, storing nothing, when a row is invalid.
    /// </summary>
    public async Task<int> UpsertAsync(IReadOnlyList<Extension> rows, CancellationToken ct)
    {
        var clean = new List<Extension>(rows.Count);
        foreach (var row in rows)
        {
            var trimmed = row with
            {
                Dn = row.Dn.Trim(),
                Name = PersianText.Normalize(row.Name).Trim(),
                Department = PersianText.Normalize(row.Department).Trim(),
                Kind = ExtensionKinds.Normalize(row.Kind),
                Label = PersianText.Normalize(row.Label).Trim(),
                Destination = row.Destination.Trim()
            };

            if (ExtensionRules.Problem(trimmed) is string problem) throw new InvalidDataException(problem);
            if (!Enum.IsDefined(trimmed.Source)) throw new InvalidDataException("The source of a row is not valid.");
            clean.Add(trimmed);
        }

        if (clean.Count == 0) return 0;

        // The same order in every batch keeps two overlapping batches from waiting for each other.
        var ordered = clean.OrderBy(r => r.Dn, StringComparer.OrdinalIgnoreCase).ToList();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await WriteAsync(ordered, ct);
            }
            catch (SqlException e) when (e.Number == DeadlockVictim && attempt < DeadlockAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(40 * attempt), ct);
            }
        }
    }

    private async Task<int> WriteAsync(IReadOnlyList<Extension> clean, CancellationToken ct)
    {
        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await using var command = new SqlCommand(UpsertSql, connection, transaction) { CommandTimeout = 300 };

        var dn = command.Parameters.Add("@dn", SqlDbType.NVarChar, ExtensionRules.DnLength);
        var name = command.Parameters.Add("@name", SqlDbType.NVarChar, ExtensionRules.NameLength);
        var department = command.Parameters.Add("@department", SqlDbType.NVarChar, ExtensionRules.DepartmentLength);
        var kind = command.Parameters.Add("@kind", SqlDbType.NVarChar, 16);
        var label = command.Parameters.Add("@label", SqlDbType.NVarChar, ExtensionRules.LabelLength);
        var destination = command.Parameters.Add("@destination", SqlDbType.NVarChar, ExtensionRules.DestinationLength);
        var source = command.Parameters.Add("@source", SqlDbType.TinyInt);

        var written = 0;
        foreach (var row in clean)
        {
            dn.Value = row.Dn;
            name.Value = row.Name;
            department.Value = row.Department;
            kind.Value = row.Kind;
            label.Value = row.Label;
            destination.Value = row.Destination;
            source.Value = (byte)row.Source;
            written += Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        }

        await transaction.CommitAsync(ct);
        return written;
    }

    /// <summary>One page of rows ordered by DN. Text matches the DN, name or label.</summary>
    public async Task<ExtensionPage> ListAsync(ExtensionFilter filter, CancellationToken ct)
    {
        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 1, ExtensionFilter.MaxPageSize);

        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);

        int total;
        await using (var count = new SqlCommand(string.Empty, connection))
        {
            count.CommandText = "SELECT COUNT(*) FROM dbo.Extension " + Where(filter, count.Parameters);
            total = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
        }

        var rows = new List<Extension>();
        await using (var select = new SqlCommand(string.Empty, connection))
        {
            select.CommandText = $"SELECT {Columns} FROM dbo.Extension " + Where(filter, select.Parameters) +
                                 " ORDER BY Dn OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
            select.Parameters.Add("@skip", SqlDbType.Int).Value = (page - 1) * size;
            select.Parameters.Add("@take", SqlDbType.Int).Value = size;

            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        }

        return new ExtensionPage(total, rows);
    }

    /// <summary>The rows for these numbers. Numbers that are not in the directory are left out.</summary>
    public async Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct)
    {
        var result = new Dictionary<string, Extension>(StringComparer.OrdinalIgnoreCase);
        var wanted = dns.Where(d => !string.IsNullOrWhiteSpace(d) && d.Length <= ExtensionRules.DnLength)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return result;

        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);
        foreach (var chunk in wanted.Chunk(LookupChunk))
        {
            await using var command = new SqlCommand(string.Empty, connection);
            var names = new List<string>();
            foreach (var dn in chunk)
            {
                var name = "@d" + names.Count;
                command.Parameters.Add(name, SqlDbType.NVarChar, ExtensionRules.DnLength).Value = dn;
                names.Add(name);
            }

            command.CommandText = $"SELECT {Columns} FROM dbo.Extension WHERE Dn IN ({string.Join(", ", names)})";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var row = Read(reader);
                result[row.Dn] = row;
            }
        }

        return result;
    }

    /// <summary>
    /// The DNs whose name contains <paramref name="nameContains"/> and whose department equals
    /// <paramref name="department"/>; a missing condition is not applied, but at least one is required.
    /// </summary>
    public async Task<IReadOnlyList<string>> FindDnsAsync(string? nameContains, string? department, int max, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(nameContains) && string.IsNullOrWhiteSpace(department))
            throw new ArgumentException("Give a name or a department.");
        if (max < 1) throw new ArgumentOutOfRangeException(nameof(max));

        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);
        await using var command = new SqlCommand(string.Empty, connection);
        var where = Where(new ExtensionFilter(null, department, null, 1, 1), command.Parameters, nameContains);
        command.CommandText = $"SELECT TOP (@max) Dn FROM dbo.Extension {where} ORDER BY Dn";
        command.Parameters.Add("@max", SqlDbType.Int).Value = max;

        var dns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) dns.Add(reader.GetString(0));
        return dns;
    }

    public async Task<bool> DeleteAsync(string dn, CancellationToken ct)
    {
        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);
        await using var command = new SqlCommand("DELETE FROM dbo.Extension WHERE Dn = @dn", connection);
        command.Parameters.Add("@dn", SqlDbType.NVarChar, ExtensionRules.DnLength).Value = dn ?? "";
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct)
    {
        await using var connection = await SqlHelper.OpenAsync(_connectionString, ct);
        await using var command = new SqlCommand(
            $"SELECT DISTINCT Department COLLATE {SortCollation} FROM dbo.Extension WHERE Department <> N'' ORDER BY 1", connection);

        var departments = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) departments.Add(reader.GetString(0));
        return departments;
    }

    private static string Where(ExtensionFilter filter, SqlParameterCollection parameters, string? nameContains = null)
    {
        var conditions = new List<string>();

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            parameters.Add("@text", SqlDbType.NVarChar, 300).Value = "%" + SqlHelper.EscapeLike(PersianText.Normalize(filter.Text).Trim()) + "%";
            conditions.Add($"(Dn COLLATE {Collation} LIKE @text ESCAPE '\\' OR Name COLLATE {Collation} LIKE @text ESCAPE '\\' " +
                           $"OR Label COLLATE {Collation} LIKE @text ESCAPE '\\')");
        }

        if (!string.IsNullOrWhiteSpace(nameContains))
        {
            parameters.Add("@name", SqlDbType.NVarChar, 300).Value = "%" + SqlHelper.EscapeLike(PersianText.Normalize(nameContains).Trim()) + "%";
            conditions.Add($"Name COLLATE {Collation} LIKE @name ESCAPE '\\'");
        }

        if (!string.IsNullOrWhiteSpace(filter.Department))
        {
            parameters.Add("@department", SqlDbType.NVarChar, ExtensionRules.DepartmentLength).Value = PersianText.Normalize(filter.Department).Trim();
            conditions.Add($"Department COLLATE {Collation} = @department");
        }

        if (!string.IsNullOrWhiteSpace(filter.Kind))
        {
            parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = ExtensionKinds.Normalize(filter.Kind);
            conditions.Add("Kind = @kind");
        }

        return conditions.Count == 0 ? "" : "WHERE " + string.Join(" AND ", conditions);
    }

    private static Extension Read(SqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
        (ExtensionSource)r.GetByte(6));
}
