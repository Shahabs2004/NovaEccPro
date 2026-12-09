namespace NovaIvr.Workflow;

/// <summary>The settings of one digit collection: what to play and what to accept.</summary>
public sealed record DigitsRequest(string Prompt, int MinDigits, int MaxDigits, string EndKey, int TimeoutSeconds);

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

    Task<bool> IsBlacklistedAsync(string? callerId, CancellationToken cancellationToken);
}
