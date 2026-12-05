using System.IO;
using NovaCdr.Core.Cdr;

namespace NovaCdr.Tests;

public class CdrParserTests
{
    private static readonly string[] RequiredColumns = new[]
    {
        "cdrRecordType","globalCallId_ClusterID","globalCallID_callManagerId","globalCallID_callId","pkid",
        "dateTimeOrigination","dateTimeConnect","dateTimeDisconnect","duration","callingPartyNumber",
        "originalCalledPartyNumber","finalCalledPartyNumber","lastRedirectDn","callingPartyUnicodeLoginUserID",
        "finalCalledPartyUnicodeLoginUserID","origDeviceName","destDeviceName","origCause_value",
        "destCause_value","lastRedirectRedirectReason","huntPilotDN"
    };

    private static IReadOnlyList<CdrRecord> Parse(string csv) => CdrParser.Parse(new StringReader(csv));

    [Fact]
    public void ReadsColumnsByName_InAnyOrder()
    {
        var cols1 = RequiredColumns.ToArray();
        var cols2 = RequiredColumns.Reverse().ToArray();
        var csv1 = Sample.Csv(cols1, new Dictionary<string, string>());
        var csv2 = Sample.Csv(cols2, new Dictionary<string, string>());
        var a = Parse(csv1)[0];
        var b = Parse(csv2)[0];
        Assert.Equal(a, b);
    }

    [Fact]
    public void SkipsDataTypeRow()
    {
        var sampleCsv = Sample.Csv(new Dictionary<string, string>());
        var lines = sampleCsv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0];
        var dataRow = lines[1];
        var typeRow = string.Join(",", header.Split(',').Select(_ => "INTEGER"));
        var csv = header + "\n" + typeRow + "\n" + dataRow + "\n";
        var recs = Parse(csv);
        Assert.Single(recs);
    }

    [Fact]
    public void ConnectZeroMeansUnanswered()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["dateTimeConnect"] = "0" });
        var r = Parse(csv)[0];
        Assert.Null(r.ConnectUtc);
    }

    [Fact]
    public void EpochIsUtc()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["dateTimeOrigination"] = "1796439660" });
        var r = Parse(csv)[0];
        Assert.Equal(new DateTime(2026, 12, 5, 3, 1, 0, DateTimeKind.Utc), r.OriginationUtc);
    }

    [Fact]
    public void BackslashSpaceUserIsEmpty()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["callingPartyUnicodeLoginUserID"] = "\\ " });
        var r = Parse(csv)[0];
        Assert.Equal(string.Empty, r.CallingUser);
    }

    [Fact]
    public void QuotedCommaAndPersianSurvive()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["callingPartyUnicodeLoginUserID"] = "رضایی, علی" });
        var r = Parse(csv)[0];
        Assert.Equal("رضایی, علی", r.CallingUser);
    }

    [Fact]
    public void IgnoresNonCdrRows()
    {
        var csv = Sample.Csv(
            new Dictionary<string, string> { ["cdrRecordType"] = "2" },
            new Dictionary<string, string> { ["cdrRecordType"] = "1" });
        var recs = Parse(csv);
        Assert.Single(recs);
        // pkid defaults same; ensure first remaining is the type-1 row by count only
    }

    [Fact]
    public void ShortRow_Throws()
    {
        var header = string.Join(",", RequiredColumns);
        var row = string.Join(",", RequiredColumns.Select((c, i) => i == 0 ? "1" : "").Take(RequiredColumns.Length - 1));
        var csv = header + "\n" + row + "\n";
        var ex = Assert.Throws<CdrFormatException>(() => Parse(csv));
        Assert.Equal(2, ex.Line);
    }

    [Fact]
    public void MissingRequiredColumn_Throws()
    {
        var cols = RequiredColumns.Where(c => c != "pkid").ToArray();
        var csv = Sample.Csv(cols, new Dictionary<string, string>());
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Theory]
    [InlineData("cdrRecordType")]
    [InlineData("globalCallId_ClusterID")]
    [InlineData("globalCallID_callManagerId")]
    [InlineData("globalCallID_callId")]
    [InlineData("pkid")]
    [InlineData("dateTimeOrigination")]
    [InlineData("dateTimeConnect")]
    [InlineData("dateTimeDisconnect")]
    [InlineData("duration")]
    [InlineData("callingPartyNumber")]
    [InlineData("originalCalledPartyNumber")]
    [InlineData("finalCalledPartyNumber")]
    [InlineData("lastRedirectDn")]
    [InlineData("callingPartyUnicodeLoginUserID")]
    [InlineData("finalCalledPartyUnicodeLoginUserID")]
    [InlineData("origDeviceName")]
    [InlineData("destDeviceName")]
    [InlineData("origCause_value")]
    [InlineData("destCause_value")]
    [InlineData("lastRedirectRedirectReason")]
    [InlineData("huntPilotDN")]
    public void MissingAnyRequiredColumn_Throws(string column)
    {
        var cols = RequiredColumns.Where(c => c != column).ToArray();
        var csv = Sample.Csv(cols, new Dictionary<string, string>());
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void NonNumericTime_Throws()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["dateTimeOrigination"] = "abc" });
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void EmptyPkid_Throws()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["pkid"] = "" });
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void EmptyClusterId_Throws()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["globalCallId_ClusterID"] = "" });
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void ExtraField_Throws()
    {
        var header = string.Join(",", RequiredColumns);
        var row = string.Join(",", Enumerable.Repeat("1", RequiredColumns.Length + 1));
        var csv = header + "\n" + row + "\n";
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void BrokenQuote_ThrowsCdrFormatException()
    {
        var header = string.Join(",", RequiredColumns);
        var csv = header + "\n" + "\"unterminated,CL1,1,1,p1,1796439660,0,1796439660,0,1001,1002,1002,,,,,,,0,0,0,extra\n";
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void OutOfRangeEpoch_Throws()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["dateTimeOrigination"] = "999999999999999" });
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void UnknownRecordType_Throws()
    {
        var csv = Sample.Csv(new Dictionary<string, string> { ["cdrRecordType"] = "3" });
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }

    [Fact]
    public void TypeKeywordsLaterInFile_Throws()
    {
        var sampleCsv = Sample.Csv(new Dictionary<string, string>());
        var lines = sampleCsv.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0];
        var dataRow = lines[1];
        var typeRow = string.Join(",", header.Split(',').Select(_ => "INTEGER"));
        var csv = header + "\n" + dataRow + "\n" + typeRow + "\n";
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }
}
