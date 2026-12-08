using System.Data;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Core.Data;

/// <summary>A row in the rankings report.</summary>
public sealed record RankRow(string Key, string Name, string Department, int Calls, int AnsweredCalls, int TalkSeconds);

/// <summary>The rankings report result.</summary>
public sealed record RankPage(IReadOnlyList<RankRow> Rows);

/// <summary>One answered call in the longest-calls report: the call's longest row.</summary>
public sealed record LongestRow(
    DateTime OriginationUtc, string Calling, string CallingName,
    string FinalCalled, string CalledName, int DurationSeconds);

/// <summary>The longest-calls report result.</summary>
public sealed record LongestPage(IReadOnlyList<LongestRow> Rows);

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

        // A person's department is used only when every number of that name has the same one.
        string nameCte = q.Group == "person"
            ? @"ExtensionName AS (
    SELECT Name, CASE WHEN COUNT(DISTINCT Department) = 1 THEN MAX(Department) ELSE N'' END AS Department
    FROM dbo.Extension
    WHERE Name <> N''
    GROUP BY Name
),"
            : "";

        string extensionJoin = $"LEFT JOIN dbo.Extension e ON e.Dn = c.{keyColumn}";
        string keyExpression, nameExpression, departmentExpression;
        switch (q.Group)
        {
            case "person":
                // Numbers with the same name are one row; a number with no name stays its own row.
                keyExpression = $"CASE WHEN ISNULL(e.Name, N'') = N'' THEN c.{keyColumn} ELSE e.Name END";
                nameExpression = "ISNULL(e.Name, N'')";
                departmentExpression = "ISNULL(en.Department, N'')";
                extensionJoin += " LEFT JOIN ExtensionName en ON en.Name = e.Name";
                break;
            case "department":
                keyExpression = "ISNULL(e.Department, N'')";
                nameExpression = "N''";
                departmentExpression = "ISNULL(e.Department, N'')";
                break;
            default:
                keyExpression = $"c.{keyColumn}";
                nameExpression = "ISNULL(e.Name, N'')";
                departmentExpression = "ISNULL(e.Department, N'')";
                break;
        }

        command.CommandText = $@"
WITH {nameCte}
Base AS (
    SELECT c.ClusterId, c.CallManagerId, c.CallId,
           {keyExpression} AS GroupKey,
           {nameExpression} AS RowName,
           {departmentExpression} AS RowDepartment,
           c.DurationSeconds, c.ConnectUtc
    FROM dbo.[Call] c
    {extensionJoin}
    {filteredWhere}
),
Meta AS (
    SELECT GroupKey, MAX(RowName) AS Name, MAX(RowDepartment) AS Department
    FROM Base
    GROUP BY GroupKey
),
DistinctCalls AS (
    SELECT DISTINCT ClusterId, CallManagerId, CallId, GroupKey
    FROM Base
),
KeySeconds AS (
    SELECT GroupKey, SUM(DurationSeconds) AS TalkSeconds
    FROM Base
    GROUP BY GroupKey
),
KeyAnswered AS (
    SELECT GroupKey, COUNT(*) AS AnsweredCalls
    FROM (
        SELECT DISTINCT ClusterId, CallManagerId, CallId, GroupKey
        FROM Base
        WHERE ConnectUtc IS NOT NULL
    ) a
    GROUP BY GroupKey
)
SELECT d.GroupKey,
       ISNULL(m.Name, N'') AS Name,
       ISNULL(m.Department, N'') AS Department,
       COUNT(*) AS Calls,
       ISNULL(ka.AnsweredCalls, 0) AS AnsweredCalls,
       ISNULL(ks.TalkSeconds, 0) AS TalkSeconds
FROM DistinctCalls d
LEFT JOIN KeyAnswered ka ON ka.GroupKey = d.GroupKey
LEFT JOIN KeySeconds ks ON ks.GroupKey = d.GroupKey
LEFT JOIN Meta m ON m.GroupKey = d.GroupKey
GROUP BY d.GroupKey, m.Name, m.Department, ka.AnsweredCalls, ks.TalkSeconds
ORDER BY
    CASE WHEN @metric = N'calls' THEN COUNT(*) END DESC,
    CASE WHEN @metric = N'seconds' THEN ISNULL(ks.TalkSeconds, 0) END DESC,
    d.GroupKey ASC
OFFSET 0 ROWS FETCH NEXT @top ROWS ONLY";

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

    /// <summary>The longest answered calls: one row per call, its longest row, newest first on a tie.</summary>
    public async Task<LongestPage> GetLongestAsync(RankQuery q, NumberingSettings n, CancellationToken ct)
    {
        var top = Math.Clamp(q.Top, RankQuery.MinTop, RankQuery.MaxTop);

        await using var connection = await OpenAsync(_connectionString, ct);

        // Answered calls only: the shared WHERE builder adds that rule and drops system attempts.
        var callQuery = new CallQuery(
            q.FromUtc, q.ToUtcExclusive,
            Array.Empty<string>(), Array.Empty<string>(),
            q.Direction, true, 1, null,
            false, 1, 1);

        await using var command = new SqlCommand { Connection = connection, CommandTimeout = 300 };
        var whereClause = CallSql.Where(callQuery, n, command.Parameters);

        if (!command.Parameters.Contains("@digits"))
            command.Parameters.Add("@digits", SqlDbType.Int).Value = n.InternalMaxDigits;

        command.CommandText = $@"
WITH Numbered AS (
    SELECT c.ClusterId, c.CallManagerId, c.CallId, c.Calling, c.FinalCalled,
           c.OriginationUtc, c.DurationSeconds,
           ROW_NUMBER() OVER (PARTITION BY c.ClusterId, c.CallManagerId, c.CallId
                              ORDER BY c.DurationSeconds DESC, c.OriginationUtc DESC) AS RowNumber
    FROM dbo.[Call] c
    {whereClause}
)
SELECT l.OriginationUtc,
       l.Calling,
       ISNULL(e.Name, N'') AS CallingName,
       l.FinalCalled,
       ISNULL(f.Name, N'') AS CalledName,
       l.DurationSeconds
FROM Numbered l
LEFT JOIN dbo.Extension e ON e.Dn = l.Calling
LEFT JOIN dbo.Extension f ON f.Dn = l.FinalCalled
WHERE l.RowNumber = 1
ORDER BY l.DurationSeconds DESC, l.OriginationUtc DESC
OFFSET 0 ROWS FETCH NEXT @top ROWS ONLY";

        command.Parameters.Add("@top", SqlDbType.Int).Value = top;

        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<LongestRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new LongestRow(
                reader.GetDateTime(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? "" : reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? "" : reader.GetString(4),
                reader.GetInt32(5)));
        }

        return new LongestPage(rows);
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