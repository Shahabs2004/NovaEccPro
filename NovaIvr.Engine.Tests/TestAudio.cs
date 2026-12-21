using System.Net;
using System.Text;
using NovaIvr.Telephony;
using NovaIvr.Telephony.Tests;

namespace NovaIvr.Engine.Tests;

/// <summary>Writes valid 8 kHz mono 16-bit WAV prompts for the tests into a temporary folder.</summary>
internal sealed class TempAudioFolder : IDisposable
{
    public TempAudioFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nova-ivr-engine-audio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string WritePrompt(string name, double seconds = 0.5)
    {
        var frames = (int)(8000 * seconds);
        var samples = new short[frames];
        for (var i = 0; i < frames; i++)
        {
            samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 8000.0) * 4000);
        }

        var full = System.IO.Path.Combine(Path, name);
        File.WriteAllBytes(full, BuildWav(samples));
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

    private static byte[] BuildWav(short[] samples)
    {
        var data = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            data[i * 2] = (byte)samples[i];
            data[i * 2 + 1] = (byte)(samples[i] >> 8);
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(0);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(16000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(data.Length);
            writer.Write(data);
        }

        var bytes = stream.ToArray();
        BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 4);
        return bytes;
    }
}

internal static class TestVoice
{
    /// <summary>Sends <paramref name="packets"/> 20 ms G.711 speech packets to the server.</summary>
    public static async Task SendSpeechAsync(TestSipCaller caller, int packets)
    {
        var remote = caller.ServerMediaEndPoint!;
        var socket = caller.RtpSocket;
        ushort seq = 2000;
        uint ts = 2000;
        for (var i = 0; i < packets; i++)
        {
            var payload = new byte[160];
            for (var j = 0; j < 160; j++)
            {
                payload[j] = LinearToMuLaw(
                    (short)(Math.Sin(2 * Math.PI * 440 * (i * 160 + j) / 8000.0) * 8000));
            }

            var packet = new byte[12 + payload.Length];
            packet[0] = 0x80;
            packet[1] = 0;
            packet[2] = (byte)(seq >> 8);
            packet[3] = (byte)seq;
            packet[4] = (byte)(ts >> 24);
            packet[5] = (byte)(ts >> 16);
            packet[6] = (byte)(ts >> 8);
            packet[7] = (byte)ts;
            packet[8] = 0x11;
            packet[9] = 0x22;
            packet[10] = 0x33;
            packet[11] = 0x44;
            Array.Copy(payload, 0, packet, 12, payload.Length);
            await socket.SendAsync(packet, packet.Length, remote);
            seq++;
            ts += 160;
            await Task.Delay(20);
        }
    }

    private static byte LinearToMuLaw(short sample)
    {
        const int bias = 0x84;
        const int clip = 32635;
        var sign = (sample >> 8) & 0x80;
        if (sign != 0)
        {
            sample = (short)-sample;
        }

        if (sample > clip)
        {
            sample = clip;
        }

        sample += bias;
        var exponent = 7;
        for (var expMask = 0x4000; (sample & expMask) == 0 && exponent > 0; exponent--, expMask >>= 1)
        {
        }

        var mantissa = (sample >> (exponent + 3)) & 0x0F;
        return (byte)~(sign | (exponent << 4) | mantissa);
    }

    public static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 25000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }
}
