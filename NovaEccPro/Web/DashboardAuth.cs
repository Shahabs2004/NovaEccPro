using System.Security.Cryptography;
using System.Text;

namespace NovaEccPro.Web;

/// <summary>
/// The dashboard password gate. The password is checked here, on the server, and a signed
/// session cookie keeps the browser signed in. The signing key is random per process, so a
/// restart signs everyone out and a hand-made cookie cannot be forged.
/// </summary>
public static class DashboardAuth
{
    public const string CookieName = "nova.dashboard";
    public const string Password = "P@ssw0rd";

    private static readonly string SessionToken = Convert.ToHexString(
        HMACSHA256.HashData(
            RandomNumberGenerator.GetBytes(32),
            Encoding.UTF8.GetBytes("nova-dashboard-session")));

    public static bool PasswordMatches(string? password) =>
        password is not null && FixedTimeEquals(password, Password);

    public static bool HasSession(HttpRequest request) =>
        FixedTimeEquals(request.Cookies[CookieName] ?? string.Empty, SessionToken);

    public static void SignIn(HttpResponse response)
    {
        response.Cookies.Append(CookieName, SessionToken, new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromDays(30)
        });
    }

    public static void SignOut(HttpResponse response) =>
        response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });

    /// <summary>Compares digests so the comparison takes the same time whatever was supplied.</summary>
    private static bool FixedTimeEquals(string provided, string expected)
    {
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
