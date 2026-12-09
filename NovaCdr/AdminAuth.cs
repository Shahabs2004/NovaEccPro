using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NovaCdr;

/// <summary>
/// The single admin password: salted PBKDF2 hashes, server-side sessions and a limit on wrong
/// guesses. An empty stored hash means the built-in default password is used, as in Nova ECC Pro.
/// </summary>
public static class PasswordHasher
{
    private const string Scheme = "pbkdf2-sha256";
    private const int Iterations = 210_000;
    private const int SaltBytes = 16;
    private const int KeyBytes = 32;

    public const int MinLength = 10;
    public const int MaxLength = 200;

    /// <summary>Used until a password is chosen during setup, as in Nova ECC Pro.</summary>
    public const string DefaultPassword = "P@ssw0rd";

    /// <summary>Self-describing: scheme$iterations$salt$key.</summary>
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeyBytes);
        return string.Join('$', Scheme, Iterations.ToString(), Convert.ToBase64String(salt), Convert.ToBase64String(key));
    }

    public static bool Verify(string? password, string stored)
    {
        if (password is null || password.Length > MaxLength) return false;

        if (string.IsNullOrEmpty(stored))
            return FixedTimeEquals(password, DefaultPassword);

        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme) return false;
        if (!int.TryParse(parts[1], out var iterations) || iterations < 1_000) return false;

        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException) { return false; }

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

/// <summary>Random session tokens that expire. All of them are dropped when the password changes.</summary>
public sealed class SessionStore
{
    public const string CookieName = "nova.cdr";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _expiry = new(StringComparer.Ordinal);

    public SessionStore(TimeProvider clock) => _clock = clock;

    public string Start()
    {
        Sweep();
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _expiry[token] = _clock.GetUtcNow() + Lifetime;
        return token;
    }

    public bool IsValid(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_expiry.TryGetValue(token, out var until)) return false;
        if (until > _clock.GetUtcNow()) return true;

        _expiry.TryRemove(token, out _);
        return false;
    }

    public void End(string? token)
    {
        if (!string.IsNullOrEmpty(token)) _expiry.TryRemove(token, out _);
    }

    public void EndAll() => _expiry.Clear();

    private void Sweep()
    {
        var now = _clock.GetUtcNow();
        foreach (var pair in _expiry)
            if (pair.Value <= now) _expiry.TryRemove(pair.Key, out _);
    }
}

/// <summary>After <see cref="MaxFailures"/> wrong passwords from one address, that address waits.</summary>
public sealed class LoginLimiter
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan CoolOff = TimeSpan.FromMinutes(5);

    private sealed record Record(int Failures, DateTimeOffset Since);

    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Record> _records = new(StringComparer.Ordinal);

    public LoginLimiter(TimeProvider clock) => _clock = clock;

    public static string KeyFor(IPAddress? address) =>
        address is null ? "unknown" : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    /// <summary>How long this address must still wait, or null when it may try.</summary>
    public TimeSpan? WaitFor(string key)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(key, out var record)) return null;

            var left = record.Since + CoolOff - _clock.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                _records.Remove(key);
                return null;
            }

            return record.Failures >= MaxFailures ? left : null;
        }
    }

    public void Failed(string key)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (_records.TryGetValue(key, out var old) && old.Since + CoolOff > now)
                _records[key] = old with { Failures = old.Failures + 1 };
            else
                _records[key] = new Record(1, now);

            if (_records.Count > 10_000) // bounded memory under a flood of addresses
                foreach (var stale in _records.Where(r => r.Value.Since + CoolOff <= now).Select(r => r.Key).ToList())
                    _records.Remove(stale);
        }
    }

    public void Succeeded(string key)
    {
        lock (_gate) _records.Remove(key);
    }
}
