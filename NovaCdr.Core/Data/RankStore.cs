using System.Data;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Core.Data;

/// <summary>A row in the rankings report.</summary>
public sealed record RankRow(string Key, string Name, string Department, int Calls, int AnsweredCalls, int TalkSeconds);

/// <summary>The rankings report result.</summary>
public sealed record RankPage(IReadOnlyList<RankRow> Rows);

/// <summary>Rankings report storage: groups calls in SQL by caller or called party.</summary>
public sealed class RankStore
{
    private readonly string _connectionString;

    public RankStore(string connectionString) => _connectionString = connectionString;

    public async Task<RankPage> GetRankingsAsync(RankQuery q, NumberingSettings n, CancellationToken ct)
    {
        var top = Math.Clamp(q.Top, RankQuery.MinTop, RankQuery.MaxTop);

        await using var connection = await OpenAsync(_connectionString, ct);

        // Reuse the existing WHERE builder so date, direction and system rules stay identical.
        var callQuery = new CallQuery(
            q.FromUtc, q.ToUtcExclusive,
            Array.Empty<string>(), Array.Empty<string>(),
            q.Direction, null, null, null,
            false, 1, 1);

        await using var command = new SqlCommand { Connection = connection, CommandTimeout = 300 };
        var whereClause = CallSql.Where(callQuery, n, command.Parameters);

        // @digits is only added when a direction filter is present; the internal-number test needs it.
        if (!command.Parameters.Contains("@digits"))
            command.Parameters.Add("@digits", SqlDbType.Int).Value = n.InternalMaxDigits;

        string keyColumn = q.By == "callers" ? "Calling" : "FinalCalled";

        string keyFilter;
        if (q.By == "callers")
        {
            // Internal numbers only, as CallClassifier defines internal.
            keyFilter = $"(DATALENGTH({keyColumn}) BETWEEN 2 AND @digits * 2 AND {keyColumn} COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%')";
        }
        else
        {
            // Internal and external: skip empty values and conference ids.
            keyFilter = $"({keyColumn} <> N'' AND NOT (DATALENGTH({keyColumn}) > 2 AND LEFT({keyColumn}, 1) COLLATE Latin1_General_BIN2 = N'b' AND SUBSTRING({keyColumn}, 2, 64) COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%'))";
        }

        string filteredWhere = whereClause + " AND (" + keyFilter + ")";

        const string sqlTemplate = @"
WITH Filtered AS (
    SELECT ClusterId, CallManagerId, CallId, {0} AS KeyValue, DurationSeconds, ConnectUtc
    FROM dbo.[Call]
    {1}
),
DistinctCalls AS (
    SELECT DISTINCT ClusterId, CallManagerId, CallId, KeyValue
    FROM Filtered
),
KeySeconds AS (
    SELECT KeyValue, SUM(DurationSeconds) AS TalkSeconds
    FROM Filtered
    GROUP BY KeyValue
),
KeyAnswered AS (
    SELECT KeyValue, COUNT(*) AS AnsweredCalls
    FROM (
        SELECT DISTINCT ClusterId, CallManagerId, CallId, KeyValue
        FROM Filtered
        WHERE ConnectUtc IS NOT NULL
    ) a
    GROUP BY KeyValue
)
SELECT d.KeyValue,
       ISNULL(e.Name, N'') AS Name,
       ISNULL(e.Department, N'') AS Department,
       COUNT(*) AS Calls,
       ISNULL(ka.AnsweredCalls, 0) AS AnsweredCalls,
       ISNULL(ks.TalkSeconds, 0) AS TalkSeconds
FROM DistinctCalls d
LEFT JOIN KeyAnswered ka ON ka.KeyValue = d.KeyValue
LEFT JOIN KeySeconds ks ON ks.KeyValue = d.KeyValue
LEFT JOIN dbo.Extension e ON e.Dn = d.KeyValue
GROUP BY d.KeyValue, e.Name, e.Department, ka.AnsweredCalls, ks.TalkSeconds
ORDER BY
    CASE WHEN @metric = N'calls' THEN COUNT(*) END DESC,
    CASE WHEN @metric = N'seconds' THEN ISNULL(ks.TalkSeconds, 0) END DESC,
    d.KeyValue ASC
OFFSET 0 ROWS FETCH NEXT @top ROWS ONLY";

        string sql = string.Format(sqlTemplate, keyColumn, filteredWhere);
        command.CommandText = sql;

        command.Parameters.Add("@metric", SqlDbType.NVarChar, 20).Value = q.Metric;
        command.Parameters.Add("@top", SqlDbType.Int).Value = top;

        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<RankRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new RankRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5)));
        }

        return new RankPage(rows);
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
}