using System.Security.Cryptography;

namespace Nova.Portal;

public static class PortalCookies
{
    /// <summary>256 random bits: 64 hex characters.</summary>
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static CookieOptions Options(bool isHttps) => new()
    {
        HttpOnly = true,
        IsEssential = true,
        SameSite = SameSiteMode.Strict,
        Secure = isHttps,
        Path = "/",
        MaxAge = PortalLimits.SessionAbsolute
    };
}
