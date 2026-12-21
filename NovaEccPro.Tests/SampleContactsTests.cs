using NovaEccPro.Data;

namespace NovaEccPro.Tests;

public class SampleContactsTests
{
    private const int FakeRangeStart = 1000;
    private const int FakeRangeEnd = 1099;

    private static string FindSampleFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "NovaEccPro", "wwwroot", "sample-contacts.csv");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException("NovaEccPro/wwwroot/sample-contacts.csv not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void SampleContacts_UseOnlyFakeNumbers_AndAllRowsParse()
    {
        var text = File.ReadAllText(FindSampleFile());
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Where(line => line.Trim().Length > 0)
            .ToList();

        Assert.Equal("Number,Name", lines[0]);
        var dataLineCount = lines.Count - 1;

        var (rows, invalid) = ContactsCsv.Parse(text);

        Assert.Equal(0, invalid);
        Assert.Equal(dataLineCount, rows.Count);
        Assert.InRange(rows.Count, 3, 5);

        var outside = rows.Count(row =>
            !int.TryParse(row.Number, out var number) || number < FakeRangeStart || number > FakeRangeEnd);
        Assert.True(outside == 0, $"{outside} row(s) have a number outside the fake range {FakeRangeStart}-{FakeRangeEnd}.");
    }
}
