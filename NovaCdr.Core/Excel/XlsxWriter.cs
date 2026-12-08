using System.Globalization;
using System.IO.Compression;
using System.Text;
using NovaCdr.Core.Data;

namespace NovaCdr.Core.Excel;

/// <summary>One cell of an exported sheet: text or a number, never both.</summary>
public readonly struct SheetCell
{
    private readonly double _number;

    private SheetCell(bool isNumber, string value, double number)
    {
        IsNumber = isNumber;
        Value = value;
        _number = number;
    }

    public bool IsNumber { get; }

    /// <summary>The text of a text cell; empty for a number.</summary>
    public string Value { get; }

    /// <summary>The value of a number cell; zero for text.</summary>
    public double AsNumber => _number;

    public static SheetCell Text(string? value) => new(false, value ?? "", 0);

    public static SheetCell Number(double value) => new(true, "", value);
}

/// <summary>A column of the exported sheet: its header and its width in characters.</summary>
public sealed record SheetColumn(string Header, double Width);

/// <summary>
/// Writes one worksheet as a complete .xlsx file, one row at a time, so a result of any size
/// needs constant memory. Strings are inline; there is no shared-strings table to fill first.
/// </summary>
public static class XlsxWriter
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

    private const string ContentTypes = Declaration +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
        "</Types>";

    private const string RootRels = Declaration +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
        "</Relationships>";

    private const string WorkbookRels = Declaration +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
        "</Relationships>";

    // Two cell formats: 0 is normal text, 1 is the bold header row.
    private const string Styles = Declaration +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
        "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
        "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";

    private const int FlushAt = 64 * 1024;

    /// <summary>Writes the workbook to <paramref name="output"/>; the rows are read as they are written.</summary>
    public static async Task WriteAsync(Stream output, string sheetName, IReadOnlyList<SheetColumn> columns,
        IAsyncEnumerable<IReadOnlyList<SheetCell>> rows, CancellationToken ct)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        await WriteEntryAsync(zip, "[Content_Types].xml", ContentTypes, ct);
        await WriteEntryAsync(zip, "_rels/.rels", RootRels, ct);
        await WriteEntryAsync(zip, "xl/workbook.xml", Workbook(sheetName), ct);
        await WriteEntryAsync(zip, "xl/_rels/workbook.xml.rels", WorkbookRels, ct);
        await WriteEntryAsync(zip, "xl/styles.xml", Styles, ct);

        var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
        await using var body = sheet.Open();
        await using var writer = new StreamWriter(body, Utf8, FlushAt);

        var buffer = new StringBuilder(FlushAt);
        buffer.Append(Declaration)
            .Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">")
            .Append("<sheetViews><sheetView workbookViewId=\"0\">")
            .Append("<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>")
            .Append("<selection pane=\"bottomLeft\" activeCell=\"A2\" sqref=\"A2\"/>")
            .Append("</sheetView></sheetViews><sheetFormatPr defaultRowHeight=\"15\"/><cols>");

        for (var i = 0; i < columns.Count; i++)
        {
            buffer.Append("<col min=\"").Append(i + 1).Append("\" max=\"").Append(i + 1)
                .Append("\" width=\"").Append(Columns.Width(columns[i].Width))
                .Append("\" customWidth=\"1\"/>");
        }

        buffer.Append("</cols><sheetData>");
        AppendRow(buffer, columns.Select(c => SheetCell.Text(c.Header)).ToArray(), 1, header: true);

        var number = 1;
        await foreach (var row in rows.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested();
            number++;
            AppendRow(buffer, row, number, header: false);
            if (buffer.Length >= FlushAt) await FlushAsync(writer, buffer, ct);
        }

        buffer.Append("</sheetData></worksheet>");
        await FlushAsync(writer, buffer, ct);
        await writer.FlushAsync(ct);
    }

    private static async Task FlushAsync(StreamWriter writer, StringBuilder buffer, CancellationToken ct)
    {
        await writer.WriteAsync(buffer, ct);
        buffer.Clear();
        await writer.FlushAsync(ct);
    }

    private static void AppendRow(StringBuilder buffer, IReadOnlyList<SheetCell> cells, int number, bool header)
    {
        buffer.Append("<row r=\"").Append(number).Append("\">");
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            buffer.Append("<c r=\"").Append(Columns.Name(i)).Append(number).Append('"');
            if (header) buffer.Append(" s=\"1\"");

            if (cell.IsNumber)
            {
                buffer.Append("><v>").Append(cell.AsNumber.ToString(CultureInfo.InvariantCulture)).Append("</v></c>");
                continue;
            }

            // The same protection the extension CSV export uses, so a name that looks like a
            // formula is stored as text and Excel never runs it.
            var text = ExtensionCsv.Protect(cell.Value);
            if (text.Length == 0)
            {
                buffer.Append("/>");
                continue;
            }

            buffer.Append(" t=\"inlineStr\"><is><t xml:space=\"preserve\">");
            AppendEscaped(buffer, text);
            buffer.Append("</t></is></c>");
        }

        buffer.Append("</row>");
    }

    /// <summary>XML text: the five special cases, a carriage return kept as a reference, and no invalid characters.</summary>
    private static void AppendEscaped(StringBuilder buffer, string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '&': buffer.Append("&amp;"); continue;
                case '<': buffer.Append("&lt;"); continue;
                case '>': buffer.Append("&gt;"); continue;
                case '\r': buffer.Append("&#13;"); continue;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    buffer.Append(c).Append(text[i + 1]);
                    i++;
                }

                continue; // an unpaired surrogate cannot be written
            }

            if (char.IsLowSurrogate(c)) continue;
            if (c < 0x20 && c != '\t' && c != '\n') continue;
            if (c is '\uFFFE' or '\uFFFF') continue;

            buffer.Append(c);
        }
    }

    private static async Task WriteEntryAsync(ZipArchive zip, string name, string text, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        await using var stream = entry.Open();
        await stream.WriteAsync(Utf8.GetBytes(text), ct);
    }

    private static string Workbook(string sheetName) => Declaration +
        "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
        "<sheets><sheet name=\"" + Escape(SafeSheetName(sheetName)) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
        "</workbook>";

    private static string SafeSheetName(string name)
    {
        var cleaned = new string(name.Where(c => c is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "Sheet1";
        return cleaned.Length <= 31 ? cleaned : cleaned[..31];
    }

    private static string Escape(string text)
    {
        var buffer = new StringBuilder(text.Length);
        AppendEscaped(buffer, text);
        return buffer.ToString();
    }

    /// <summary>A1-style column names: A..Z, AA..AZ, BA...</summary>
    private static class Columns
    {
        public static string Name(int index)
        {
            var name = "";
            for (var n = index + 1; n > 0; n = (n - 1) / 26)
                name = (char)('A' + (n - 1) % 26) + name;
            return name;
        }

        public static string Width(double width) => width.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
