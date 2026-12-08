using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using NovaCdr.Core.Excel;

namespace NovaCdr.Tests;

public class XlsxWriterTests
{
    private static readonly SheetColumn[] Columns = { new("Name", 20), new("Seconds", 10) };

    private sealed record Cell(string Text, string? Type);

    private static async IAsyncEnumerable<IReadOnlyList<SheetCell>> Rows(params SheetCell[][] rows)
    {
        foreach (var row in rows)
        {
            await Task.Yield();
            yield return row;
        }
    }

    private static async Task<byte[]> Build(params SheetCell[][] rows)
    {
        using var buffer = new MemoryStream();
        await XlsxWriter.WriteAsync(buffer, "Calls", Columns, Rows(rows), CancellationToken.None);
        return buffer.ToArray();
    }

    private static SheetCell Text(string value) => SheetCell.Text(value);

    private static SheetCell Number(int value) => SheetCell.Number(value);

    private static string SheetXml(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static async Task<List<List<Cell>>> SheetAsync(byte[] file)
    {
        var document = XDocument.Parse(SheetXml(file));
        var ns = document.Root!.Name.Namespace;

        var rows = new List<List<Cell>>();
        foreach (var row in document.Descendants(ns + "row"))
        {
            var cells = new List<Cell>();
            foreach (var c in row.Elements(ns + "c"))
            {
                var type = (string?)c.Attribute("t");
                var text = type == "inlineStr"
                    ? (string?)c.Element(ns + "is")?.Element(ns + "t") ?? ""
                    : (string?)c.Element(ns + "v") ?? "";
                cells.Add(new Cell(text, type));
            }

            rows.Add(cells);
        }

        return rows;
    }

    [Fact]
    public async Task FileIsAValidZipWithEverySpreadsheetPart()
    {
        var file = await Build(new[] { Text("a"), Number(1) });

        using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        Assert.NotNull(zip.GetEntry("_rels/.rels"));
        Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        Assert.NotNull(zip.GetEntry("xl/_rels/workbook.xml.rels"));
        Assert.NotNull(zip.GetEntry("xl/styles.xml"));
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
    }

    [Fact]
    public async Task HeaderRowComesFirstAndIsFrozen()
    {
        var file = await Build(new[] { Text("a"), Number(1) });

        var document = XDocument.Parse(SheetXml(file));
        var ns = document.Root!.Name.Namespace;
        var pane = document.Descendants(ns + "pane").Single();

        Assert.Equal("1", (string?)pane.Attribute("ySplit"));
        Assert.Equal("frozen", (string?)pane.Attribute("state"));
        Assert.Equal(new[] { "Name", "Seconds" }, (await SheetAsync(file))[0].Select(c => c.Text).ToArray());
    }

    [Fact]
    public async Task EveryRowIsWrittenUnderTheHeader()
    {
        var sheet = await SheetAsync(await Build(
            new[] { Text("a"), Number(1) },
            new[] { Text("b"), Number(2) },
            new[] { Text("c"), Number(3) }));

        Assert.Equal(4, sheet.Count);
        Assert.Equal(new[] { "b", "2" }, sheet[2].Select(c => c.Text).ToArray());
        Assert.Equal("c", sheet[3][0].Text);
    }

    [Fact]
    public async Task PersianTextKeepsItsExactCodePoints()
    {
        const string name = "کاربر آزمایشی";
        var sheet = await SheetAsync(await Build(new[] { Text(name), Number(1) }));

        Assert.Equal(name, sheet[1][0].Text);
        Assert.Equal("1705,1575,1585,1576,1585,32,1570,1586,1605,1575,1740,1588,1740",
            string.Join(",", sheet[1][0].Text.Select(c => (int)c)));
    }

    [Theory]
    [InlineData("=SUM(A1)")]
    [InlineData("+49 123")]
    [InlineData("-1")]
    [InlineData("@cmd")]
    [InlineData("\tTabbed")]
    [InlineData("\rCarriage")]
    public async Task TextThatStartsLikeAFormulaIsStoredAsText(string value)
    {
        var sheet = await SheetAsync(await Build(new[] { Text(value), Number(1) }));

        Assert.Equal("'" + value, sheet[1][0].Text);
    }

    [Fact]
    public async Task SpecialAndControlCharactersDoNotCorruptTheFile()
    {
        const string value = "A & B < C > \"D\" 'E' \u0001\u0007";
        var sheet = await SheetAsync(await Build(new[] { Text(value), Number(1) }));

        Assert.Equal("A & B < C > \"D\" 'E' ", sheet[1][0].Text);
    }

    [Fact]
    public async Task DurationsAreNumericCells()
    {
        var sheet = await SheetAsync(await Build(new[] { Text("a"), Number(3725) }));

        Assert.Null(sheet[1][1].Type);
        Assert.Equal(3725d, double.Parse(sheet[1][1].Text, CultureInfo.InvariantCulture));
        Assert.Equal("inlineStr", sheet[1][0].Type);
    }
}
