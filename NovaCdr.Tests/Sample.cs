using System.Text;

namespace NovaCdr.Tests;

public static class Sample
{
    public static readonly string[] Headers = new[]
    {
        "cdrRecordType","globalCallId_ClusterID","globalCallID_callManagerId","globalCallID_callId","pkid","dateTimeOrigination","dateTimeConnect","dateTimeDisconnect","duration","callingPartyNumber","originalCalledPartyNumber","finalCalledPartyNumber","lastRedirectDn","callingPartyUnicodeLoginUserID","finalCalledPartyUnicodeLoginUserID","origDeviceName","destDeviceName","origCause_value","destCause_value","lastRedirectRedirectReason","huntPilotDN"
    };

    public static IReadOnlyList<string> Columns => Headers;

    private static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cdrRecordType"] = "1",
        ["globalCallId_ClusterID"] = "CL1",
        ["globalCallID_callManagerId"] = "1",
        ["globalCallID_callId"] = "1",
        ["pkid"] = "00000000-0000-0000-0000-000000000001",
        ["dateTimeOrigination"] = "1796439660",
        ["dateTimeConnect"] = "0",
        ["dateTimeDisconnect"] = "1796439660",
        ["duration"] = "0",
        ["callingPartyNumber"] = "1001",
        ["originalCalledPartyNumber"] = "1002",
        ["finalCalledPartyNumber"] = "1002",
        ["lastRedirectDn"] = "",
        ["callingPartyUnicodeLoginUserID"] = "",
        ["finalCalledPartyUnicodeLoginUserID"] = "",
        ["origDeviceName"] = "",
        ["destDeviceName"] = "",
        ["origCause_value"] = "0",
        ["destCause_value"] = "0",
        ["lastRedirectRedirectReason"] = "0",
        ["huntPilotDN"] = "",
    };

    public static string Csv(params Dictionary<string, string>[] rows) => Csv((IEnumerable<string>)Headers, rows);

    public static string Csv(IEnumerable<string> columns, params Dictionary<string, string>[] rows)
    {
        var cols = columns.ToArray();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", cols.Select(Escape)));
        if (rows is null || rows.Length == 0)
        {
            // header only
        }
        else
        {
            foreach (var row in rows)
            {
                var merged = new Dictionary<string, string>(Defaults, StringComparer.OrdinalIgnoreCase);
                if (row != null)
                {
                    foreach (var kv in row)
                        merged[kv.Key] = kv.Value;
                }
                sb.AppendLine(string.Join(",", cols.Select(c =>
                    Escape(merged.TryGetValue(c, out var v) ? v : string.Empty))));
            }
        }
        return sb.ToString();
    }

    public static string Csv(Dictionary<string, string>[] rows, IEnumerable<string> columns) => Csv(columns, rows);

    private static string Escape(string value)
    {
        if (value is null) value = string.Empty;
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }
}
