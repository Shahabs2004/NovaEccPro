namespace NovaIvr.Telephony;

/// <summary>What the media loop does when the goodbye prompt has finished.</summary>
public enum GoodbyeHangUpAction
{
    /// <summary>Keep the call open and send silence. This is the old behaviour.</summary>
    StaySilent,

    /// <summary>Wait the configured delay, then end the call with BYE.</summary>
    HangUpNow,

    /// <summary>The caller is on hold. Wait until the call resumes or ends.</summary>
    WaitForResume,
}

/// <summary>
/// Decides the end of a Record or Collect call after the goodbye prompt. Pure inputs and outputs,
/// so the rule is tested without a call. Only Record and Collect have a goodbye prompt.
/// </summary>
internal static class GoodbyeHangUp
{
    /// <summary>True for the media modes that play a goodbye prompt.</summary>
    public static bool IsRecordOrCollect(string? mediaMode)
        => string.Equals(mediaMode, "Record", StringComparison.OrdinalIgnoreCase)
           || string.Equals(mediaMode, "Collect", StringComparison.OrdinalIgnoreCase)
           || string.Equals(mediaMode, "Demo", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The action after the goodbye prompt. A call that already ended never gets a BYE, and a held
    /// call waits for the resume first.
    /// </summary>
    public static GoodbyeHangUpAction Decide(string? mediaMode, bool hangUpAfterGoodbye, bool held, bool callEnded)
    {
        if (callEnded)
        {
            return GoodbyeHangUpAction.StaySilent;
        }

        if (!hangUpAfterGoodbye || !IsRecordOrCollect(mediaMode))
        {
            return GoodbyeHangUpAction.StaySilent;
        }

        return held ? GoodbyeHangUpAction.WaitForResume : GoodbyeHangUpAction.HangUpNow;
    }
}
