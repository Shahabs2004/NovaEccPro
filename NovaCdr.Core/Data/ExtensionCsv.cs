using System.Text;

namespace NovaCdr.Core.Data;

/// <summary>A problem in an extension CSV file, with the line it is on.</summary>
public sealed class CsvFormatException : FormatException
{
    public int Line { get; }

    public CsvFormatException(int line, string message) : base($"Line {line}: {message}") => Line = line;
}

/// <summary>
/// Reads and writes the extension directory as CSV: <c>dn,name,department,kind,label,destination</c>.
/// A file is accepted whole or not at all. The export protects against spreadsheet formulas.
/// </summary>
public static class ExtensionCsv
{
    private static readonly string[] Header = { "dn", "name", "department", "kind", "label", "destination" };
    // A spreadsheet runs any cell that starts with one of these, after any apostrophes.
    private const string FormulaStarts = "=+-@\t\r\n";

    /// <summary>
    /// The first row names the columns (any order, any case; only <c>dn</c> is required). A leading byte
    /// order mark, blank lines and Persian or Arabic-Indic digits in numbers are accepted.
    /// </summary>
    public static IReadOnlyList<Extension> Parse(TextReader reader, ExtensionSource source)
    {
        var text = reader.ReadToEnd();
        if (text.Contains('\uFFFD'))
            throw new CsvFormatException(LineOf(text, text.IndexOf('\uFFFD')),
                "The file has characters that are not valid UTF-8. Save it as CSV UTF-8 and try again.");

        var records = ReadRecords(text);
        if (records.Count == 0) throw new CsvFormatException(1, "The file is empty.");

        var (headerLine, header) = records[0];
        var column = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
            column.TryAdd(header[i].Trim(), i);

        if (!column.ContainsKey("dn"))
            throw new CsvFormatException(headerLine, "The first row must name the columns and include 'dn'.");

        string Cell(List<string> fields, string name) =>
            column.TryGetValue(name, out var i) && i < fields.Count ? fields[i] : "";

        var rows = new List<Extension>();
        var lineOfDn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (line, fields) in records.Skip(1))
        {
            if (fields.Count > header.Count && fields.Skip(header.Count).Any(f => f.Trim().Length > 0))
                throw new CsvFormatException(line, "The row has more values than the header has columns.");

            var row = new Extension(
                Digits(Unprotect(Cell(fields, "dn")).Trim()),
                Unprotect(Cell(fields, "name")).Trim(),
                Unprotect(Cell(fields, "department")).Trim(),
                ExtensionKinds.Normalize(Cell(fields, "kind")),
                Unprotect(Cell(fields, "label")).Trim(),
                Digits(Unprotect(Cell(fields, "destination")).Trim()),
                source);

            if (ExtensionRules.Problem(row) is string problem) throw new CsvFormatException(line, problem);
            if (lineOfDn.TryGetValue(row.Dn, out var first))
                throw new CsvFormatException(line, $"The number {row.Dn} is also on line {first}.");

            lineOfDn[row.Dn] = line;
            rows.Add(row);
        }

        return rows;
    }

    public static void Write(TextWriter writer, IEnumerable<Extension> rows)
    {
        writer.Write(string.Join(",", Header) + "\r\n");
        foreach (var row in rows)
        {
            writer.Write(string.Join(",",
                Cell(row.Dn), Cell(row.Name), Cell(row.Department), Cell(row.Kind), Cell(row.Label), Cell(row.Destination)));
            writer.Write("\r\n");
        }
    }

    /// <summary>
    /// Text that starts like a formula (after any apostrophes) gets one more leading apostrophe,
    /// which <see cref="Parse"/> takes off again, so every value survives a round trip. The Excel
    /// export uses this same rule, so there is only one definition of what needs protecting.
    /// </summary>
    public static string Protect(string value) => NeedsProtection(value) ? "'" + value : value;

    private static string Unprotect(string value) =>
        value.Length > 1 && value[0] == '\'' && NeedsProtection(value[1..]) ? value[1..] : value;

    private static bool NeedsProtection(string value)
    {
        var i = 0;
        while (i < value.Length && value[i] == '\'') i++;
        return i < value.Length && FormulaStarts.Contains(value[i]);
    }

    private static string Cell(string value)
    {
        value = Protect(value);
        var quote = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
                    || value.StartsWith(' ') || value.EndsWith(' ');
        return quote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    /// <summary>Persian (۰-۹) and Arabic-Indic (٠-٩) digits become 0-9.</summary>
    private static string Digits(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
            result.Append(c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰'))
                : c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠'))
                : c);
        return result.ToString();
    }

    private static int LineOf(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index; i++)
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))) line++;
        return line;
    }

    /// <summary>Splits RFC 4180 text into records with their first line number. Blank lines are skipped.</summary>
    private static List<(int Line, List<string> Fields)> ReadRecords(string text)
    {
        var records = new List<(int, List<string>)>();
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];

        var fields = new List<string>();
        var field = new StringBuilder();
        var line = 1;
        var recordLine = 1;
        var inQuotes = false;
        var quoted = false; // the current field started with a quote

        void EndRecord()
        {
            fields.Add(field.ToString());
            var blank = fields.Count == 1 && fields[0].Trim().Length == 0 && !quoted;
            if (!blank) records.Add((recordLine, fields));
            fields = new List<string>();
            field.Clear();
            quoted = false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else
                {
                    if (c == '\n') line++;
                    field.Append(c);
                }
            }
            else if (c == '"' && field.Length == 0 && !quoted)
            {
                inQuotes = true;
                quoted = true;
            }
            else if (c == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
                quoted = false;
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndRecord();
                line++;
                recordLine = line;
            }
            else field.Append(c);
        }

        if (inQuotes) throw new CsvFormatException(recordLine, "A quoted value is not closed.");
        if (field.Length > 0 || fields.Count > 0 || quoted) EndRecord();

        return records;
    }
}
