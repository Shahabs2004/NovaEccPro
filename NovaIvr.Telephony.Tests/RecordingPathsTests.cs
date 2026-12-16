using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class RecordingPathsTests
{
    [Theory]
    [InlineData("abc/def")]
    [InlineData("../x")]
    [InlineData("a\\b")]
    [InlineData("café")]

    public void SafeFolderStaysInside(string callId)
    {
        var root = Path.Combine(Path.GetTempPath(), "recs");
        var folder = RecordingPaths.SafeCallIdFolder(callId);
        var full = Path.Combine(root, folder);
        Assert.True(RecordingPaths.IsInside(root, full));
    }

    [Fact]
    public void EmptyCallIdGetsGeneratedName()
    {
        var name = RecordingPaths.SafeCallIdFolder("");
        Assert.StartsWith("call-", name);
    }

    [Fact]
    public void NonAsciiReplaced()
    {
        var name = RecordingPaths.SafeCallIdFolder("a/b");
        Assert.Contains("_", name);
    }

    [Fact]
    public void IsInsideRejectsOutside()
    {
        var root = Path.Combine(Path.GetTempPath(), "recs");
        Assert.False(RecordingPaths.IsInside(root, Path.Combine(Path.GetTempPath(), "other", "x")));
    }
}
