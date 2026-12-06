using NovaCdr.Core.Cdr;
using NovaCdr.Core.Numbering;

namespace NovaCdr.Tests;

public class CallClassifierTests
{
    private static CallClassifier Make(params string[] prefixes) =>
        new(new NumberingSettings
        {
            OutsidePrefixes = prefixes.ToList(),
            SystemNumbers = new() { "990" },
            SystemDevicePatterns = new() { "VoiceBox*", "Greeter", "", "*" }
        });

    private static CdrRecord Record(
        string calling = "301", string original = "302", string final = "302",
        bool connected = true, int seconds = 10, string origDevice = "PhoneA", int reason = 0)
    {
        var at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return new CdrRecord("C1", "p1", 1, 1, at, connected ? at : null, at, seconds,
            calling, original, final, "", "", "", origDevice, "PhoneB", 0, 0, reason, "");
    }

    [Fact]
    public void ClassifiesDirections()
    {
        var c = Make();
        Assert.Equal(Direction.Internal, c.GetDirection("301", "302"));
        Assert.Equal(Direction.Outgoing, c.GetDirection("301", "09120000000"));
        Assert.Equal(Direction.Incoming, c.GetDirection("09120000000", "301"));
        Assert.Equal(Direction.Other, c.GetDirection("09120000000", "09130000000"));
    }

    [Fact]
    public void LengthLimitIsInclusive()
    {
        var c = Make();
        Assert.Equal(Direction.Internal, c.GetDirection("12345", "301"));
        Assert.Equal(Direction.Incoming, c.GetDirection("123456", "301"));
    }

    [Fact]
    public void EmptyAndPlusNumbers()
    {
        var c = Make();
        Assert.Equal(Direction.Other, c.GetDirection("", "301"));
        Assert.Equal(Direction.Other, c.GetDirection("301", ""));
        Assert.Equal(Direction.Outgoing, c.GetDirection("301", "+123"));
    }

    [Fact]
    public void Conference()
    {
        var c = Make();
        Assert.True(c.IsConference(Record(final: "b0012345")));
        Assert.False(c.IsConference(Record(final: "b")));
        Assert.False(c.IsConference(Record(final: "b12x")));
        Assert.Equal(Direction.Internal, c.GetDirection("301", "b0012345"));
        Assert.Equal(Direction.Incoming, c.GetDirection("09120000000", "b0012345"));
    }

    [Fact]
    public void SystemAttempt()
    {
        var c = Make();
        Assert.True(c.IsSystemAttempt(Record(calling: "990", connected: false, seconds: 0)));
        Assert.True(c.IsSystemAttempt(Record(calling: "990", seconds: 0)));
        Assert.False(c.IsSystemAttempt(Record(calling: "990", seconds: 5)));
        Assert.False(c.IsSystemAttempt(Record(connected: false, seconds: 0)));
    }

    [Fact]
    public void SystemAttemptByDevice()
    {
        var c = Make();
        Assert.True(c.IsSystemAttempt(Record(origDevice: "voicebox-2", connected: false)));
        Assert.True(c.IsSystemAttempt(Record(origDevice: "GREETER", connected: false)));
        Assert.False(c.IsSystemAttempt(Record(origDevice: "Greeter2", connected: false)));
    }

    [Fact]
    public void EmptySettingsHideNothing() =>
        Assert.False(new CallClassifier(new NumberingSettings())
            .IsSystemAttempt(Record(calling: "990", connected: false, seconds: 0)));

    [Fact]
    public void Forwarded()
    {
        var c = Make();
        Assert.True(c.IsForwarded(Record(original: "777", final: "09120000000", reason: 15)));
        Assert.False(c.IsForwarded(Record(original: "777", final: "09120000000", reason: 0)));
        Assert.False(c.IsForwarded(Record(original: "302", final: "302", reason: 15)));
        Assert.False(c.IsForwarded(Record(original: "", reason: 15)));
        Assert.False(c.IsForwarded(Record(original: "302", final: "b001", reason: 98)));
    }

    [Fact]
    public void SearchForms_StripsPrefix() =>
        Assert.Equal(new[] { "009120000000", "09120000000" }, Make("0").SearchForms("009120000000"));

    [Fact]
    public void SearchForms_SeveralPrefixesGiveDistinctResults() =>
        Assert.Equal(new[] { "009120000000", "09120000000", "9120000000" }, Make("0", "00", "0", "").SearchForms("009120000000"));

    [Fact]
    public void InternalNumberIsNeverStripped()
    {
        Assert.Equal(new[] { "0301" }, Make("0").SearchForms("0301"));
        Assert.Equal(new[] { "012345" }, Make("0").SearchForms("012345"));
    }

    [Fact]
    public void SearchForms_CleansInput() =>
        Assert.Equal(new[] { "09120000000" }, Make().SearchForms(" (۰۹۱۲) 000-٠٠٠٠ "));

    [Fact]
    public void SearchForms_BlankIsEmpty()
    {
        Assert.Empty(Make("0").SearchForms("  "));
        Assert.Empty(Make("0").SearchForms(null!));
    }
}
