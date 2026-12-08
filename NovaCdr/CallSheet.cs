using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Excel;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

/// <summary>The columns of the Excel export: the same fields as a row of the call list, same order.</summary>
public static class CallSheet
{
    public static IReadOnlyList<SheetColumn> Columns { get; } = new SheetColumn[]
    {
        new("Time", 20),
        new("Calling", 16),
        new("Calling name", 22),
        new("Calling department", 18),
        new("Original called", 16),
        new("Original called name", 22),
        new("Final called", 16),
        new("Final called name", 22),
        new("Final called department", 18),
        new("Last redirect", 16),
        new("Last redirect name", 22),
        new("Direction", 11),
        new("Kind", 11),
        new("Duration (s)", 11),
        new("Duration", 11),
        new("Answered", 9),
        new("Forwarded", 10),
        new("Conference", 11),
        new("System attempt", 14),
        new("Calling user", 18),
        new("Called user", 18),
        new("Call", 24)
    };

    /// <summary>One row, in the order of <see cref="Columns"/> and with the values the page shows.</summary>
    public static IReadOnlyList<SheetCell> Cells(CdrRecord r, ReportClock clock, CallClassifier classifier,
        Extension? calling, Extension? original, Extension? called, Extension? redirect)
    {
        var span = TimeSpan.FromSeconds(r.DurationSeconds);
        return new[]
        {
            SheetCell.Text(clock.Format(r.OriginationUtc)),
            SheetCell.Text(r.Calling),
            SheetCell.Text(calling?.Name ?? ""),
            SheetCell.Text(calling?.Department ?? ""),
            SheetCell.Text(r.OriginalCalled),
            SheetCell.Text(original?.Name ?? ""),
            SheetCell.Text(r.FinalCalled),
            SheetCell.Text(called?.Name ?? ""),
            SheetCell.Text(called?.Department ?? ""),
            SheetCell.Text(r.LastRedirect),
            SheetCell.Text(redirect?.Name ?? ""),
            SheetCell.Text(classifier.GetDirection(r.Calling, r.FinalCalled).ToString()),
            SheetCell.Text(called?.Kind ?? ""),
            SheetCell.Number(r.DurationSeconds),
            SheetCell.Text($"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"),
            SheetCell.Text(r.ConnectUtc is not null ? "Yes" : "No"),
            SheetCell.Text(classifier.IsForwarded(r) ? "Yes" : "No"),
            SheetCell.Text(classifier.IsConference(r) ? "Yes" : "No"),
            SheetCell.Text(classifier.IsSystemAttempt(r) ? "Yes" : "No"),
            SheetCell.Text(r.CallingUser),
            SheetCell.Text(r.CalledUser),
            SheetCell.Text($"{r.ClusterId}-{r.CallManagerId}-{r.CallId}")
        };
    }
}
