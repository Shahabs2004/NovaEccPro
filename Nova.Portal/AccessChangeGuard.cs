namespace Nova.Portal;

public sealed record GuardResult(bool Allowed, string? Message)
{
    public static readonly GuardResult Ok = new(true, null);
    public static GuardResult Refuse(string message) => new(false, message);
}

/// <summary>Stops a save that would remove the access of the person who makes it.</summary>
public static class AccessChangeGuard
{
    public const string LockOutMessage =
        "Saving this list would remove your own access. Add a group you are a member of, or ask an emergency administrator.";

    public static GuardResult Check(AccessContext saver, AccessSettings current, AccessSettings candidate)
    {
        // An emergency or bootstrap saver may clear the list on purpose.
        var now = AccessEvaluator.Evaluate(saver, current);
        if (now.Allowed && now.Kind is AccessKind.Emergency or AccessKind.Bootstrap) return GuardResult.Ok;

        var after = AccessEvaluator.Evaluate(saver, candidate);
        return after.Allowed ? GuardResult.Ok : GuardResult.Refuse(LockOutMessage);
    }
}
