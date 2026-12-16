using NovaIvr.Telephony;

public class PostGoodbyeTests
{
    [Fact]
    public void RecordModeSendsSilence() => Assert.True(CallSession.SendsSilenceAfterGoodbye("Record"));

    [Fact]
    public void TestToneModeSendsTone() => Assert.False(CallSession.SendsSilenceAfterGoodbye("TestTone"));
}
