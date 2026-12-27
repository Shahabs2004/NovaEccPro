using Nova.Portal;
using NovaEccPro.Web;

namespace Nova.Portal.Tests;

public class PortalKeyContractTests
{
    [Fact]
    public void HeaderNameMatchesEccLiteral()
    {
        // Portal's constant must equal the literal ECC's gate reads.
        Assert.Equal("X-Nova-Portal-Key", PortalApi.EccKeyHeaderName);
    }

    [Fact]
    public void GeneratedKeySatisfiesEccRulesAndAccepted()
    {
        var key = EccKeyStore.GenerateKey();
        // ECC rules: 32..200 chars, trimmed, no whitespace
        Assert.InRange(key.Length, 32, 200);
        Assert.Equal(key, key.Trim());
        Assert.True(key.All(c => !char.IsWhiteSpace(c)));

        var configuredHash = PortalKeyGate.HashKey(key);
        // loopback address
        var remote = System.Net.IPAddress.Loopback;
        var gate = new PortalKeyGate(Microsoft.Extensions.Logging.Abstractions.NullLogger<PortalKeyGate>.Instance);
        Assert.True(gate.IsPortalAuthenticated(key, configuredHash, remote));
    }

    [Fact]
    public void WrongKeyRejected()
    {
        var key = EccKeyStore.GenerateKey();
        var configuredHash = PortalKeyGate.HashKey(key);
        var wrong = key + "x";
        if (wrong.Length > 200) wrong = key.Substring(0, key.Length - 1) + "y";
        var remote = System.Net.IPAddress.Loopback;
        var gate = new PortalKeyGate(Microsoft.Extensions.Logging.Abstractions.NullLogger<PortalKeyGate>.Instance);
        Assert.False(gate.IsPortalAuthenticated(wrong, configuredHash, remote));
    }

    [Fact]
    public void NonLoopbackRejected()
    {
        var key = EccKeyStore.GenerateKey();
        var configuredHash = PortalKeyGate.HashKey(key);
        var remote = System.Net.IPAddress.Parse("192.0.2.5");
        var gate = new PortalKeyGate(Microsoft.Extensions.Logging.Abstractions.NullLogger<PortalKeyGate>.Instance);
        Assert.False(gate.IsPortalAuthenticated(key, configuredHash, remote));
    }
}