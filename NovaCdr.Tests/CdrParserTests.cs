using System.IO;
using NovaCdr.Core.Cdr;

namespace NovaCdr.Tests;

public class CdrParserTests
{
    private static IReadOnlyList<CdrRecord> Parse(string csv) => CdrParser.Parse(new StringReader(csv));

    [Fact]
    public void ReadsColumnsByName_InAnyOrder()
    {
        var csv =
            "pkid,dateTimeOrigination,callingPartyNumber,globalCallId_ClusterID\n" +
            "p1,1796439660,1001,CL1\n";
        // shuffled
        var csv2 =
            "callingPartyNumber,globalCallId_ClusterID,pkid,dateTimeOrigination\n" +
            "1001,CL1,p1,1796439660\n";
        var a = Parse(csv)[0];
        var b = Parse(csv2)[0];
        Assert.Equal(a, b);
    }

    [Fact]
    public void SkipsDataTypeRow()
    {
        var csv =
            "cdrRecordType,dateTimeOrigination,pkid\n" +
            "INTEGER,INTEGER,VARCHAR\n" +
            "1,1796439660,p1\n";
        var recs = Parse(csv);
        Assert.Single(recs);
    }

    [Fact]
    public void ConnectZeroMeansUnanswered()
    {
        var csv =
            "dateTimeOrigination,dateTimeConnect,dateTimeDisconnect,duration,pkid\n" +
            "1796439660,0,1796439700,0,p1\n";
        var r = Parse(csv)[0];
        Assert.Null(r.ConnectUtc);
    }

    [Fact]
    public void EpochIsUtc()
    {
        var csv = "dateTimeOrigination,pkid\n1796439660,p1\n";
        var r = Parse(csv)[0];
        Assert.Equal(new DateTime(2026, 12, 5, 3, 1, 0, DateTimeKind.Utc), r.OriginationUtc);
    }

    [Fact]
    public void BackslashSpaceUserIsEmpty()
    {
        var csv = "callingPartyUnicodeLoginUserID,pkid\n\\ ,p1\n";
        var r = Parse(csv)[0];
        Assert.Equal(string.Empty, r.CallingUser);
    }

    [Fact]
    public void QuotedCommaAndPersianSurvive()
    {
        var csv = "callingPartyUnicodeLoginUserID,pkid\n\"رضایی, علی\",p1\n";
        var r = Parse(csv)[0];
        Assert.Equal("رضایی, علی", r.CallingUser);
    }

    [Fact]
    public void IgnoresNonCdrRows()
    {
        var csv =
            "cdrRecordType,dateTimeOrigination,pkid\n" +
            "2,1796439660,p2\n" +
            "1,1796439660,p1\n";
        var recs = Parse(csv);
        Assert.Single(recs);
        Assert.Equal("p1", recs[0].Pkid);
    }

    [Fact]
    public void ShortRow_Throws()
    {
        var csv =
            "a,b,pkid\n" +
            "1,2\n"; // missing pkid value but header has pkid; row short
        // Actually need header includes pkid; row has 2 fields < 3
        var ex = Assert.Throws<CdrFormatException>(() => Parse(csv));
        Assert.True(ex.Line >= 1);
    }

    [Fact]
    public void MissingRequiredColumn_Throws()
    {
        var csv = "dateTimeOrigination,callingPartyNumber\n1796439660,1001\n";
        Assert.Throws<CdrFormatException>(() => Parse(csv));
    }
}
