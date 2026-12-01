using System.Text;

namespace NovaEccPro.Data;

public sealed record ContactRow(string Number, string Name);

/// <summary>
/// Tolerant CSV/TSV reader for contact imports.
/// Column order is Number,Name; a header row is detected and may declare Name,Number instead.
/// </summary>
public static class ContactsCsv
{
    public static (List<ContactRow> Rows, int Invalid) Parse(string text)
    {
        var rows = new List<ContactRow>();
        var invalid = 0;

        if (string.IsNullOrWhiteSpace(text)) return (rows, 0);

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        char? delimiter = null;
        var swapped = false;
        var firstDataLine = true;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            delimiter ??= DetectDelimiter(line);
            var fields = Split(line, delimiter.Value);

            if (firstDataLine)
            {
                firstDataLine = false;

                if (LooksLikeHeader(fields, out var nameFirst))
                {
                    swapped = nameFirst;
                    continue;
                }
            }

            if (fields.Length < 2)
            {
                invalid++;
                continue;
            }

            var number = swapped ? fields[1].Trim() : fields[0].Trim();
            var name = swapped ? fields[0].Trim() : fields[1].Trim();

            if (number.Length == 0 || name.Length == 0)
            {
                invalid++;
                continue;
            }

            rows.Add(new ContactRow(number, name));
        }

        return (rows, invalid);
    }

    private static bool LooksLikeHeader(string[] fields, out bool nameFirst)
    {
        nameFirst = false;

        if (fields.Length < 2) return false;

        var first = fields[0].Trim().ToLowerInvariant();
        var second = fields[1].Trim().ToLowerInvariant();

        static bool IsNumber(string value) =>
            value is "number" or "caller" or "callernumber" or "callingnumber" or "caller_number" or "phone" or "extension";

        static bool IsName(string value) =>
            value is "name" or "phonename" or "displayname" or "display_name" or "callername" or "caller_name";

        if (IsNumber(first) && IsName(second)) return true;
        if (IsName(first) && IsNumber(second))
        {
            nameFirst = true;
            return true;
        }

        return false;
    }

    private static char DetectDelimiter(string line)
    {
        if (line.Contains('\t')) return '\t';
        if (line.Contains(';') && !line.Contains(',')) return ';';
        return ',';
    }

    private static string[] Split(string line, char delimiter)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];

            if (inQuotes)
            {
                if (character == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(character);
                }
            }
            else if (character == '"')
            {
                inQuotes = true;
            }
            else if (character == delimiter)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(character);
            }
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }
}
