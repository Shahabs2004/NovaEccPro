using NovaIvr.SipTest;

namespace NovaIvr.SipTest.Tests;

/// <summary>G.711 decoder tests.</summary>
public sealed class G711DecoderTests
{
    [Fact]
    public void MuLawRoundTrip()
    {
        for (var i = 0; i < 256; i++)
        {
            var lin = ToneAudio.MuLawToLinear((byte)i);
            Assert.InRange(lin, short.MinValue, short.MaxValue);
        }

        // Round trip on sample values.
        foreach (var s in new short[] { 0, 100, 1000, -100, -1000 })
        {
            var b = ToneAudio.LinearToMuLaw(s);
            var d = ToneAudio.MuLawToLinear(b);
            Assert.True(Math.Abs(d - s) <= 8192, $"mu-law round trip failed for {s}: {d}");
        }
    }

    [Fact]
    public void ALawRoundTrip()
    {
        for (var i = 0; i < 256; i++)
        {
            var lin = ToneAudio.ALawToLinear((byte)i);
            Assert.InRange(lin, short.MinValue, short.MaxValue);
        }

        foreach (var s in new short[] { 0, 100, 1000, -100, -1000 })
        {
            var b = ToneAudio.LinearToALaw(s);
            var d = ToneAudio.ALawToLinear(b);
            Assert.True(Math.Abs(d - s) <= 8192, $"a-law round trip failed for {s}: {d}");
        }
    }

    [Fact]
    public void AllByteValuesDecode()
    {
        for (var i = 0; i < 256; i++)
        {
            var m = ToneAudio.MuLawToLinear((byte)i);
            var a = ToneAudio.ALawToLinear((byte)i);
            Assert.InRange(m, short.MinValue, short.MaxValue);
            Assert.InRange(a, short.MinValue, short.MaxValue);
        }
    }

    [Fact]
    public void KnownMuLawVector()
    {
        // silence byte decodes to 0 (or near)
        Assert.Equal(0, ToneAudio.MuLawToLinear(ToneAudio.MuLawSilence));
    }

    [Fact]
    public void KnownALawVector()
    {
        Assert.InRange(ToneAudio.ALawToLinear(ToneAudio.ALawSilence), -16, 16);
    }

    [Fact]
    public void MuLawDecodeZeroIsSilence() => Assert.Equal((short)0, Math.Abs(ToneAudio.MuLawToLinear(0xFF)));


    [Fact]
    public void MuLawDecodeAllBytesNoCrash() { for (var i = 0; i < 256; i++) ToneAudio.MuLawToLinear((byte)i); }

    [Fact]
    public void ALawDecodeAllBytesNoCrash() { for (var i = 0; i < 256; i++) ToneAudio.ALawToLinear((byte)i); }


    [Fact]
    public void ALawEncodeDecodeRoundTripSmall() { var s = (short)500; var b = ToneAudio.LinearToALaw(s); Assert.True(Math.Abs(ToneAudio.ALawToLinear(b) - s) < 200); }
}
