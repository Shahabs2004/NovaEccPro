using System.Text;

namespace NovaIvr.Telephony;

/// <summary>A prompt file that cannot be used as audio. The message says why, for the operator.</summary>
internal sealed class PromptAudioException : Exception
{
    public PromptAudioException(string message) : base(message) { }
}

/// <summary>One prompt, converted to 8 kHz mono 16-bit and held in memory.</summary>
internal sealed class PromptAudio
{
    public const int SampleRate = 8000;

    /// <summary>160 samples of 8 kHz audio is 20 ms, the frame length of G.711.</summary>
    public const int SamplesPerFrame = 160;

    public PromptAudio(short[] samples) => Samples = samples;

    /// <summary>The 8 kHz mono samples. They belong to this object and never change.</summary>
    public short[] Samples { get; }

    /// <summary>How many 20 ms frames the playback sends. The last frame is padded with silence.</summary>
    public int FrameCount => (Samples.Length + SamplesPerFrame - 1) / SamplesPerFrame;

    public TimeSpan Duration => TimeSpan.FromSeconds(Samples.Length / (double)SampleRate);
}

/// <summary>
/// Reads a RIFF/WAVE file and converts it to 8 kHz mono 16-bit.
/// Stereo is mixed down by averaging, then a windowed-sinc low-pass filter (3.4 kHz cutoff) removes
/// everything above the Nyquist frequency of 8 kHz, then linear interpolation decimates to 8 kHz.
/// </summary>
internal static class WavPromptLoader
{
    /// <summary>The sample rate that G.711 uses.</summary>
    public const int TargetSampleRate = 8000;

    /// <summary>The cutoff of the anti-alias filter, in Hz. It is below the 4 kHz Nyquist of 8 kHz.</summary>
    public const double LowPassCutoffHz = 3400;

    private const int LowPassTaps = 63;

    private static readonly byte[] PcmSubFormat =
    {
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00,
        0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    };

    /// <summary>Reads the whole file and converts it. Throws <see cref="PromptAudioException"/> with a clear message.</summary>
    public static PromptAudio LoadFile(string path, int maxPromptSeconds)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException ex)
        {
            throw new PromptAudioException($"the file cannot be read: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PromptAudioException($"the file cannot be read: {ex.Message}");
        }

        return Load(bytes, maxPromptSeconds);
    }

    /// <summary>Reads WAV bytes and converts them. Throws <see cref="PromptAudioException"/> with a clear message.</summary>
    public static PromptAudio Load(byte[] bytes, int maxPromptSeconds)
    {
        if (bytes == null || bytes.Length < 12)
        {
            throw new PromptAudioException("the file is too short for a RIFF/WAVE header. It is truncated or not a WAV file.");
        }

        if (!HasAscii(bytes, 0, "RIFF"))
        {
            throw new PromptAudioException(
                "the file does not start with RIFF, so it is not a RIFF/WAVE file. Save the prompt as WAV (PCM).");
        }

        if (!HasAscii(bytes, 8, "WAVE"))
        {
            throw new PromptAudioException("the RIFF file is not a WAVE file. Save the prompt as WAV (PCM).");
        }

        var haveFormat = false;
        var formatTag = 0;
        var channels = 0;
        var sampleRate = 0;
        var bitsPerSample = 0;
        var dataOffset = -1;
        var dataLength = 0;

        // Every offset is a long. A chunk size near int.MaxValue must not wrap around into a
        // negative position: that would throw ArgumentOutOfRangeException instead of a prompt error.
        var position = 12L;
        while (position + 8 <= bytes.Length)
        {
            var at = (int)position;
            var id = Encoding.ASCII.GetString(bytes, at, 4);
            var size = BitConverter.ToInt32(bytes, at + 4);
            if (size < 0)
            {
                throw new PromptAudioException($"the chunk '{id}' at byte {at} has a negative size, so the file is corrupt.");
            }

            var body = position + 8;
            var end = body + size;

            if (id == "fmt ")
            {
                if (size < 16 || end > bytes.Length)
                {
                    throw new PromptAudioException("the fmt chunk is truncated, so the file is corrupt.");
                }

                var fmtBody = (int)body;
                formatTag = BitConverter.ToUInt16(bytes, fmtBody);
                channels = BitConverter.ToUInt16(bytes, fmtBody + 2);
                sampleRate = BitConverter.ToInt32(bytes, fmtBody + 4);
                bitsPerSample = BitConverter.ToUInt16(bytes, fmtBody + 14);

                if (formatTag == 0xFFFE)
                {
                    // WAVE_FORMAT_EXTENSIBLE: the real format is in the sub-format GUID, 24 bytes on.
                    if (size < 40)
                    {
                        throw new PromptAudioException("the WAVE_FORMAT_EXTENSIBLE fmt chunk is too short, so the file is corrupt.");
                    }

                    if (!bytes.AsSpan(fmtBody + 24, 16).SequenceEqual(PcmSubFormat))
                    {
                        throw new PromptAudioException(
                            "the file is WAVE_FORMAT_EXTENSIBLE but its sub-format is not PCM. Save the prompt as PCM WAV.");
                    }

                    formatTag = 1;
                }

                haveFormat = true;
            }
            else if (id == "data")
            {
                if (end > bytes.Length)
                {
                    throw new PromptAudioException(
                        $"the data chunk is larger than the file: it says {size} bytes, but only {bytes.Length - body} bytes come after it. " +
                        "The file is truncated or corrupt.");
                }

                dataOffset = (int)body;
                dataLength = size;
            }
            else if (end > bytes.Length)
            {
                // An unknown chunk that claims more bytes than the file has. The rest of the file
                // cannot be trusted, so stop here: the checks below say what is missing.
                break;
            }

            position = end + (size % 2);
        }

        if (!haveFormat)
        {
            throw new PromptAudioException("the file has no fmt chunk, so it is not a usable WAV file.");
        }

        if (formatTag != 1)
        {
            throw new PromptAudioException(
                $"the file is not PCM (format {formatTag}). Save the prompt as PCM WAV, for example 8 kHz 16-bit mono.");
        }

        if (bitsPerSample != 8 && bitsPerSample != 16)
        {
            throw new PromptAudioException(
                $"the file is {bitsPerSample}-bit. Only 8-bit and 16-bit PCM are accepted. Save the prompt as 16-bit PCM WAV.");
        }

        if (channels != 1 && channels != 2)
        {
            throw new PromptAudioException(
                $"the file has {channels} channels. Only mono and stereo are accepted. Save the prompt as mono WAV.");
        }

        if (sampleRate <= 0)
        {
            throw new PromptAudioException($"the file says its sample rate is {sampleRate}, which is not valid.");
        }

        if (dataOffset < 0)
        {
            throw new PromptAudioException("the file has no data chunk, so it has no audio.");
        }

        if (dataLength == 0)
        {
            throw new PromptAudioException("the file has no audio data: the data chunk is empty.");
        }

        var bytesPerFrame = channels * bitsPerSample / 8;
        var frameCount = dataLength / bytesPerFrame;
        if (frameCount == 0)
        {
            throw new PromptAudioException("the file has no audio data: the data chunk holds no complete sample.");
        }

        var seconds = frameCount / (double)sampleRate;
        if (seconds > maxPromptSeconds)
        {
            throw new PromptAudioException(
                $"the prompt is {seconds:F1} s long, which is longer than maxPromptSeconds ({maxPromptSeconds} s). " +
                "Shorten the file or raise maxPromptSeconds.");
        }

        var mono = Downmix(bytes, dataOffset, frameCount, channels, bitsPerSample);
        var converted = sampleRate == TargetSampleRate ? mono : Resample(mono, sampleRate, TargetSampleRate);
        return new PromptAudio(converted);
    }

    /// <summary>Stereo becomes the average of the two channels. 8-bit unsigned becomes 16-bit signed.</summary>
    private static short[] Downmix(byte[] bytes, int offset, int frameCount, int channels, int bitsPerSample)
    {
        var samples = new short[frameCount];
        if (bitsPerSample == 16)
        {
            for (var frame = 0; frame < frameCount; frame++)
            {
                var position = offset + frame * channels * 2;
                var left = (short)(bytes[position] | (bytes[position + 1] << 8));
                if (channels == 1)
                {
                    samples[frame] = left;
                    continue;
                }

                var right = (short)(bytes[position + 2] | (bytes[position + 3] << 8));
                samples[frame] = (short)((left + right) / 2);
            }

            return samples;
        }

        for (var frame = 0; frame < frameCount; frame++)
        {
            var position = offset + frame * channels;
            // 8-bit PCM is unsigned, with 128 at silence.
            var left = (bytes[position] - 128) << 8;
            if (channels == 1)
            {
                samples[frame] = (short)left;
                continue;
            }

            var right = (bytes[position + 1] - 128) << 8;
            samples[frame] = (short)((left + right) / 2);
        }

        return samples;
    }

    /// <summary>
    /// Converts to <see cref="TargetSampleRate"/>. Above the target rate the signal is low-pass
    /// filtered first, so nothing aliases back into the voice band; below it only interpolation is needed.
    /// </summary>
    private static short[] Resample(short[] input, int inputRate, int outputRate)
    {
        var filtered = inputRate > outputRate ? LowPass(input, inputRate) : input;
        return Interpolate(filtered, inputRate, outputRate);
    }

    /// <summary>A Hamming-windowed sinc low-pass filter at <see cref="LowPassCutoffHz"/>.</summary>
    private static short[] LowPass(short[] input, int sampleRate)
    {
        var taps = BuildLowPassTaps(sampleRate);
        var half = taps.Length / 2;
        var output = new short[input.Length];

        for (var i = 0; i < input.Length; i++)
        {
            double sum = 0;
            for (var tap = 0; tap < taps.Length; tap++)
            {
                var index = i + tap - half;
                if (index < 0 || index >= input.Length)
                {
                    continue;
                }

                sum += input[index] * taps[tap];
            }

            output[i] = (short)Math.Clamp(Math.Round(sum), short.MinValue, short.MaxValue);
        }

        return output;
    }

    private static double[] BuildLowPassTaps(int sampleRate)
    {
        var taps = new double[LowPassTaps];
        var normalized = LowPassCutoffHz / sampleRate; // cycles per sample, 0 to 0.5
        var middle = (LowPassTaps - 1) / 2.0;
        double sum = 0;

        for (var i = 0; i < LowPassTaps; i++)
        {
            var n = i - middle;
            var ideal = n == 0
                ? 2 * normalized
                : Math.Sin(2 * Math.PI * normalized * n) / (Math.PI * n);
            var window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (LowPassTaps - 1));
            taps[i] = ideal * window;
            sum += taps[i];
        }

        for (var i = 0; i < taps.Length; i++)
        {
            taps[i] /= sum;
        }

        return taps;
    }

    private static short[] Interpolate(short[] input, int inputRate, int outputRate)
    {
        var outputCount = (int)Math.Round(input.Length * (double)outputRate / inputRate);
        var output = new short[outputCount];
        var step = (double)inputRate / outputRate;

        for (var i = 0; i < outputCount; i++)
        {
            var position = i * step;
            var index = (int)position;
            var fraction = position - index;
            var first = input[Math.Min(index, input.Length - 1)];
            var second = input[Math.Min(index + 1, input.Length - 1)];
            output[i] = (short)Math.Round(first + (second - first) * fraction);
        }

        return output;
    }

    private static bool HasAscii(byte[] bytes, int offset, string text)
    {
        if (offset + text.Length > bytes.Length)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (bytes[offset + i] != text[i])
            {
                return false;
            }
        }

        return true;
    }
}
