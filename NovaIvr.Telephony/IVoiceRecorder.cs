namespace NovaIvr.Telephony;

/// <summary>Records the caller's voice for one call.</summary>
public interface IVoiceRecorder
{
    Task<VoiceRecordingResult> RecordAsync(VoiceRecordingOptions options, CancellationToken cancellationToken);
}
