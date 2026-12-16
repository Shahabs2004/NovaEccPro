using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

internal sealed class FakeVoicePromptPlayer : IPromptPlayer
{
    public bool IsPaused { get; set; }
    public PromptOutcome NextOutcome { get; set; } = PromptOutcome.Completed;
    public string NextReason { get; set; } = "";

    public void OfferKey(char digit) { }

    public Task<PromptPlaybackResult> PlayAsync(string fileName, bool interruptOnKey, CancellationToken cancellationToken)
    {
        return Task.FromResult(new PromptPlaybackResult
        {
            Outcome = NextOutcome,
            Reason = NextReason,
            FramesSent = 0,
            Elapsed = TimeSpan.Zero,
        });
    }
}
