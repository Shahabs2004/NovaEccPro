namespace NovaIvr.Workflow;

/// <summary>How one recording attempt ended.</summary>
public enum RecordOutcome
{
    Recorded,
    Silent,
    Failed,
    CallerHungUp,
}

/// <summary>The settings of one recording attempt.</summary>
public sealed record RecordRequest(string Prompt, int MaxSeconds, int MinSeconds, int SilenceTimeoutSeconds, string EndKey);

/// <summary>The result of one recording attempt.</summary>
public sealed record RecordResult(RecordOutcome Outcome, string RecordingPath = "", double DurationSeconds = 0)
{
    public static RecordResult Recorded(string recordingPath = "", double durationSeconds = 0)
        => new(RecordOutcome.Recorded, recordingPath, durationSeconds);

    public static RecordResult Silent() => new(RecordOutcome.Silent);

    public static RecordResult Failed() => new(RecordOutcome.Failed);

    public static RecordResult CallerHungUp() => new(RecordOutcome.CallerHungUp);
}

/// <summary>The settings of one digit collection: what to play and what to accept.</summary>
public sealed record DigitsRequest(string Prompt, int MinDigits, int MaxDigits, string EndKey, int TimeoutSeconds)
{
    /// <summary>The keys that count as digits. Default "0123456789". Menu adds '#' and '*'.</summary>
    public string AllowedDigits { get; init; } = "0123456789";
}

/// <summary>How one digit collection ended.</summary>
public enum DigitsOutcome
{
    Received,
    TimedOut,
    CallerHungUp,
}

/// <summary>The result of one digit collection.</summary>
public sealed record DigitsResult(DigitsOutcome Outcome, string Digits = "")
{
    public static DigitsResult Received(string digits) => new(DigitsOutcome.Received, digits);

    public static DigitsResult TimedOut() => new(DigitsOutcome.TimedOut);

    public static DigitsResult CallerHungUp() => new(DigitsOutcome.CallerHungUp);
}

/// <summary>
/// What a workflow can do with a call. The interpreter uses only this interface.
/// It has no audio file or SIP type.
/// </summary>
public interface ICallChannel
{
    string CallId { get; }

    string? CallerId { get; }

    string? CalledNumber { get; }

    Task PlayAsync(string audioName, CancellationToken cancellationToken);

    Task<DigitsResult> CollectDigitsAsync(DigitsRequest request, CancellationToken cancellationToken);

    Task<RecordResult> RecordAsync(RecordRequest request, CancellationToken cancellationToken);

    Task<bool> IsBlacklistedAsync(string? callerId, CancellationToken cancellationToken);
}
