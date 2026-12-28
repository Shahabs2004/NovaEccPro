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

    public static GuardResult CheckWithConfirmation(AccessContext saver, AccessSettings current, AccessSettings candidate, bool confirmed = false)
    {
        // Domain savers keep the existing behavior and are never confirmable.
        var now = AccessEvaluator.Evaluate(saver, current);
        if (!(now.Allowed && now.Kind is AccessKind.Emergency or AccessKind.Bootstrap))
        {
            var after = AccessEvaluator.Evaluate(saver, candidate);
            return after.Allowed ? GuardResult.Ok : GuardResult.Refuse(LockOutMessage);
        }

        // Bootstrap or emergency saver: warn when the new allowed list contains none of
        // the saver's own session SIDs, unless the saver explicitly confirms the lock-out.
        var saverSids = new HashSet<string>(
            (saver.GroupSids ?? Array.Empty<string>()).Where(SidFormat.IsValid),
            StringComparer.OrdinalIgnoreCase);
        var overlap = (candidate.AllowedDomainGroups ?? Array.Empty<GroupEntry>())
            .Any(g => g is not null && SidFormat.IsValid(g.Sid) && saverSids.Contains(g.Sid!));

        if (!overlap && !confirmed)
            return GuardResult.Refuse(LockOutMessage);

        return GuardResult.Ok;
    }

    public static GuardResult Check(AccessContext saver, AccessSettings current, AccessSettings candidate, bool confirmed) =>
        CheckWithConfirmation(saver, current, candidate, confirmed);

    public static GuardResult CheckConfirmed(AccessContext saver, AccessSettings current, AccessSettings candidate, bool confirmed = true) =>
        CheckWithConfirmation(saver, current, candidate, confirmed);

    public static GuardResult CheckWithConfirm(AccessContext saver, AccessSettings current, AccessSettings candidate, bool confirmed = false) =>
        CheckWithConfirmation(saver, current, candidate, confirmed);
}