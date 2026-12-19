namespace NovaIvr.Telephony;

/// <summary>
/// A call handler that can decide whether a called number must be rejected before answer.
/// </summary>
public interface IRejectsCalledNumbers
{
    bool RejectsCalledNumber(string? calledNumber);
}
