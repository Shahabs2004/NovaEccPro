using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class WavFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"wav-{Guid.NewGuid():N}");
    public WavFileWriterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void HeaderFields()
    {
        var path = Path.Combine(_dir, "t.wav");
        using (var w = new WavFileWriter(path))
        {
            var samples = new short[160];
            w.WritePcm(samples, 160);
        }
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(44 + 160 * 2, bytes.Length);
        // RIFF
        Assert.Equal((byte)'R', bytes[0]);
        Assert.Equal((byte)'W', bytes[8]);
        Assert.Equal((byte)'f', bytes[12]);
        Assert.Equal((byte)'d', bytes[36]);
        // sample rate 8000 at offset 24
        Assert.Equal(8000, BitConverter.ToInt32(bytes, 24));
        // channels 1 at 22
        Assert.Equal(1, BitConverter.ToInt16(bytes, 22));
        // bits per sample 16 at 34
        Assert.Equal(16, BitConverter.ToInt16(bytes, 34));
        // data size
        Assert.Equal(160 * 2, BitConverter.ToInt32(bytes, 40));
        // riff size
        Assert.Equal(bytes.Length - 8, BitConverter.ToInt32(bytes, 4));
    }

    [Fact]
    public void LoadsThroughWavPromptLoader()
    {
        var path = Path.Combine(_dir, "t.wav");
        using (var w = new WavFileWriter(path))
        {
            var samples = new short[8000];
            for (var i = 0; i < samples.Length; i++) samples[i] = (short)(i % 1000);
            w.WritePcm(samples, samples.Length);
        }
        var audio = WavPromptLoader.LoadFile(path, 120);
        Assert.Equal(8000, audio.Samples.Length);
    }

    [Fact]
    public void PartRenamedOnSuccess()
    {
        var path = Path.Combine(_dir, "t.wav");
        using (var w = new WavFileWriter(path))
        {
            w.WritePcm(new short[10], 10);
        }
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public void RenameFailureReported()
    {
        var path = Path.Combine(_dir, "blocked.wav");
        using var w = new WavFileWriter(path);
        w.WritePcm(new short[10], 10);
        // block the final path with a directory so rename fails
        Directory.CreateDirectory(path);
        w.Close();
        Assert.NotNull(w.CloseError);
        Assert.Contains("could not rename", w.CloseError);
        // The handle is released even though the rename failed.
        Assert.True(File.Exists(path + ".part"));
        File.Delete(path + ".part");
        w.Dispose();
    }
}
