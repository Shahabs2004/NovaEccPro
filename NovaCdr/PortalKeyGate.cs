using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace NovaCdr;

/// <summary>
/// Decides whether a request is "portal-authenticated": it carries the X-Nova-Portal-Key header,
/// the configured hash is non-empty and matches, and the connection comes from loopback.
/// Never reads forwarded headers. Rejected attempts are logged at most once per minute per address.
/// No log line ever contains the key or the hash.
/// </summary>
public sealed class PortalKeyGate
{
    public const string HeaderName = "X-Nova-Portal-Key";
    public const int MinKeyLength = 32;
    public const int MaxKeyLength = 200;
    public const int MaxTrackedAddresses = 1000;

    private readonly ILogger<PortalKeyGate> _logger;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastWarning = new(StringComparer.Ordinal);

    public PortalKeyGate(ILogger<PortalKeyGate> logger, Func<DateTimeOffset>? now = null)
    {
        _logger = logger;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public static string HashKey(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public bool IsPortalAuthenticated(string? providedKey, string? configuredHash, IPAddress? remoteAddress)
    {
        var remote = remoteAddress;
        var mapped = remote is null
            ? null
            : (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
        var isLoopback = mapped is not null && IPAddress.IsLoopback(mapped);
        var addressText = remote?.ToString() ?? "unknown";

        var headerPresent = !string.IsNullOrWhiteSpace(providedKey);

        // No header means a normal request; not an attempt, no log.
        if (!headerPresent)
            return false;

        var configured = (configuredHash ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(configured))
        {
            Warn(addressText, "portal key not configured");
            return false;
        }

        if (!IsHexSha256(configured))
        {
            Warn(addressText, "PortalKeyHash is not valid; portal key is disabled");
            return false;
        }

        if (!isLoopback)
        {
            Warn(addressText, "request not from loopback");
            return false;
        }

        byte[] configuredBytes;
        try
        {
            configuredBytes = Convert.FromHexString(configured);
        }
        catch (FormatException)
        {
            Warn(addressText, "portal key not configured");
            return false;
        }

        var providedDigest = SHA256.HashData(Encoding.UTF8.GetBytes(providedKey!.Trim()));
        if (!CryptographicOperations.FixedTimeEquals(providedDigest, configuredBytes))
        {
            Warn(addressText, "invalid portal key");
            return false;
        }

        return true;
    }

    private static bool IsHexSha256(string value)
    {
        if (value.Length != 64) return false;
        foreach (var c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
    }

    private void Warn(string address, string reason)
    {
        lock (_gate)
        {
            if (_lastWarning.Count >= MaxTrackedAddresses)
            {
                // Drop the oldest entries.
                var oldest = _lastWarning.OrderBy(kv => kv.Value)
                    .Take(_lastWarning.Count - MaxTrackedAddresses + 1)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in oldest) _lastWarning.Remove(k);
            }

            var now = _now();
            if (_lastWarning.TryGetValue(address, out var last) && now - last < TimeSpan.FromMinutes(1))
                return;
            _lastWarning[address] = now;
        }

        _logger.LogWarning("Portal key rejected from {Address}: {Reason}", address, reason);
    }
}
