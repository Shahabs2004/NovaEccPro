using System.Net;
using System.Security.Claims;

namespace Nova.Portal;

/// <summary>The socket addresses of one connection: the peer and the address it was made to.</summary>
public sealed record PortalAddresses(IPAddress? Remote, IPAddress? Local);

public static class PortalPrincipal
{
    /// <summary>Builds the access context from the Windows token claims. Forwarded headers are never read.</summary>
    public static AccessContext Build(HttpContext context, PortalAddresses addresses)
    {
        var user = context.User;
        var authenticated = user?.Identity?.IsAuthenticated == true;
        var name = user?.FindFirst(ClaimTypes.Name)?.Value ?? user?.Identity?.Name ?? "";
        var sids = new List<string>();

        if (user is not null)
        {
            foreach (var claim in user.Claims)
            {
                if ((claim.Type == ClaimTypes.GroupSid || claim.Type == ClaimTypes.PrimaryGroupSid
                        || claim.Type == ClaimTypes.PrimarySid) && SidFormat.IsValid(claim.Value))
                    sids.Add(claim.Value);
            }
        }

        return new AccessContext(authenticated, name, sids, addresses.Remote, addresses.Local);
    }
}
