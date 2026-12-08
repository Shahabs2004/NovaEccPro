using System.Globalization;
using NovaCdr.Core.Time;

namespace NovaCdr.Tests;

public class ReportClockTests
{
    private static ReportClock Clock(string zone, CalendarKind kind) =>
        new(TimeZoneInfo.FindSystemTimeZoneById(zone), kind);

    private static ReportClock Tehran() => Clock("Asia/Tehran", CalendarKind.Jalali);

    private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0) =>
        new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Fact]
    public void FormatsJalali() =>
        Assert.Equal("1405/09/14 06:31:00", Tehran().Format(Utc(2026, 12, 5, 3, 1)));

    [Fact]
    public void DayRangeIsLocalMidnight()
    {
        var range = Tehran().DayRange("1405/09/14", "1405/09/14");
        Assert.Equal(Utc(2026, 12, 4, 20, 30), range.FromUtc);
        Assert.Equal(Utc(2026, 12, 5, 20, 30), range.ToUtcExclusive);
        Assert.Equal(DateTimeKind.Utc, range.FromUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, range.ToUtcExclusive.Kind);
    }

    [Fact]
    public void IncludesLeapDay()
    {
        var range = Tehran().DayRange("1403/12/30", "1403/12/30");
        Assert.Equal(TimeSpan.FromHours(24), range.ToUtcExclusive - range.FromUtc);
    }

    [Fact]
    public void RejectsInvalidDay() =>
        Assert.Throws<FormatException>(() => Tehran().DayRange("1404/12/30", "1404/12/30"));

    [Fact]
    public void AcceptsPersianDigits() =>
        Assert.Equal(
            Tehran().DayRange("1405/09/14", "1405/09/14"),
            Tehran().DayRange(" ۱۴۰۵/۰۹/۱۴ ", "۱۴۰۵/۹/۱۴"));

    [Fact]
    public void AcceptsArabicIndicDigits() =>
        Assert.Equal(
            Tehran().DayRange("1405/09/14", "1405/09/14"),
            Tehran().DayRange("١٤٠٥/٠٩/١٤", "١٤٠٥/٠٩/١٤"));

    [Fact]
    public void RejectsReversedRange() =>
        Assert.Throws<FormatException>(() => Tehran().DayRange("1405/09/15", "1405/09/14"));

    [Fact]
    public void RejectsMalformedInput()
    {
        foreach (var bad in new[] { null, "", "  ", "1405-09-14", "1405/09", "05/09/14", "1405/009/14", "1405/+9/14", "abcd/ef/gh", "0000/01/01" })
            Assert.Throws<FormatException>(() => Tehran().DayRange(bad!, "1405/09/14"));
    }

    [Fact]
    public void HandlesDaylightSaving()
    {
        var range = Clock("Europe/London", CalendarKind.Gregorian).DayRange("2026/03/29", "2026/03/29");
        Assert.Equal(TimeSpan.FromHours(23), range.ToUtcExclusive - range.FromUtc);
    }

    [Fact]
    public void AutumnDayHas25Hours()
    {
        var range = Clock("Europe/London", CalendarKind.Gregorian).DayRange("2026/10/25", "2026/10/25");
        Assert.Equal(TimeSpan.FromHours(25), range.ToUtcExclusive - range.FromUtc);
    }

    [Fact]
    public void SkippedMidnight()
    {
        var range = Clock("America/Havana", CalendarKind.Gregorian).DayRange("2026/03/08", "2026/03/08");
        Assert.Equal(Utc(2026, 3, 8, 5), range.FromUtc);
    }

    [Fact]
    public void RepeatedMidnight()
    {
        var range = Clock("America/Havana", CalendarKind.Gregorian).DayRange("2026/11/01", "2026/11/01");
        Assert.Equal(Utc(2026, 11, 1, 4), range.FromUtc);
    }

    [Fact]
    public void IgnoresThreadCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fa-IR");
            Assert.Equal("2026/12/05 03:01:00", Clock("UTC", CalendarKind.Gregorian).Format(Utc(2026, 12, 5, 3, 1)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void RejectsLocalKind() =>
        Assert.Throws<ArgumentException>(() => Tehran().Format(new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Local)));

    [Fact]
    public void TreatsUnspecifiedAsUtc() =>
        Assert.Equal("1405/09/14 06:31:00", Tehran().Format(new DateTime(2026, 12, 5, 3, 1, 0)));

    [Fact]
    public void OutOfRangeYear_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => Tehran().DayRange("9999/01/01", "9999/01/01"));

    [Fact]
    public void LastSupportedDay_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => Clock("UTC", CalendarKind.Gregorian).DayRange("9999/12/31", "9999/12/31"));
}
