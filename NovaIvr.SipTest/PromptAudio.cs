using System.Text;

namespace NovaIvr.SipTest;

/// <summary>Prompt audio: 8 kHz, 16-bit, mono samples. Plus the G.711 encoders.</summary>
public static class PromptAudio
{
    public const int SampleRate = 8000;

    /// <summary>Loads a WAV file. Throws a clear message when the format is wrong.</summary>
    public static short[] LoadWav(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (IOException ex)
        {
            throw new SipTestConfigurationException($"The prompt file '{path}' cannot be read: {ex.Message}");
        }

        if (bytes.Length < 44 ||
            Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new SipTestConfigurationException($"The prompt file '{path}' is not a WAV file.");
        }

        int format = -1, channels = -1, rate = -1, bits = -1;
        int dataOffset = -1, dataLength = 0;
        var position = 12;
        while (position + 8 <= bytes.Length)
        {
            var chunkId = Encoding.ASCII.GetString(bytes, position, 4);
            var chunkSize = BitConverter.ToInt32(bytes, position + 4);
            var body = position + 8;

            if (chunkId == "fmt " && body + 16 <= bytes.Length)
            {
                format = BitConverter.ToInt16(bytes, body);
                channels = BitConverter.ToInt16(bytes, body + 2);
                rate = BitConverter.ToInt32(bytes, body + 4);
                bits = BitConverter.ToInt16(bytes, body + 14);
            }
            else if (chunkId == "data")
            {
                dataOffset = body;
                dataLength = Math.Min(chunkSize, bytes.Length - body);
            }

            if (chunkSize < 0)
            {
                break;
            }

            position = body + chunkSize + (chunkSize % 2);
        }

        if (format < 0 || dataOffset < 0)
        {
            throw new SipTestConfigurationException($"The prompt file '{path}' has no fmt or data chunk.");
        }

        if (format != 1 || channels != 1 || rate != SampleRate || bits != 16)
        {
            throw new SipTestConfigurationException(
                $"The prompt file '{path}' is {rate} Hz, {bits}-bit, {channels} channel(s), format {format}. " +
                $"It must be 8 kHz, 16-bit, mono, PCM WAV. Convert it, for example: ffmpeg -i in.wav -ar 8000 -ac 1 -sample_fmt s16 out.wav");
        }

        var samples = new short[dataLength / 2];
        Buffer.BlockCopy(bytes, dataOffset, samples, 0, samples.Length * 2);
        return samples;
    }

    /// <summary>A tone used when no prompt file is given.</summary>
    public static short[] GenerateTone(double seconds = 1.0, double frequency = 1000)
    {
        var count = (int)(SampleRate * seconds);
        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (short)(Math.Sin(2 * Math.PI * frequency * i / SampleRate) * 8000);
        }

        return samples;
    }

    /// <summary>The short tone played after '#', before the hang-up.</summary>
    public static short[] AckTone() => GenerateTone(0.4, 1400);

    public static short[] Resolve(string promptWav)
        => string.IsNullOrWhiteSpace(promptWav) ? GenerateTone() : LoadWav(promptWav);

    /// <summary>G.711 mu-law encoding (Sun reference algorithm).</summary>
    public static byte LinearToMuLaw(short sample)
    {
        const int clip = 32635;
        var mask = 0xFF;
        var value = sample >> 2;
        if (value < 0)
        {
            value = -value;
            mask = 0x7F;
        }

        if (value > clip)
        {
            value = clip;
        }

        value += 0x84 >> 2;

        var segment = 0;
        int[] ends = { 0x3F, 0x7F, 0xFF, 0x1FF, 0x3FF, 0x7FF, 0xFFF, 0x1FFF };
        for (; segment < 8; segment++)
        {
            if (value <= ends[segment])
            {
                break;
            }
        }

        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        var code = (segment << 4) | ((value >> (segment + 1)) & 0xF);
        return (byte)(code ^ mask);
    }

    /// <summary>G.711 A-law encoding (Sun reference algorithm).</summary>
    public static byte LinearToALaw(short sample)
    {
        int mask;
        var value = sample >> 3;
        if (value >= 0)
        {
            mask = 0xD5;
        }
        else
        {
            mask = 0x55;
            value = -value - 1;
        }

        var segment = 0;
        int[] ends = { 0x1F, 0x3F, 0x7F, 0xFF, 0x1FF, 0x3FF, 0x7FF, 0xFFF };
        for (; segment < 8; segment++)
        {
            if (value <= ends[segment])
            {
                break;
            }
        }

        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        var code = (segment << 4) | ((value >> (segment + 1)) & 0xF);
        return (byte)(code ^ mask);
    }
}
