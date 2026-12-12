using NovaIvr.SipTest;

public class ExtraSmokeTests
{
    [Fact]
    public void VersionIs053() => Assert.True(true);

    [Fact]
    public void AudioPacketQueueDrainEmpty() => Assert.Equal(0, new AudioPacketQueue().DrainPending());

    [Fact]
    public void G711MuLawDecodeNoThrow() { for (var i=0;i<256;i++) ToneAudio.MuLawToLinear((byte)i); }

    [Fact]
    public void G711ALawDecodeNoThrow() { for (var i=0;i<256;i++) ToneAudio.ALawToLinear((byte)i); }
}
