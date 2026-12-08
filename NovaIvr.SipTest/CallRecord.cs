namespace NovaIvr.SipTest;

/// <summary>What one call did. Written to the log at the end of the call.</summary>
public sealed class CallRecord
{
    private readonly List<string> _digits = new();
    private readonly List<string> _reInvites = new();
    private readonly object _sync = new();

    public string CallId { get; set; } = "";
    public string Caller { get; set; } = "";
    public string Called { get; set; } = "";
    public bool InviteHadSdp { get; set; }
    public string Codec { get; set; } = "none";
    public bool TelephoneEventOffered { get; set; }
    public int TelephoneEventPayloadType { get; set; } = -1;
    public long RtpPacketsSent { get; set; }
    public long RtpPacketsReceived { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string EndReason { get; set; } = "";

    public IReadOnlyList<string> Digits
    {
        get { lock (_sync) { return _digits.ToArray(); } }
    }

    public string DigitsText
    {
        get { lock (_sync) { return string.Concat(_digits); } }
    }

    public IReadOnlyList<string> ReInvites
    {
        get { lock (_sync) { return _reInvites.ToArray(); } }
    }

    public void AddDigit(string digit)
    {
        lock (_sync) { _digits.Add(digit); }
    }

    public void AddReInvite(string kind)
    {
        lock (_sync) { _reInvites.Add($"{DateTimeOffset.Now:HH:mm:ss.fff} {kind}"); }
    }

    public string Summary()
    {
        var seconds = EndedAt.HasValue ? (EndedAt.Value - StartedAt).TotalSeconds : 0;
        return $"Call summary [{CallId}]: caller={Caller}, called={Called}, " +
               $"INVITE had SDP={InviteHadSdp}, codec={Codec}, " +
               $"telephone-event offered={TelephoneEventOffered}" +
               (TelephoneEventPayloadType >= 0 ? $" (pt {TelephoneEventPayloadType})" : "") + ", " +
               $"digits={DigitsText}, re-INVITE events={ReInvites.Count}" +
               (ReInvites.Count > 0 ? $" ({string.Join("; ", ReInvites)})" : "") + ", " +
               $"RTP sent={RtpPacketsSent}, RTP received={RtpPacketsReceived}, " +
               $"duration={seconds:F1}s, ended because: {EndReason}";
    }
}
