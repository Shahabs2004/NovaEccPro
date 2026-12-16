namespace NovaIvr.Telephony;

/// <summary>What one call did. Written to the log at the end of the call.</summary>
public sealed class CallRecord
{
    private readonly List<string> _reInvites = new();
    private readonly System.Text.StringBuilder _keyDigits = new();
    private readonly object _sync = new();

    public string CallId { get; set; } = "";
    public string Caller { get; set; } = "";
    public string Called { get; set; } = "";
    public bool InviteHadSdp { get; set; }
    public string Codec { get; set; } = "none";
    public int CodecPayloadType { get; set; } = -1;
    public bool TelephoneEventOffered { get; set; }
    public int TelephoneEventPayloadType { get; set; } = -1;
    public string MediaMode { get; set; } = "";
    public bool LogKeyValues { get; set; }
    public int KeyEventsReceived { get; set; }
    public string PromptFile { get; set; } = "";
    public string PromptOutcome { get; set; } = "";
    public string PromptReason { get; set; } = "";
    public int PromptFramesSent { get; set; }
    public double PromptMaxTimingErrorMilliseconds { get; set; }
    public double PromptAverageTimingErrorMilliseconds { get; set; }
    public string CollectOutcome { get; set; } = "";
    public string CollectLastFailureReason { get; set; } = "";
    public string CollectDigits { get; set; } = "";
    public char CollectTerminatingKey { get; set; }
    public int CollectAttemptsUsed { get; set; }
    public int CollectIgnoredKeyCount { get; set; }
    public List<DigitAttemptResult> CollectAttemptDetails { get; set; } = new();
    public double CollectTotalElapsedSeconds { get; set; }
    public string RecordOutcome { get; set; } = "";
    public int RecordAttemptsUsed { get; set; }
    public List<VoiceRecordingAttemptResult> RecordAttemptDetails { get; set; } = new();
    public double RecordTotalElapsedSeconds { get; set; }
    public string DemoOutcome { get; set; } = "";
    public string GoodbyePromptFile { get; set; } = "";
    public string GoodbyePromptOutcome { get; set; } = "";
    public string LocalRtpEndPoint { get; set; } = "";
    public string RemoteRtpEndPoint { get; set; } = "(none)";
    public long RtpPacketsSent { get; set; }
    public long RtpPacketsReceived { get; set; }
    public long RtpPacketsIgnored { get; set; }
    public long RtcpPacketsReceived { get; set; }
    public long RtpSocketResets { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string EndReason { get; set; } = "";

    public IReadOnlyList<string> ReInvites
    {
        get { lock (_sync) { return _reInvites.ToArray(); } }
    }

    /// <summary>The digit characters received, in order. Empty when no digit came in.</summary>
    public string KeyDigits
    {
        get { lock (_sync) { return _keyDigits.ToString(); } }
    }

    public void AddReInvite(string kind)
    {
        lock (_sync) { _reInvites.Add($"{DateTimeOffset.Now:HH:mm:ss.fff} {kind}"); }
    }

    public void AddKeyDigit(char digit)
    {
        lock (_sync) { _keyDigits.Append(digit); }
    }

    public string Summary()
    {
        var seconds = EndedAt.HasValue ? (EndedAt.Value - StartedAt).TotalSeconds : 0;
        var keys = $"key events received={KeyEventsReceived}" +
                   (LogKeyValues ? $", digits={(KeyDigits.Length > 0 ? KeyDigits : "(none)")}" : "");
        var prompt = PromptFile.Length == 0
            ? "(none)"
            : $"{PromptFile} (outcome {PromptOutcome}, frames sent {PromptFramesSent}, " +
              $"max timing error {PromptMaxTimingErrorMilliseconds:F1} ms)";
        return $"Call summary [{CallId}]: caller={Caller}, called={Called}, " +
               $"INVITE had SDP={InviteHadSdp}, codec={Codec} (payload type {CodecPayloadType}), " +
               $"telephone-event offered={TelephoneEventOffered}" +
               (TelephoneEventPayloadType >= 0 ? $" (pt {TelephoneEventPayloadType})" : "") + ", " +
               $"media mode={MediaMode}, prompt={prompt}, " +
               $"local RTP={LocalRtpEndPoint}, remote RTP={RemoteRtpEndPoint}, " +
               keys + ", " +
               $"re-INVITE events={ReInvites.Count}" +
               (ReInvites.Count > 0 ? $" ({string.Join("; ", ReInvites)})" : "") + ", " +
               (CollectOutcome.Length > 0
                   ? $"collect outcome={CollectOutcome}, attempts={CollectAttemptsUsed}, digits count={CollectDigits.Length}, " +
                     $"ignored keys={CollectIgnoredKeyCount}, " +
                     $"terminating key={(CollectTerminatingKey == '\0' ? "none" : CollectTerminatingKey.ToString())}" +
                     (LogKeyValues ? $", digits={(CollectDigits.Length > 0 ? CollectDigits : "(none)")}" : "") + ", "
                   : "") +
               (RecordOutcome.Length > 0
                   ? $"record outcome={RecordOutcome}, attempts={RecordAttemptsUsed}, " +
                     $"total {RecordTotalElapsedSeconds:F1}s" +
                     (RecordAttemptDetails.Count > 0
                         ? $", files={string.Join(",", RecordAttemptDetails.Where(a => a.FileName.Length > 0).Select(a => a.FileName))}"
                         : "") + ", "
                   : "") +
               $"RTP sent={RtpPacketsSent}, RTP received={RtpPacketsReceived}, " +
               $"RTP ignored={RtpPacketsIgnored}, RTCP received={RtcpPacketsReceived}, " +
               $"RTP socket resets={RtpSocketResets}, " +
               $"duration={seconds:F1}s, ended because: {EndReason}";
    }
}
