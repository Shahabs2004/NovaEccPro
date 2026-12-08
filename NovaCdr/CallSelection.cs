using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

/// <summary>
/// The call query one request asks for, worked out the same way for the list and for the Excel
/// export so the two can never disagree: the dates and filters from the query string, the name and
/// department expansion into numbers, and the rule that a name matching no number matches no call.
/// </summary>
public sealed record CallSelection(CallQuery Query, bool MatchesNothing)
{
    public static async Task<CallSelection> PrepareAsync(IQueryCollection query, NumberingSettings numbering,
        ReportClock clock, IExtensionSource extensions, CancellationToken ct)
    {
        var parsed = CallRequest.Parse(query, clock, numbering);

        var name = query["name"].ToString().Trim();
        var department = query["department"].ToString().Trim();
        if (name.Length == 0 && department.Length == 0) return new CallSelection(parsed, false);

        var found = await extensions.FindDnsAsync(
            name.Length == 0 ? null : name, department.Length == 0 ? null : department,
            CallQuery.MaxNumbers + 1, ct);
        if (found.Count > CallQuery.MaxNumbers) throw TooManyNumbers();

        var numbers = parsed.Numbers.Concat(found).Distinct(StringComparer.Ordinal).ToList();
        if (numbers.Count > CallQuery.MaxNumbers) throw TooManyNumbers();

        return new CallSelection(parsed with { Numbers = numbers }, found.Count == 0 && numbers.Count == 0);
    }

    private static BadRequestException TooManyNumbers() => new(
        $"That matches more than {CallQuery.MaxNumbers} numbers. Narrow the name, department or number filter.");
}
