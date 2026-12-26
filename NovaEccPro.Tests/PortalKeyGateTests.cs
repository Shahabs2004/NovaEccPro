using System.Net;
using Microsoft.Extensions.Logging;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

public sealed class ListLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();
    public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Messages.Add(formatter(state, exception));
}

public sealed class NullScope : IDisposable
{
    public static readonly NullScope Instance = new();
    public void Dispose() { }
}

public class PortalKeyGateTests
{
    private const string FakeKey = "this-is-a-fake-test-key-1234567890";

    private static PortalKeyGate MakeGate(ListLogger<PortalKeyGate>? logger = null, Func<DateTimeOffset>? now = null)
        => new PortalKeyGate(logger ?? new ListLogger<PortalKeyGate>(), now);

    [Fact]
    public void HashKey_ReturnsLowercaseHex()
    {
        var hash = PortalKeyGate.HashKey(FakeKey);
        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void IsPortalAuthenticated_NoHeader_ReturnsFalse()
    {
        var gate = MakeGate();
        Assert.False(gate.IsPortalAuthenticated(null, PortalKeyGate.HashKey(FakeKey), IPAddress.Loopback));
        Assert.False(gate.IsPortalAuthenticated("   ", PortalKeyGate.HashKey(FakeKey), IPAddress.Loopback));
    }

    [Fact]
    public void IsPortalAuthenticated_NoConfiguredHash_ReturnsFalse()
    {
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        Assert.False(gate.IsPortalAuthenticated(FakeKey, "", IPAddress.Loopback));
        Assert.False(gate.IsPortalAuthenticated(FakeKey, "   ", IPAddress.Loopback));
        Assert.Contains(logger.Messages, m => m.Contains("not configured", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsPortalAuthenticated_InvalidStoredHashDisablesPortalAuth()
    {
        var gate = MakeGate();
        Assert.False(gate.IsPortalAuthenticated(FakeKey, "not-hex", IPAddress.Loopback));
        Assert.False(gate.IsPortalAuthenticated(FakeKey, "abc123", IPAddress.Loopback));
        Assert.False(gate.IsPortalAuthenticated(FakeKey, new string('g', 64), IPAddress.Loopback));
    }

    [Fact]
    public void IsPortalAuthenticated_Base64HashIsNotAccepted()
    {
        // A base64-encoded digest must NOT be accepted (hex only).
        var hex = PortalKeyGate.HashKey(FakeKey);
        var bytes = Convert.FromHexString(hex);
        var b64 = Convert.ToBase64String(bytes);
        var gate = MakeGate();
        Assert.False(gate.IsPortalAuthenticated(FakeKey, b64, IPAddress.Loopback));
    }

    [Fact]
    public void IsPortalAuthenticated_NonLoopbackAddress_ReturnsFalse()
    {
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        var hash = PortalKeyGate.HashKey(FakeKey);
        var remote = IPAddress.Parse("10.0.0.5");
        Assert.False(gate.IsPortalAuthenticated(FakeKey, hash, remote));
        Assert.Contains(logger.Messages, m => m.Contains("loopback", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsPortalAuthenticated_WrongKey_ReturnsFalse()
    {
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        var hash = PortalKeyGate.HashKey(FakeKey);
        Assert.False(gate.IsPortalAuthenticated("wrong-key-value-1234567890", hash, IPAddress.Loopback));
        Assert.Contains(logger.Messages, m => m.Contains("invalid", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IsPortalAuthenticated_CorrectKey_Loopback_ReturnsTrue()
    {
        var gate = MakeGate();
        var hash = PortalKeyGate.HashKey(FakeKey);
        Assert.True(gate.IsPortalAuthenticated(FakeKey, hash, IPAddress.Loopback));
    }

    [Fact]
    public void IsPortalAuthenticated_Ipv4MappedLoopback_ReturnsTrue()
    {
        var gate = MakeGate();
        var hash = PortalKeyGate.HashKey(FakeKey);
        var mapped = IPAddress.Parse("::ffff:127.0.0.1");
        Assert.True(mapped.IsIPv4MappedToIPv6);
        Assert.True(gate.IsPortalAuthenticated(FakeKey, hash, mapped));
    }

    [Fact]
    public void IsPortalAuthenticated_CompareCaseInsensitive()
    {
        var gate = MakeGate();
        var hash = PortalKeyGate.HashKey(FakeKey).ToUpperInvariant();
        Assert.True(gate.IsPortalAuthenticated(FakeKey, hash, IPAddress.Loopback));
    }

    [Fact]
    public void IsPortalAuthenticated_WarningThrottled_PerAddress()
    {
        var now = DateTimeOffset.UtcNow;
        var mutable = now;
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger, () => mutable);
        var hash = PortalKeyGate.HashKey(FakeKey);

        // 5 wrong attempts within the same minute -> at most one warning.
        for (int i = 0; i < 5; i++)
            gate.IsPortalAuthenticated("wrong-key-value-1234567890", hash, IPAddress.Loopback);

        var warnings = logger.Messages.Count(m => m.Contains("invalid", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, warnings);

        // After a minute, another warning is allowed.
        mutable = now.AddMinutes(1).AddSeconds(1);
        gate.IsPortalAuthenticated("wrong-key-value-1234567890", hash, IPAddress.Loopback);
        warnings = logger.Messages.Count(m => m.Contains("invalid", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, warnings);
    }

    [Fact]
    public void IsPortalAuthenticated_WarningNotLogged_WhenHeaderAbsent()
    {
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        var hash = PortalKeyGate.HashKey(FakeKey);
        gate.IsPortalAuthenticated(null, hash, IPAddress.Loopback);
        gate.IsPortalAuthenticated("   ", hash, IPAddress.Loopback);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public void TableDoesNotGrowBeyondCap()
    {
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        var hash = PortalKeyGate.HashKey(FakeKey);
        // 1001 distinct non-loopback addresses, each triggers a warning and a table entry.
        for (int i = 0; i < 1001; i++)
        {
            var ip = new IPAddress(new byte[] { 10, (byte)(i / 256), (byte)(i % 256), 5 });
            gate.IsPortalAuthenticated(FakeKey, hash, ip);
        }
        // We cannot inspect the private table directly; instead verify no exception and
        // that the gate still works for a fresh address.
        var fresh = new IPAddress(new byte[] { 192, 168, 1, 9 });
        Assert.False(gate.IsPortalAuthenticated(FakeKey, hash, fresh));
    }

    [Fact]
    public void KeyAndHashNeverLogged()
    {
        var key = "super-secret-fake-key-abcdefghijklmnopqrstuvwxyz";
        var hash = PortalKeyGate.HashKey(key);
        var logger = new ListLogger<PortalKeyGate>();
        var gate = MakeGate(logger);
        var now = DateTimeOffset.UtcNow;
        var mutable = now;
        var g = new PortalKeyGate(logger, () => mutable);

        g.IsPortalAuthenticated(key, hash, IPAddress.Loopback);          // success
        g.IsPortalAuthenticated("wrong", hash, IPAddress.Loopback);       // failure
        g.IsPortalAuthenticated(key, hash, IPAddress.Parse("10.0.0.5"));  // non-loopback
        g.IsPortalAuthenticated(key, "", IPAddress.Loopback);             // not configured

        foreach (var msg in logger.Messages)
        {
            Assert.DoesNotContain(key, msg);
            Assert.DoesNotContain(hash, msg);
        }
    }
}
