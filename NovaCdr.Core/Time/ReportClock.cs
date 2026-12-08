using System.Globalization;

namespace NovaCdr.Core.Time;

public enum CalendarKind { Gregorian, Jalali }

/// <summary>Converts between stored UTC times and dates in the configured time zone and calendar.</summary>
public sealed class ReportClock
{
    private readonly TimeZoneInfo _zone;
    private readonly Calendar _calendar;

    public ReportClock(TimeZoneInfo zone, CalendarKind calendar)
    {
        _zone = zone ?? throw new ArgumentNullException(nameof(zone));
        _calendar = calendar switch
        {
            CalendarKind.Gregorian => new GregorianCalendar(),
            CalendarKind.Jalali => new PersianCalendar(),
            _ => throw new ArgumentOutOfRangeException(nameof(calendar))
        };
    }

    public string Format(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Local)
            throw new ArgumentException("Expected a UTC time.", nameof(utc));

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone);

        return string.Create(CultureInfo.InvariantCulture,
            $"{_calendar.GetYear(local):0000}/{_calendar.GetMonth(local):00}/{_calendar.GetDayOfMonth(local):00} {local.Hour:00}:{local.Minute:00}:{local.Second:00}");
    }

    /// <summary>The UTC range covering the local days <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public (DateTime FromUtc, DateTime ToUtcExclusive) DayRange(string from, string to)
    {
        var first = ParseDay(from);
        var last = ParseDay(to);
        if (last < first)
            throw new FormatException("The end date is before the start date.");

        try
        {
            return (StartOfDayUtc(first), StartOfDayUtc(last.AddDays(1)));
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new FormatException("The date is outside the supported range.");
        }
    }

    private DateTime ParseDay(string text)
    {
        var parts = (text ?? string.Empty).Trim().Split('/');
        if (parts.Length != 3
            || !TryNumber(parts[0], 4, 4, out var year)
            || !TryNumber(parts[1], 1, 2, out var month)
            || !TryNumber(parts[2], 1, 2, out var day))
        {
            throw new FormatException($"'{text}' is not a date in the form yyyy/MM/dd.");
        }

        try
        {
            return _calendar.ToDateTime(year, month, day, 0, 0, 0, 0);
        }
        catch (ArgumentException)
        {
            throw new FormatException($"'{text}' is not a valid date in this calendar.");
        }
    }

    private static bool TryNumber(string text, int minDigits, int maxDigits, out int value)
    {
        value = 0;
        if (text.Length < minDigits || text.Length > maxDigits) return false;

        foreach (var c in text)
        {
            int digit;
            if (c is >= '0' and <= '9') digit = c - '0';
            else if (c is >= '۰' and <= '۹') digit = c - '۰';     // Persian
            else if (c is >= '٠' and <= '٩') digit = c - '٠';     // Arabic-Indic
            else return false;

            value = value * 10 + digit;
        }

        return true;
    }

    private DateTime StartOfDayUtc(DateTime midnight)
    {
        var local = DateTime.SpecifyKind(midnight, DateTimeKind.Unspecified);

        // Daylight saving can skip midnight: take the first time that exists.
        while (_zone.IsInvalidTime(local))
            local = local.AddMinutes(1);

        // It can also repeat midnight: the larger offset is the earlier instant.
        var offset = _zone.IsAmbiguousTime(local)
            ? _zone.GetAmbiguousTimeOffsets(local).Max()
            : _zone.GetUtcOffset(local);

        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }
}
