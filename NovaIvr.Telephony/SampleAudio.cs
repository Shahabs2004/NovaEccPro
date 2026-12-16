using System.Text;

namespace NovaIvr.Telephony;

/// <summary>
/// The four placeholder prompts. Each one is 3 s of 8 kHz mono 16-bit tone beeps: 1, 2, 3 and 4 beeps.
/// They only prove that playback works; real recordings replace them under the same names.
/// </summary>
public static class SampleAudio
{
    /// <summary>The file names of the placeholders, in the order of the beeps.</summary>
    public static readonly string[] FileNames = { "greeting.wav", "code.wav", "problem.wav", "goodbye.wav" };

    public const int Seconds = 3;

    private const int SampleRate = 8000;
    private const int ToneFrequency = 600;
    private const double Amplitude = 6000;
    private const int BeepMilliseconds = 250;
    private const int LeadInMilliseconds = 200;

    /// <summary>A complete WAV file with <paramref name="beeps"/> short tone beeps.</summary>
    public static byte[] BuildWav(int beeps)
    {
        var samples = new short[SampleRate * Seconds];
        var beepSamples = SampleRate * BeepMilliseconds / 1000;
        var gapSamples = SampleRate * BeepMilliseconds / 1000;
        var leadIn = SampleRate * LeadInMilliseconds / 1000;
        var rampSamples = SampleRate * 10 / 1000; // 10 ms, so the beep does not click

        for (var beep = 0; beep < beeps; beep++)
        {
            var start = leadIn + beep * (beepSamples + gapSamples);
            for (var i = 0; i < beepSamples && start + i < samples.Length; i++)
            {
                var envelope = 1.0;
                if (i < rampSamples)
                {
                    envelope = i / (double)rampSamples;
                }
                else if (i > beepSamples - rampSamples)
                {
                    envelope = (beepSamples - i) / (double)rampSamples;
                }

                samples[start + i] =
                    (short)(Math.Sin(2 * Math.PI * ToneFrequency * i / SampleRate) * Amplitude * envelope);
            }
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            var dataBytes = samples.Length * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);                                          // PCM
            writer.Write((short)1);                                          // mono
            writer.Write(SampleRate);
            writer.Write(SampleRate * 2);                                    // byte rate
            writer.Write((short)2);                                          // block align
            writer.Write((short)16);                                         // bits
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);
            foreach (var sample in samples)
            {
                writer.Write(sample);
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Writes the placeholders that are not in <paramref name="folder"/> yet and returns the names it wrote.
    /// An existing file is never overwritten.
    /// </summary>
    public static IReadOnlyList<string> EnsureFiles(string folder)
    {
        Directory.CreateDirectory(folder);
        var written = new List<string>();
        for (var i = 0; i < FileNames.Length; i++)
        {
            var path = Path.Combine(folder, FileNames[i]);
            if (File.Exists(path))
            {
                continue;
            }

            File.WriteAllBytes(path, BuildWav(i + 1));
            written.Add(FileNames[i]);
        }

        return written;
    }
}
