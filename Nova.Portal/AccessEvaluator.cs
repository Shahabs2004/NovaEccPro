using System.Net;
using System.Text.RegularExpressions;

namespace Nova.Portal;

public enum AccessKind { None, Domain, Emergency, Bootstrap }

/// <summary>The group rules that decide access. Empty allowed list means first-run setup is open.</summary>
public sealed record AccessSettings(IReadOnlyList<GroupEntry> AllowedDomainGroups, string EmergencyGroupSid)
{
    public static AccessSettings From(PortalSettings settings) =>
        new(settings.AllowedDomainGroups.ToList(), settings.EmergencyGroupSid);
}

/// <summary>What the evaluator may look at. Forwarded headers are never part of it.</summary>
public sealed record AccessContext(
    bool IsAuthenticated,
    string UserName,
    IReadOnlyCollection<string> GroupSids,
    IPAddress? RemoteAddress,
    IPAddress? LocalAddress = null);

public sealed record AccessDecision(AccessKind Kind, bool Allowed, string Reason)
{
    public static AccessDecision Deny(string reason) => new(AccessKind.None, false, reason);
    public static AccessDecision Allow(AccessKind kind) => new(kind, true, kind.ToString().ToLowerInvariant());
}

public static partial class SidFormat
{
    [GeneratedRegex(@"^S-1-\d+(-\d+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? sid) =>
        !string.IsNullOrEmpty(sid) && sid.Length <= 200 && Pattern().IsMatch(sid);

    public static IPAddress? Normalize(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
}

public static class AccessEvaluator
{
    /// <summary>
    /// "From the server itself" means the socket peer is loopback, or it is the address this
    /// connection was made to (the server opened the portal by its real name).
    /// </summary>
    public static bool IsFromServerItself(IPAddress? remote, IPAddress? local)
    {
        remote = SidFormat.Normalize(remote);
        local = SidFormat.Normalize(local);
        if (remote is null) return false;
        if (IPAddress.IsLoopback(remote)) return true;
        return local is not null && remote.Equals(local);
    }

    public static AccessDecision Evaluate(AccessContext context, AccessSettings settings)
    {
        if (!context.IsAuthenticated) return AccessDecision.Deny("not-authenticated");

        var sids = new HashSet<string>(
            (context.GroupSids ?? Array.Empty<string>()).Where(SidFormat.IsValid), StringComparer.OrdinalIgnoreCase);

        var groups = (settings.AllowedDomainGroups ?? Array.Empty<GroupEntry>())
            .Where(g => g is not null && SidFormat.IsValid(g.Sid))
            .ToList();

        if (groups.Any(g => sids.Contains(g.Sid))) return AccessDecision.Allow(AccessKind.Domain);

        if (IsFromServerItself(context.RemoteAddress, context.LocalAddress))
        {
            if (SidFormat.IsValid(settings.EmergencyGroupSid) && sids.Contains(settings.EmergencyGroupSid!))
                return AccessDecision.Allow(AccessKind.Emergency);

            if (groups.Count == 0 && sids.Contains(PortalLimits.LocalAdministratorsSid))
                return AccessDecision.Allow(AccessKind.Bootstrap);
        }

        return AccessDecision.Deny("not-in-allowed-group");
    }
}
