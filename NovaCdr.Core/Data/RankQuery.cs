using NovaCdr.Core.Numbering;

namespace NovaCdr.Core.Data;

/// <summary>Parameters for the rankings report: a date range, which party to rank by, and how.</summary>
public sealed record RankQuery(
    DateTime FromUtc,
    DateTime ToUtcExclusive,
    string By = "callers",
    string Metric = "calls",
    Direction? Direction = null,
    int Top = 20)
{
    public const int MaxTop = 100;
    public const int MinTop = 1;
}