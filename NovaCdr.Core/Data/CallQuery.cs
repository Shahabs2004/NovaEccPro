using System.Data;
using Microsoft.Data.SqlClient;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Core.Data;

/// <summary>
/// <paramref name="Numbers"/> matches any party of a row (caller, dialled, final or redirecting number);
/// <paramref name="OtherNumbers"/> additionally requires one of these to appear. Empty lists do not filter.
/// </summary>
public sealed record CallQuery(
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    IReadOnlyList<string> Numbers,
    IReadOnlyList<string> OtherNumbers,
    Direction? Direction,
    bool? Answered,
    int? MinSeconds,
    int? MaxSeconds,
    bool IncludeSystemAttempts,
    int Page,
    int PageSize)
{
    public const int MaxPageSize = 500;
    public const int MaxNumbers = 1000;
}

public sealed record CallPage(int Total, IReadOnlyList<CdrRecord> Rows);

/// <summary>Builds the WHERE clause. Every value from outside travels as a parameter.</summary>
internal static class CallSql
{
    private const int NumberLength = 64;

    public static string Where(CallQuery q, NumberingSettings n, SqlParameterCollection parameters)
    {
        var conditions = new List<string> { "OriginationUtc >= @from", "OriginationUtc < @to" };
        parameters.Add("@from", SqlDbType.DateTime2).Value = q.FromUtc;
        parameters.Add("@to", SqlDbType.DateTime2).Value = q.ToUtcExclusive;

        AddNumbers(conditions, parameters, q.Numbers, "@n");
        AddNumbers(conditions, parameters, q.OtherNumbers, "@o");

        if (q.Answered is bool answered)
            conditions.Add(answered ? "ConnectUtc IS NOT NULL" : "ConnectUtc IS NULL");

        if (q.MinSeconds is int min)
        {
            conditions.Add("DurationSeconds >= @min");
            parameters.Add("@min", SqlDbType.Int).Value = min;
        }

        if (q.MaxSeconds is int max)
        {
            conditions.Add("DurationSeconds <= @max");
            parameters.Add("@max", SqlDbType.Int).Value = max;
        }

        if (q.Direction is Direction direction)
            conditions.Add(DirectionCondition(direction, n, parameters));

        if (!q.IncludeSystemAttempts && SystemCondition(n, parameters) is string system)
            conditions.Add($"NOT ({system})");

        return "WHERE " + string.Join(" AND ", conditions.Select(c => $"({c})"));
    }

    private static void AddNumbers(List<string> conditions, SqlParameterCollection parameters,
        IReadOnlyList<string?> typed, string prefix)
    {
        // Blank entries carry no number; a list of only blanks does not filter at all.
        var numbers = typed.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList();
        if (numbers.Count == 0) return;
        if (numbers.Count > CallQuery.MaxNumbers)
            throw new ArgumentException($"At most {CallQuery.MaxNumbers} numbers can be searched at once.");

        var names = new List<string>();
        foreach (var number in numbers.Where(x => x.Length <= NumberLength))
        {
            var name = prefix + names.Count;
            parameters.Add(name, SqlDbType.NVarChar, NumberLength).Value = number;
            names.Add(name);
        }

        if (names.Count == 0)
        {
            conditions.Add("1 = 0");
            return;
        }

        var list = string.Join(", ", names);
        conditions.Add($"Calling IN ({list}) OR OriginalCalled IN ({list}) OR FinalCalled IN ({list}) OR LastRedirect IN ({list})");
    }

    // Must agree with CallClassifier.GetDirection. Computed here so settings changes apply to old rows.
    private static string DirectionCondition(Direction direction, NumberingSettings n, SqlParameterCollection parameters)
    {
        parameters.Add("@digits", SqlDbType.Int).Value = n.InternalMaxDigits;

        var from = Internal("Calling");
        var conference =
            "(DATALENGTH(FinalCalled) > 2 AND LEFT(FinalCalled, 1) COLLATE Latin1_General_BIN2 = N'b' " +
            "AND SUBSTRING(FinalCalled, 2, 64) COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%')";
        var to = $"({conference} OR {Internal("FinalCalled")})";
        const string complete = "Calling <> N'' AND FinalCalled <> N''";

        return direction switch
        {
            Direction.Internal => $"{complete} AND {from} AND {to}",
            Direction.Outgoing => $"{complete} AND {from} AND NOT {to}",
            Direction.Incoming => $"{complete} AND NOT {from} AND {to}",
            Direction.Other => $"NOT ({complete}) OR (NOT {from} AND NOT {to})",
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };

        // DATALENGTH counts trailing spaces, which LEN would ignore; NVARCHAR uses two bytes a character.
        static string Internal(string column) =>
            $"(DATALENGTH({column}) BETWEEN 2 AND @digits * 2 AND {column} COLLATE Latin1_General_BIN2 NOT LIKE N'%[^0-9]%')";
    }

    // Must agree with CallClassifier.IsSystemAttempt.
    private static string? SystemCondition(NumberingSettings n, SqlParameterCollection parameters)
    {
        var sources = new List<string>();

        var i = 0;
        foreach (var number in n.SystemNumbers.Where(x => x.Length <= NumberLength))
        {
            var name = "@sys" + i++;
            parameters.Add(name, SqlDbType.NVarChar, NumberLength).Value = number;
            sources.Add($"Calling COLLATE Latin1_General_BIN2 = {name}");
        }

        i = 0;
        foreach (var pattern in n.SystemDevicePatterns.Where(p => !string.IsNullOrEmpty(p) && p != "*"))
        {
            var name = "@dev" + i++;
            var isPrefix = pattern.EndsWith('*');
            var value = isPrefix ? EscapeLike(pattern[..^1]) + "%" : pattern;
            parameters.Add(name, SqlDbType.NVarChar, 400).Value = value;
            sources.Add($"OrigDevice COLLATE Latin1_General_CI_AS {(isPrefix ? "LIKE" : "=")} {name}");
        }

        return sources.Count == 0
            ? null
            : $"({string.Join(" OR ", sources)}) AND (ConnectUtc IS NULL OR DurationSeconds = 0)";
    }

    private static string EscapeLike(string text) =>
        text.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
}
