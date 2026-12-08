using System.Globalization;
using System.Text.RegularExpressions;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;
using NovaCdr.Core.Time;

namespace NovaCdr;

/// <summary>A request the user can fix: the message is shown to them as it is.</summary>
public sealed class BadRequestException : Exception
{
    public BadRequestException(string message) : base(message) { }
}

/// <summary>Turns the query string of /api/calls into a <see cref="CallQuery"/>, or says what is wrong.</summary>
public static partial class CallRequest
{
    public const int DefaultPageSize = 100;
    public const int MaxPage = 100_000;

    public static CallQuery Parse(IQueryCollection query, ReportClock clock, NumberingSettings numbering)
    {
        var from = Text(query, "from");
        if (from.Length == 0) throw new BadRequestException("Enter a start date.");
        var to = Text(query, "to");

        (DateTime FromUtc, DateTime ToUtcExclusive) range;
        try { range = clock.DayRange(from, to.Length == 0 ? from : to); }
        catch (FormatException e) { throw new BadRequestException(e.Message); }

        var classifier = new CallClassifier(numbering);
        return new CallQuery(
            range.FromUtc, range.ToUtcExclusive,
            Numbers(query, "number", classifier),
            Numbers(query, "other", classifier),
            ParseDirection(Text(query, "direction")),
            ParseBool(Text(query, "answered"), "answered"),
            ParseSeconds(Text(query, "minSeconds"), "minSeconds"),
            ParseSeconds(Text(query, "maxSeconds"), "maxSeconds"),
            ParseBool(Text(query, "includeSystem"), "includeSystem") ?? false,
            ParsePage(Text(query, "page")),
            ParsePageSize(Text(query, "pageSize")));
    }

    private static string Text(IQueryCollection query, string name) => query[name].ToString().Trim();

    private static IReadOnlyList<string> Numbers(IQueryCollection query, string name, CallClassifier classifier)
    {
        var typed = string.Join(' ', query[name].Select(v => v ?? ""));
        var tokens = Separators().Split(typed).Where(t => t.Length > 0).ToList();
        if (tokens.Count == 0) return Array.Empty<string>();

        var forms = tokens.SelectMany(classifier.SearchForms).Distinct(StringComparer.Ordinal).ToList();
        if (forms.Count == 0) throw new BadRequestException($"'{typed}' contains no usable number.");
        if (forms.Count > CallQuery.MaxNumbers)
            throw new BadRequestException($"Search at most {CallQuery.MaxNumbers} numbers at once.");

        return forms;
    }

    private static Direction? ParseDirection(string text)
    {
        if (text.Length == 0) return null;
        if (Enum.TryParse<Direction>(text, ignoreCase: true, out var direction)
            && Enum.IsDefined(direction) && !int.TryParse(text, out _))
            return direction;

        throw new BadRequestException("direction must be internal, incoming, outgoing or other.");
    }

    private static bool? ParseBool(string text, string name) => text.ToLowerInvariant() switch
    {
        "" => null,
        "true" => true,
        "false" => false,
        _ => throw new BadRequestException($"{name} must be true or false.")
    };

    private static int? ParseSeconds(string text, string name)
    {
        if (text.Length == 0) return null;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return seconds;

        throw new BadRequestException($"{name} must be a whole number of seconds.");
    }

    private static int ParsePage(string text)
    {
        if (text.Length == 0) return 1;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page is >= 1 and <= MaxPage)
            return page;

        throw new BadRequestException($"page must be a number from 1 to {MaxPage}.");
    }

    private static int ParsePageSize(string text)
    {
        if (text.Length == 0) return DefaultPageSize;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 1)
            return Math.Min(size, CallQuery.MaxPageSize);

        throw new BadRequestException("pageSize must be a positive number.");
    }

    [GeneratedRegex(@"[\s,;]+")]
    private static partial Regex Separators();
}
