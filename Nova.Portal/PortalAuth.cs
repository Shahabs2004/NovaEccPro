using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.Extensions.DependencyInjection;

namespace Nova.Portal;

/// <summary>The one shared registration of Windows sign-in, so Program.cs and tests cannot drift apart.</summary>
public static class PortalAuth
{
    public static IServiceCollection AddPortalAuthentication(IServiceCollection services)
    {
        services.AddAuthentication(NegotiateDefaults.AuthenticationScheme).AddNegotiate();
        return services;
    }
}