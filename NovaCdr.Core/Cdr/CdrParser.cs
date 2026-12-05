using Microsoft.VisualBasic.FileIO;
using System.Globalization;

namespace NovaCdr.Core.Cdr;

public class CdrFormatException : FormatException
{
    public int Line { get; }

    public CdrFormatException(int line, string message)
        : base($"Line {line}: {message}")
    {
        Line = line;
    }
}

public static class CdrParser
{
    private static readonly string[] RequiredColumns = new[]
    {
        "cdrRecordType",
        "globalCallId_ClusterID",
        "globalCallID_callManagerId",
        "globalCallID_callId",
        "pkid",
        "dateTimeOrigination",
        "dateTimeConnect",
        "dateTimeDisconnect",
        "duration",
        "callingPartyNumber",
        "originalCalledPartyNumber",
        "finalCalledPartyNumber",
        "lastRedirectDn",
        "callingPartyUnicodeLoginUserID",
        "finalCalledPartyUnicodeLoginUserID",
        "origDeviceName",
        "destDeviceName",
        "origCause_value",
        "destCause_value",
        "lastRedirectRedirectReason",
        "huntPilotDN",
    };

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
        int headerLineNo;
        string[]? header;
        try
        {
            headerLineNo = (int)parser.LineNumber;
            header = parser.ReadFields();
        }
        catch (MalformedLineException ex)
        {
            throw new CdrFormatException((int)parser.LineNumber, ex.Message);
        }

        if (header is null)
            throw new CdrFormatException(1, "missing header row");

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
                throw new CdrFormatException(headerLineNo, $"missing required column '{req}'");
        }

        int expectedCount = header.Length;

        bool firstDataRow = true;
        while (true)
        {
            int startingLine = (int)parser.LineNumber;
            string[]? fields;
            try
            {
                fields = parser.ReadFields();
            }
            catch (MalformedLineException ex)
            {
                throw new CdrFormatException(startingLine, ex.Message);
            }

            if (fields is null)
                break;

            bool isFirst = firstDataRow;
            firstDataRow = false;

            // Optional data-type row: only the line directly after the header.
            if (isFirst && fields.Length >= 2 && IsTypeKeyword(fields[0]) && IsTypeKeyword(fields[1]))
            {
                continue;
            }

            if (fields.Length != expectedCount)
            {
                throw new CdrFormatException(startingLine, "row field count does not match header");
            }

            string recordType = fields[index["cdrRecordType"]].Trim();
            if (recordType == "2")
                continue;
            if (recordType != "1")
                throw new CdrFormatException(startingLine, $"unknown cdrRecordType '{recordType}'");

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

    private static int GetInt(string value, int line, string fieldName)
    {
        string v = value.Trim();
        if (v.Length == 0)
            throw new CdrFormatException(line, $"{fieldName} is empty");
        if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r))
            throw new CdrFormatException(line, $"{fieldName} is not an integer");
        return r;
    }

    private static long GetLong(string value, int line, string fieldName)
    {
        string v = value.Trim();
        if (v.Length == 0)
            throw new CdrFormatException(line, $"{fieldName} is empty");
        if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r))
            throw new CdrFormatException(line, $"{fieldName} is not an integer");
        return r;
    }

    private static DateTime EpochToUtc(long seconds, int line, string fieldName)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new CdrFormatException(line, $"{fieldName} is out of range");
        }
    }

    private static CdrRecord BuildRecord(string[] fields, Dictionary<string, int> index, int line)
    {
        string clusterId = fields[index["globalCallId_ClusterID"]];
        string pkid = fields[index["pkid"]];

        if (string.IsNullOrWhiteSpace(clusterId))
            throw new CdrFormatException(line, "globalCallId_ClusterID is empty");
        if (string.IsNullOrWhiteSpace(pkid))
            throw new CdrFormatException(line, "pkid is empty");

        int callManagerId = GetInt(fields[index["globalCallID_callManagerId"]], line, "globalCallID_callManagerId");
        long callId = GetLong(fields[index["globalCallID_callId"]], line, "globalCallID_callId");

        long origEpoch = GetLong(fields[index["dateTimeOrigination"]], line, "dateTimeOrigination");
        if (origEpoch <= 0)
            throw new CdrFormatException(line, "dateTimeOrigination must be greater than 0");
        DateTime originationUtc = EpochToUtc(origEpoch, line, "dateTimeOrigination");

        long connectEpoch = GetLong(fields[index["dateTimeConnect"]], line, "dateTimeConnect");
        DateTime? connectUtc = null;
        if (connectEpoch < 0)
            throw new CdrFormatException(line, "dateTimeConnect must not be negative");
        if (connectEpoch == 0)
        {
            connectUtc = null;
        }
        else
        {
            connectUtc = EpochToUtc(connectEpoch, line, "dateTimeConnect");
        }

        long discEpoch = GetLong(fields[index["dateTimeDisconnect"]], line, "dateTimeDisconnect");
        if (discEpoch <= 0)
            throw new CdrFormatException(line, "dateTimeDisconnect must be greater than 0");
        DateTime disconnectUtc = EpochToUtc(discEpoch, line, "dateTimeDisconnect");

        int duration = GetInt(fields[index["duration"]], line, "duration");

        string calling = fields[index["callingPartyNumber"]];
        string originalCalled = fields[index["originalCalledPartyNumber"]];
        string finalCalled = fields[index["finalCalledPartyNumber"]];
        string lastRedirect = fields[index["lastRedirectDn"]];

        string callingUser = fields[index["callingPartyUnicodeLoginUserID"]];
        if (callingUser == "\\ ")
            callingUser = string.Empty;

        string calledUser = fields[index["finalCalledPartyUnicodeLoginUserID"]];
        if (calledUser == "\\ ")
            calledUser = string.Empty;

        string origDevice = fields[index["origDeviceName"]];
        string destDevice = fields[index["destDeviceName"]];

        int origCause = GetInt(fields[index["origCause_value"]], line, "origCause_value");
        int destCause = GetInt(fields[index["destCause_value"]], line, "destCause_value");
        int lastRedirectReason = GetInt(fields[index["lastRedirectRedirectReason"]], line, "lastRedirectRedirectReason");

        string huntPilot = fields[index["huntPilotDN"]];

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
