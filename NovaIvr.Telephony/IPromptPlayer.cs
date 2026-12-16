namespace NovaIvr.Telephony;

/// <summary>How a prompt playback ended.</summary>
public enum PromptOutcome
{
    /// <summary>The whole file was played.</summary>
    Completed,

    /// <summary>A key stopped the playback, because interruptOnKey was true.</summary>
    InterruptedByKey,

    /// <summary>The call ended while the prompt was playing (BYE, CANCEL, maxCallSeconds or stop).</summary>
    CallEnded,

    /// <summary>The prompt could not be played. <see cref="PromptPlaybackResult.Reason"/> says why.</summary>
    Failed,
}

/// <summary>What one playback did.</summary>
public sealed class PromptPlaybackResult
{
    public PromptOutcome Outcome { get; init; } = PromptOutcome.Failed;

    /// <summary>The key that stopped the playback. '\0' when no key stopped it.</summary>
    public char Key { get; init; }

    /// <summary>The reason of a failure, or the detail of another outcome. Never empty for Failed.</summary>
    public string Reason { get; init; } = "";

    /// <summary>How many 20 ms frames were sent.</summary>
    public int FramesSent { get; init; }

    /// <summary>How long the playback took, including a pause for hold.</summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>The largest lateness of one frame against the 20 ms clock, in milliseconds.</summary>
    public double MaxTimingErrorMilliseconds { get; init; }

    /// <summary>The average lateness of one frame against the 20 ms clock, in milliseconds.</summary>
    public double AverageTimingErrorMilliseconds { get; init; }

    public string Describe()
    {
        var text = Outcome switch
        {
            PromptOutcome.Completed => "Completed",
            PromptOutcome.InterruptedByKey => $"InterruptedByKey ('{Key}')",
            PromptOutcome.CallEnded => "CallEnded",
            _ => "Failed",
        };

        return Reason.Length > 0 ? $"{text}: {Reason}" : text;
    }
}

/// <summary>
/// What the player needs from the call: the codec of the call and a way to send one frame.
/// A fake call can implement this, so the player is tested without SIP.
/// </summary>
public interface IPromptMediaSink
{
    /// <summary>The G.711 payload type of the call: 0 for PCMU, 8 for PCMA.</summary>
    byte PayloadType { get; }

    /// <summary>Sends <paramref name="count"/> samples of 8 kHz mono 16-bit audio as one RTP frame.</summary>
    void SendPromptFrame(short[] samples, int offset, int count, bool marker);
}

/// <summary>Plays a WAV prompt into the media stream of one call.</summary>
public interface IPromptPlayer
{
    /// <summary>
    /// Plays one prompt. Stops on a key when <paramref name="interruptOnKey"/> is true, on hold,
    /// or when <paramref name="cancellationToken"/> is cancelled (the call ended).
    /// </summary>
    Task<PromptPlaybackResult> PlayAsync(string fileName, bool interruptOnKey, CancellationToken cancellationToken);

    /// <summary>Gives a key that arrived during the playback. Only the first key of a playback is kept.</summary>
    void OfferKey(char digit);

    /// <summary>True while the caller is on hold: the playback sends no frame and keeps its position.</summary>
    bool IsPaused { get; set; }
}
