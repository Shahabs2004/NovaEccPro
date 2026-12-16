using System.Text;

namespace NovaIvr.Telephony.Tests;

/// <summary>Builds WAV files for the tests, including broken ones.</summary>
internal static class TestWav
{
    /// <summary>A sine wave. <paramref name="channels"/> copies of the same value per frame.</summary>
    public static short[] Sine(int sampleRate, int channels, double seconds, double frequency, double amplitude = 8000)
    {
        var frames = (int)Math.Round(sampleRate * seconds);
        var samples = new short[frames * channels];
        for (var i = 0; i < frames; i++)
        {
            var value = (short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude);
            for (var channel = 0; channel < channels; channel++)
            {
                samples[i * channels + channel] = value;
            }
        }

        return samples;
    }

    /// <summary>A WAV file with 8-bit mono PCM samples (8-bit PCM is unsigned).</summary>
    public static byte[] Build8Bit(byte[] samples, int sampleRate, int channels = 1)
        => Build(samples, sampleRate, channels, 8, formatTag: 1, extensible: false, chunks: null, dataSizeOverride: null);

    /// <summary>A WAV file with 16-bit PCM samples, interleaved.</summary>
    public static byte[] Build16Bit(
        short[] interleaved,
        int sampleRate,
        int channels,
        bool extensible = false,
        int formatTag = 1,
        (string Id, byte[] Body)[]? chunks = null,
        int? dataSizeOverride = null)
    {
        var data = new byte[interleaved.Length * 2];
        for (var i = 0; i < interleaved.Length; i++)
        {
            data[i * 2] = (byte)interleaved[i];
            data[i * 2 + 1] = (byte)(interleaved[i] >> 8);
        }

        return Build(data, sampleRate, channels, 16, formatTag, extensible, chunks, dataSizeOverride);
    }

    private static byte[] Build(
        byte[] data,
        int sampleRate,
        int channels,
        int bitsPerSample,
        int formatTag,
        bool extensible,
        (string Id, byte[] Body)[]? chunks,
        int? dataSizeOverride)
    {
        var blockAlign = (short)(channels * bitsPerSample / 8);
        var fmt = new List<byte>();
        using (var fmtStream = new MemoryStream())
        {
            using var writer = new BinaryWriter(fmtStream, Encoding.ASCII, leaveOpen: true);
            writer.Write((short)formatTag);
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * blockAlign);
            writer.Write(blockAlign);
            writer.Write((short)bitsPerSample);
            if (extensible)
            {
                writer.Write((short)22);
                writer.Write((short)bitsPerSample);
                writer.Write(channels == 1 ? 4 : 3);
                // KSDATAFORMAT_SUBTYPE_PCM
                writer.Write(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00,
                                          0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 });
            }

            fmt.AddRange(fmtStream.ToArray());
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(0);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));

            foreach (var chunk in chunks ?? Array.Empty<(string Id, byte[] Body)>())
            {
                writer.Write(Encoding.ASCII.GetBytes(chunk.Id));
                writer.Write(chunk.Body.Length);
                writer.Write(chunk.Body);
                if (chunk.Body.Length % 2 == 1)
                {
                    writer.Write((byte)0);
                }
            }

            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(fmt.Count);
            writer.Write(fmt.ToArray());

            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSizeOverride ?? data.Length);
            writer.Write(data);
        }

        var bytes = stream.ToArray();
        BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 4);
        return bytes;
    }
}

/// <summary>A temporary audio folder that is deleted when the test ends.</summary>
internal sealed class TempAudioFolder : IDisposable
{
    public TempAudioFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nova-ivr-prompts-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string WriteWave(string name, byte[] bytes)
    {
        var full = System.IO.Path.Combine(Path, name);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
