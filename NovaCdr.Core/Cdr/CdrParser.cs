using Microsoft.VisualBasic.FileIO;
using System.Globalization;

namespace NovaCdr.Core.Cdr;

public class CdrFormatException : FormatException
{
    public int Line { get; }
    public int LineNumber => Line;

    public CdrFormatException(int line, string message)
        : base($"Line {line}: {message}")
    {
        Line = line;
    }
}

public static class CdrParser
{
    private static readonly string[] RequiredColumns = { "pkid" };

    public static IReadOnlyList<CdrRecord> Parse(TextReader reader)
    {
        var records = new List<CdrRecord>();

        using var parser = new TextFieldParser(reader)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false,
        };
        parser.SetDelimiters(",");

        // Header row.
        string[]? header = parser.ReadFields();
        if (header is null)
            throw new CdrFormatException(1, "missing header row");

        int headerLine = 1;
        // Map header name -> index (case-insensitive, trimmed).
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Length; i++)
        {
            string name = header[i].Trim();
            if (name.Length == 0) continue;
            if (!index.ContainsKey(name))
                index[name] = i;
        }

        foreach (string req in RequiredColumns)
        {
            if (!index.ContainsKey(req))
                throw new CdrFormatException(headerLine, $"missing required column '{req}'");
        }

        int expectedCount = header.Length;

        // Optional data-type row.
        // Peek by reading; if it looks like a type row, skip it.
        // We'll read rows in a loop and handle skipping inside.

        int rowNumber = headerLine; // last consumed physical line
        while (true)
        {
            int startingLine = (int)parser.LineNumber;
            string[]? fields = parser.ReadFields();
            if (fields is null)
                break;

            rowNumber = startingLine;

            // Skip blank lines.
            if (fields.Length == 1 && string.IsNullOrWhiteSpace(fields[0]) && fields.Length <= expectedCount)
            {
                // Could be a blank trailing line; if all empty, skip.
                if (fields.All(f => string.IsNullOrWhiteSpace(f)))
                    continue;
            }

            // Optional data-type row: first two cells are type keywords.
            if (fields.Length >= 2 &&
                IsTypeKeyword(fields[0]) && IsTypeKeyword(fields[1]))
            {
                continue;
            }

            if (fields.Length < expectedCount)
            {
                throw new CdrFormatException(startingLine, "row has fewer fields than header");
            }

            // cdrRecordType filter: skip CMR / non-CDR rows (type 2).
            string recordType = GetField(fields, index, "cdrRecordType");
            if (recordType.Trim() == "2")
                continue;

            // Also skip if record type present and not 1? Keep permissive: only skip 2.

            var rec = BuildRecord(fields, index, startingLine);
            records.Add(rec);
        }

        return records;
    }

    private static bool IsTypeKeyword(string s)
    {
        string t = s.Trim().ToUpperInvariant();
        return t is "INTEGER" or "VARCHAR" or "CHAR" or "DATETIME" or "UNIQUEIDENTIFIER" or "TEXT" or "FLOAT" or "BIGINT" or "SMALLINT";
    }

    private static string GetField(string[] fields, Dictionary<string, int> index, string name, string fallback = "")
    {
        if (index.TryGetValue(name, out int i))
        {
            if (i < fields.Length)
                return fields[i];
        }
        // Try common fallbacks.
        return fallback;
    }

    private static string GetFieldAny(string[] fields, Dictionary<string, int> index, params string[] names)
    {
        foreach (string n in names)
        {
            if (index.TryGetValue(n, out int i) && i < fields.Length)
                return fields[i];
        }
        return string.Empty;
    }

    private static int GetInt(string[] fields, Dictionary<string, int> index, params string[] names)
    {
        string v = GetFieldAny(fields, index, names).Trim();
        if (v.Length == 0) return 0;
        if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r))
            return r;
        // Some fields may be non-numeric; default 0.
        return 0;
    }

    private static long GetLong(string[] fields, Dictionary<string, int> index, params string[] names)
    {
        string v = GetFieldAny(fields, index, names).Trim();
        if (v.Length == 0) return 0;
        if (long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r))
            return r;
        return 0;
    }

    private static DateTime Epoch(long seconds)
    {
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    private static DateTime? GetConnect(string[] fields, Dictionary<string, int> index)
    {
        long v = GetLong(fields, index, "dateTimeConnect");
        if (v == 0) return null;
        return Epoch(v);
    }

    private static string GetUser(string[] fields, Dictionary<string, int> index, params string[] names)
    {
        string v = GetFieldAny(fields, index, names);
        if (v == "\\ ") return string.Empty;
        return v;
    }

    private static CdrRecord BuildRecord(string[] fields, Dictionary<string, int> index, int line)
    {
        string clusterId = GetFieldAny(fields, index, "globalCallId_ClusterID", "globalCallID_ClusterID", "globalCallId_ClusterId");
        string pkid = GetFieldAny(fields, index, "pkid");
        int callManagerId = GetInt(fields, index, "globalCallID_callManagerId", "globalCallId_callManagerId");
        long callId = GetLong(fields, index, "globalCallID_callId", "globalCallId_callId");

        long origEpoch = GetLong(fields, index, "dateTimeOrigination");
        DateTime originationUtc = origEpoch == 0 ? DateTime.MinValue : Epoch(origEpoch);

        DateTime? connectUtc = GetConnect(fields, index);

        long discEpoch = GetLong(fields, index, "dateTimeDisconnect");
        DateTime disconnectUtc = discEpoch == 0 ? DateTime.MinValue : Epoch(discEpoch);

        int duration = GetInt(fields, index, "duration");

        string calling = GetFieldAny(fields, index, "callingPartyNumber");
        string originalCalled = GetFieldAny(fields, index, "originalCalledPartyNumber");
        string finalCalled = GetFieldAny(fields, index, "finalCalledPartyNumber");
        string lastRedirect = GetFieldAny(fields, index, "lastRedirectDn");

        string callingUser = GetUser(fields, index, "callingPartyUnicodeLoginUserID");
        string calledUser = GetUser(fields, index, "finalCalledPartyUnicodeLoginUserID", "calledPartyUnicodeLoginUserID");

        string origDevice = GetFieldAny(fields, index, "origDeviceName");
        string destDevice = GetFieldAny(fields, index, "destDeviceName");

        int origCause = GetInt(fields, index, "origCause_value", "origCause");
        int destCause = GetInt(fields, index, "destCause_value", "destCause");
        int lastRedirectReason = GetInt(fields, index, "lastRedirectRedirectReason", "lastRedirectReason");

        string huntPilot = GetFieldAny(fields, index, "huntPilotDN", "huntPilotDn");

        return new CdrRecord(
            clusterId,
            pkid,
            callManagerId,
            callId,
            originationUtc,
            connectUtc,
            disconnectUtc,
            duration,
            calling,
            originalCalled,
            finalCalled,
            lastRedirect,
            callingUser,
            calledUser,
            origDevice,
            destDevice,
            origCause,
            destCause,
            lastRedirectReason,
            huntPilot);
    }
}
