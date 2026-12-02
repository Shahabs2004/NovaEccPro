using System.Security.Cryptography;
using System.Text;

namespace NovaEccPro.Web;

/// <summary>
/// The dashboard password gate. The password is checked here, on the server, and a signed
/// session cookie keeps the browser signed in. The signing key is random per process, so a
/// restart signs everyone out and a hand-made cookie cannot be forged.
///
/// The password can be changed from the Settings tab; it is stored as a salted PBKDF2 hash
/// next to the other settings so it survives a rebuild. A fresh install has no hash and uses
/// <see cref="DefaultPassword"/>.
/// </summary>
public static class DashboardAuth
{
    public const string CookieName = "nova.dashboard";

    /// <summary>Used until a password is chosen in the Settings tab.</summary>
    public const string DefaultPassword = "P@ssw0rd";

    private const string HashScheme = "pbkdf2-sha256";
    private const int HashIterations = 100_000;
    private const int SaltBytes = 16;
    private const int KeyBytes = 32;

    private static readonly object Gate = new();
    private static string _sessionToken = NewSessionToken();

    private static string NewSessionToken() => Convert.ToHexString(
        HMACSHA256.HashData(
            RandomNumberGenerator.GetBytes(32),
            Encoding.UTF8.GetBytes("nova-dashboard-session")));

    public static bool PasswordMatches(string? password, SecuritySettings security)
    {
        if (password is null) return false;

        return string.IsNullOrEmpty(security.DashboardPasswordHash)
            ? FixedTimeEquals(password, DefaultPassword)
            : VerifyHash(password, security.DashboardPasswordHash);
    }

    /// <summary>Produces a self-describing hash: scheme$iterations$salt$key.</summary>
    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, HashIterations, HashAlgorithmName.SHA256, KeyBytes);

        return string.Join('$',
            HashScheme,
            HashIterations.ToString(),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(key));
    }

    public static bool HasSession(HttpRequest request)
    {
        string token;
        lock (Gate) token = _sessionToken;

        return FixedTimeEquals(request.Cookies[CookieName] ?? string.Empty, token);
    }

    public static void SignIn(HttpResponse response)
    {
        response.Cookies.Append(CookieName, SessionToken(), new CookieOptions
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

    /// <summary>
    /// Drops every existing session. Called after the password changes so browsers that were
    /// signed in with the old password have to sign in again.
    /// </summary>
    public static void ResetSessions()
    {
        lock (Gate) _sessionToken = NewSessionToken();
    }

    private static string SessionToken()
    {
        lock (Gate) return _sessionToken;
    }

    private static bool VerifyHash(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != HashScheme) return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations < 1_000) return false;

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expected.Length == 0) return false;

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Compares digests so the comparison takes the same time whatever was supplied.</summary>
    private static bool FixedTimeEquals(string provided, string expected)
    {
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
