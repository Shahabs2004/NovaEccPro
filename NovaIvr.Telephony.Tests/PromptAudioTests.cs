using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// The WAV reader and the G.711 encoders. These tests need no network and no SIP.
/// </summary>
public sealed class PromptAudioTests
{
    private const int MaxSeconds = 120;

    [Fact]
    public void An8kMono16BitFileIsNotChanged()
    {
        short[] samples = { 0, 1000, -1000, 32767, -32768, 42 };
        var wav = TestWav.Build16Bit(samples, 8000, 1);

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        Assert.Equal(samples, audio.Samples);
        Assert.Equal(8000, PromptAudio.SampleRate);
    }

    [Fact]
    public void A16kStereoFileBecomes8kMonoWithTheRightDuration()
    {
        var wav = TestWav.Build16Bit(TestWav.Sine(16000, 2, 1.0, 440), 16000, 2);

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        Assert.InRange(audio.Samples.Length, 7999, 8001);
        Assert.InRange(audio.Duration.TotalSeconds, 0.99, 1.01);
        var peak = audio.Samples.Select(sample => Math.Abs((int)sample)).Max();
        Assert.InRange(peak, 5000, 8400);
    }

    [Fact]
    public void TwoOppositeChannelsBecomeSilenceWhenMixedDown()
    {
        // Left is the tone, right is the same tone with the opposite sign: the average is zero.
        var mono = TestWav.Sine(16000, 1, 0.2, 440);
        var stereo = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            stereo[i * 2] = mono[i];
            stereo[i * 2 + 1] = (short)-mono[i];
        }

        var audio = WavPromptLoader.Load(TestWav.Build16Bit(stereo, 16000, 2), MaxSeconds);

        var peak = audio.Samples.Select(sample => Math.Abs((int)sample)).Max();
        Assert.InRange(peak, 0, 200);
    }

    [Fact]
    public void An8BitFileIsConvertedTo16Bit()
    {
        // 8-bit PCM is unsigned: 128 is silence, 255 is the largest positive value, 0 the smallest.
        byte[] data = { 128, 255, 0, 128 };
        var wav = TestWav.Build8Bit(data, 8000);

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        Assert.Equal(4, audio.Samples.Length);
        Assert.Equal(0, audio.Samples[0]);
        Assert.InRange(audio.Samples[1], 32000, 32767);
        Assert.InRange(audio.Samples[2], -32768, -32000);
        Assert.Equal(0, audio.Samples[3]);
    }

    [Fact]
    public void ExtraChunksAreSkipped()
    {
        var samples = new short[160];
        Array.Fill(samples, (short)1200);
        var wav = TestWav.Build16Bit(
            samples,
            8000,
            1,
            chunks: new[] { ("LIST", new byte[] { 1, 2, 3, 4, 5 }), ("fact", new byte[] { 9, 0, 0, 0 }) });

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        Assert.Equal(samples, audio.Samples);
    }

    [Fact]
    public void WaveFormatExtensibleWithThePcmSubFormatIsAccepted()
    {
        var samples = TestWav.Sine(8000, 1, 0.1, 500);
        var wav = TestWav.Build16Bit(samples, 8000, 1, extensible: true, formatTag: 0xFFFE);

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        Assert.Equal(samples, audio.Samples);
    }

    [Fact]
    public void ANonPcmFileIsRejected()
    {
        // Format 2 is Microsoft ADPCM.
        var wav = TestWav.Build16Bit(new short[160], 8000, 1, formatTag: 2);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.Contains("PCM", error.Message);
    }

    [Fact]
    public void A24BitFileIsRejected()
    {
        var wav = TestWav.Build16Bit(new short[160], 8000, 1);
        SetBitsPerSample(wav, 24);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.Contains("24", error.Message);
    }

    [Fact]
    public void AnEmptyDataChunkIsRejected()
    {
        var wav = TestWav.Build16Bit(Array.Empty<short>(), 8000, 1);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.Contains("no audio data", error.Message);
    }

    [Fact]
    public void ATruncatedFileIsRejected()
    {
        var wav = TestWav.Build16Bit(TestWav.Sine(8000, 1, 0.5, 440), 8000, 1);
        var cut = wav[..(wav.Length / 2)];

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(cut, MaxSeconds));

        Assert.Contains("truncated", error.Message);
    }

    [Fact]
    public void ACorruptHeaderIsRejected()
    {
        var wav = TestWav.Build16Bit(TestWav.Sine(8000, 1, 0.1, 440), 8000, 1);
        wav[0] = (byte)'R';
        wav[1] = (byte)'I';
        wav[2] = (byte)'F';
        wav[3] = (byte)'X';

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.Contains("RIFF", error.Message);
    }

    [Fact]
    public void ADataChunkLargerThanTheFileIsRejected()
    {
        var wav = TestWav.Build16Bit(TestWav.Sine(8000, 1, 0.1, 440), 8000, 1, dataSizeOverride: 900000);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.Contains("larger than the file", error.Message);
    }

    [Fact]
    public void AFileLongerThanMaxPromptSecondsIsRejected()
    {
        var wav = TestWav.Build16Bit(TestWav.Sine(8000, 1, 3.0, 440), 8000, 1);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, 1));

        Assert.Contains("longer than", error.Message);
    }

    [Fact]
    public void AnUnknownChunkWithAHugeSizeIsRejectedWithAClearMessage()
    {
        var wav = TestWav.Build16Bit(
            TestWav.Sine(8000, 1, 0.2, 440), 8000, 1, chunks: new[] { ("JUNK", new byte[4]) });
        var junk = IndexOf(wav, "JUNK");
        BitConverter.GetBytes(0x7FFFFFF0).CopyTo(wav, junk + 4);

        var error = Assert.Throws<PromptAudioException>(() => WavPromptLoader.Load(wav, MaxSeconds));

        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void EveryTruncationAndMutationGivesAPromptOrAClearError()
    {
        var valid = TestWav.Build16Bit(TestWav.Sine(8000, 1, 0.05, 440), 8000, 1);
        var otherExceptions = new List<string>();

        for (var length = 0; length <= valid.Length; length++)
        {
            try
            {
                WavPromptLoader.Load(valid[..length], MaxSeconds);
            }
            catch (PromptAudioException)
            {
            }
            catch (Exception ex)
            {
                otherExceptions.Add($"truncated at {length}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        var random = new Random(20261212);
        for (var copy = 0; copy < 2000; copy++)
        {
            var mutated = (byte[])valid.Clone();
            var changes = random.Next(1, 5);
            for (var change = 0; change < changes; change++)
            {
                mutated[random.Next(mutated.Length)] = (byte)random.Next(256);
            }

            try
            {
                WavPromptLoader.Load(mutated, MaxSeconds);
            }
            catch (PromptAudioException)
            {
            }
            catch (Exception ex)
            {
                otherExceptions.Add($"mutated copy {copy}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        Assert.True(
            otherExceptions.Count == 0,
            $"{otherExceptions.Count} other exception types: " + string.Join(" | ", otherExceptions.Take(5)));
    }

    [Fact]
    public void AnAntiAliasFilterRemovesAToneAboveTheTargetNyquist()
    {
        // 7 kHz at 16 kHz aliases to 1 kHz if the decimation has no low-pass filter.
        var wav = TestWav.Build16Bit(TestWav.Sine(16000, 1, 0.5, 7000), 16000, 1);

        var audio = WavPromptLoader.Load(wav, MaxSeconds);

        var peak = audio.Samples.Select(sample => Math.Abs((int)sample)).Max();
        Assert.InRange(peak, 0, 8000 / 8);
    }

    [Fact]
    public void KnownSampleVectorsGiveTheExpectedPcmuBytes()
    {
        Assert.Equal(0xFF, ToneAudio.LinearToMuLaw(0));
        Assert.Equal(0x80, ToneAudio.LinearToMuLaw(32767));
        Assert.Equal(0x00, ToneAudio.LinearToMuLaw(-32768));
    }

    [Fact]
    public void KnownSampleVectorsGiveTheExpectedPcmaBytes()
    {
        Assert.Equal(0xD5, ToneAudio.LinearToALaw(0));
        Assert.Equal(0xAA, ToneAudio.LinearToALaw(32767));
        Assert.Equal(0x2A, ToneAudio.LinearToALaw(-32768));
    }

    /// <summary>Rewrites the bits-per-sample field of a file this builder made: 16-bit, mono, 8 kHz.</summary>
    private static void SetBitsPerSample(byte[] wav, short bits)
    {
        var fmt = IndexOf(wav, "fmt ");
        // fmt chunk: id(4) size(4) format(2) channels(2) rate(4) byteRate(4) blockAlign(2) bits(2)
        wav[fmt + 8 + 14] = (byte)bits;
        wav[fmt + 8 + 15] = (byte)(bits >> 8);
    }

    private static int IndexOf(byte[] bytes, string text)
    {
        for (var i = 0; i + text.Length <= bytes.Length; i++)
        {
            var found = true;
            for (var j = 0; j < text.Length; j++)
            {
                if (bytes[i + j] != text[j])
                {
                    found = false;
                    break;
                }
            }

            if (found)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"'{text}' is not in the file.");
    }
}
