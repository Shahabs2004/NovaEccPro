namespace NovaIvr.Telephony;

/// <summary>
/// Audio for the test call: a tone on, then silence, then again. No audio file is needed.
/// Also the G.711 encoders and the G.711 silence byte.
/// </summary>
internal static class ToneAudio
{
    public const int SampleRate = 8000;

    /// <summary>The G.711 mu-law byte for silence (digital zero).</summary>
    public const byte MuLawSilence = 0xFF;

    /// <summary>The G.711 A-law byte for silence (digital zero).</summary>
    public const byte ALawSilence = 0xD5;

    /// <summary>
    /// Returns <paramref name="count"/> samples that start at <paramref name="offset"/> in the
    /// tone-on / silence pattern. A sine wave while the tone is on, zero during the silence.
    /// </summary>
    public static short[] Generate(int frequency, int onMilliseconds, int offMilliseconds, int offset, int count)
    {
        var onSamples = Math.Max(1, SampleRate * onMilliseconds / 1000);
        var offSamples = Math.Max(0, SampleRate * offMilliseconds / 1000);
        var period = onSamples + offSamples;
        var samples = new short[count];

        for (var i = 0; i < count; i++)
        {
            var position = (offset + i) % period;
            samples[i] = position < onSamples
                ? (short)(Math.Sin(2 * Math.PI * frequency * position / SampleRate) * 8000)
                : (short)0;
        }

        return samples;
    }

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

    /// <summary>G.711 mu-law decoding to 16-bit linear (Sun reference algorithm).</summary>
    public static short MuLawToLinear(byte ulaw)
    {
        ulaw = (byte)~ulaw;
        var t = ((ulaw & 0x0F) << 3) + 0x84;
        t <<= (ulaw & 0x70) >> 4;
        var sample = t - 0x84;
        return (ulaw & 0x80) != 0 ? (short)sample : (short)-sample;
    }

    /// <summary>G.711 A-law decoding to 16-bit linear (Sun reference algorithm).</summary>
    public static short ALawToLinear(byte alaw)
    {
        alaw ^= 0x55;
        var t = (alaw & 0x0F) << 4;
        var segment = (alaw & 0x70) >> 4;
        if (segment != 0)
        {
            t += 0x100;
            t <<= segment - 1;
        }
        else
        {
            t += 0x08;
        }

        return (alaw & 0x80) != 0 ? (short)t : (short)-t;
    }
}
