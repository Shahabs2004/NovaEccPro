using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// The decision that the media loop takes after the goodbye prompt: end the call, wait for the
/// caller to come off hold, or stay silent as before. Pure inputs and outputs, no clock and no SIP.
/// </summary>
public sealed class GoodbyeHangUpDecisionTests
{
    [Theory]
    [InlineData("Record", true, false, false, GoodbyeHangUpAction.HangUpNow)]
    [InlineData("record", true, false, false, GoodbyeHangUpAction.HangUpNow)]
    [InlineData("Collect", true, false, false, GoodbyeHangUpAction.HangUpNow)]
    public void RecordAndCollectHangUpAfterTheGoodbye(string mode, bool setting, bool held, bool ended, GoodbyeHangUpAction expected)
        => Assert.Equal(expected, GoodbyeHangUp.Decide(mode, setting, held, ended));

    [Fact]
    public void TheSettingOffKeepsTheOldBehaviour()
        => Assert.Equal(GoodbyeHangUpAction.StaySilent, GoodbyeHangUp.Decide("Record", false, false, false));

    [Theory]
    [InlineData("Prompt")]
    [InlineData("Silence")]
    [InlineData("TestTone")]
    public void TheOtherModesAreNeverEnded(string mode)
        => Assert.Equal(GoodbyeHangUpAction.StaySilent, GoodbyeHangUp.Decide(mode, true, false, false));

    [Fact]
    public void AheldCallWaitsForTheResume()
        => Assert.Equal(GoodbyeHangUpAction.WaitForResume, GoodbyeHangUp.Decide("Record", true, true, false));

    [Fact]
    public void AnEndedCallStaysSilentEvenWhenHeld()
        => Assert.Equal(GoodbyeHangUpAction.StaySilent, GoodbyeHangUp.Decide("Collect", true, true, true));

    [Fact]
    public void AnEndedCallStaysSilentWithoutHeld()
        => Assert.Equal(GoodbyeHangUpAction.StaySilent, GoodbyeHangUp.Decide("Record", true, false, true));
}
