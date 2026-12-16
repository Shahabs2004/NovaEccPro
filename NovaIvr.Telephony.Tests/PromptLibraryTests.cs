using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

/// <summary>The audio folder: safe names, loading, caching and the startup list.</summary>
public sealed class PromptLibraryTests : IDisposable
{
    private readonly TempAudioFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void APathIsRejectedAsAPromptName()
    {
        Assert.True(PromptLibrary.IsValidFileName("greeting.wav", out _));

        foreach (var bad in new[]
                 {
                     "../greeting.wav", "..\\greeting.wav", "C:\\greeting.wav", "/greeting.wav",
                     "Audio\\greeting.wav", "..", "", "   ", "gr?eting.wav",
                 })
        {
            Assert.False(PromptLibrary.IsValidFileName(bad, out var reason), $"'{bad}' was accepted.");
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    [Fact]
    public void AValidFileIsCachedAndAChangedFileIsReadAgain()
    {
        var path = _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 1.0, 440), 8000, 1));
        var library = new PromptLibrary(_folder.Path, 120);

        var first = library.Load("greeting.wav");
        var second = library.Load("greeting.wav");

        Assert.Same(first, second);

        _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 2.0, 440), 8000, 1));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        var third = library.Load("greeting.wav");

        Assert.NotSame(first, third);
        Assert.Equal(16000, third.Samples.Length);
    }

    [Fact]
    public void AMissingFileGivesAClearMessage()
    {
        var library = new PromptLibrary(_folder.Path, 120);

        var error = Assert.Throws<PromptAudioException>(() => library.Load("missing.wav"));

        Assert.Contains("missing.wav", error.Message);
    }

    [Fact]
    public void AMissingFolderGivesAClearMessage()
    {
        var library = new PromptLibrary(Path.Combine(_folder.Path, "not-there"), 120);

        var error = Assert.Throws<PromptAudioException>(() => library.Load("greeting.wav"));

        Assert.Contains("not-there", error.Message);
    }

    [Fact]
    public void AHugeNameIsRejectedBeforeTheDiskIsTouched()
    {
        var library = new PromptLibrary(_folder.Path, 120);

        var error = Assert.Throws<PromptAudioException>(() => library.Load("../../greeting.wav"));

        Assert.Contains("path separator", error.Message);
    }

    [Fact]
    public void ScanListsValidFilesAndFlagsInvalidOnes()
    {
        _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 1.0, 440), 8000, 1));
        _folder.WriteWave("bad.wav", TestWav.Build16Bit(new short[160], 8000, 1, formatTag: 2));
        File.WriteAllText(Path.Combine(_folder.Path, "notes.txt"), "not a prompt");

        var library = new PromptLibrary(_folder.Path, 120);
        var files = library.Scan();

        Assert.Equal(2, files.Count);
        var good = files.Single(file => file.Name == "greeting.wav");
        Assert.True(good.IsValid);
        Assert.InRange(good.Duration.TotalSeconds, 0.99, 1.01);

        var bad = files.Single(file => file.Name == "bad.wav");
        Assert.False(bad.IsValid);
        Assert.Contains("PCM", bad.Reason);
    }

    [Fact]
    public void ARelativeFolderIsTakenFromTheProgramFolder()
    {
        var library = new PromptLibrary("Audio", 120);

        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Audio"), library.Folder);
    }
}
