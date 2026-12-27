using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace NovaEccPro.Tests;

/// <summary>
/// The listen address comes from the registration code. When it is not loopback, ECC also
/// listens on 127.0.0.1 for the Nova portal. Tests use documentation IPs only.
/// </summary>
public class ListenUrlTests
{
    private const string Salt = "NovaEccPro";

    private static string Md5Hex(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static AppSettings SettingsWithCode(string code) =>
        new() { Registration = new RegistrationSettings { Code = code } };

    [Fact]
    public void BuildListenUrls_NonLoopback_ReturnsBothUrls()
    {
        Assert.Equal("http://192.0.2.10:8080;http://127.0.0.1:8080",
            global::Program.BuildListenUrls("192.0.2.10", 8080));
    }

    [Fact]
    public void BuildListenUrls_Loopback_ReturnsSingleUrl()
    {
        Assert.Equal("http://127.0.0.1:8080",
            global::Program.BuildListenUrls("127.0.0.1", 8080));
    }

    [Fact]
    public void BuildListenUrls_UsesPortFromSettings()
    {
        Assert.Equal("http://192.0.2.10:8443;http://127.0.0.1:8443",
            global::Program.BuildListenUrls("192.0.2.10", 8443));
    }

    [Fact]
    public void ResolveBindAddress_EmptyCode_ReturnsLoopbackSingleUrl()
    {
        var result = global::Program.ResolveBindAddress(
            SettingsWithCode(""), new[] { "192.0.2.10", "198.51.100.7" });

        Assert.Equal("127.0.0.1", result);
        Assert.Equal("http://127.0.0.1:8080", global::Program.BuildListenUrls(result, 8080));
    }

    [Fact]
    public void ResolveBindAddress_MismatchingCode_ReturnsLoopbackSingleUrl()
    {
        var code = Md5Hex("198.51.100.7" + Salt);
        var result = global::Program.ResolveBindAddress(
            SettingsWithCode(code), new[] { "192.0.2.10", "203.0.113.5" });

        Assert.Equal("127.0.0.1", result);
        Assert.Equal("http://127.0.0.1:8080", global::Program.BuildListenUrls(result, 8080));
    }

    [Fact]
    public void ResolveBindAddress_CodeMatchesIpPlusSalt_ReturnsMatchingIp()
    {
        var code = Md5Hex("192.0.2.10" + Salt);

        var result = global::Program.ResolveBindAddress(
            SettingsWithCode(code), new[] { "198.51.100.7", "192.0.2.10" });

        Assert.Equal("192.0.2.10", result);
        Assert.Equal("http://192.0.2.10:8080;http://127.0.0.1:8080",
            global::Program.BuildListenUrls(result, 8080));
    }

    [Fact]
    public void ResolveBindAddress_CodeMatchesSaltPlusIp_ReturnsMatchingIp()
    {
        var code = Md5Hex(Salt + "198.51.100.7");

        var result = global::Program.ResolveBindAddress(
            SettingsWithCode(code), new[] { "192.0.2.10", "198.51.100.7" });

        Assert.Equal("198.51.100.7", result);
        Assert.Equal("http://198.51.100.7:8080;http://127.0.0.1:8080",
            global::Program.BuildListenUrls(result, 8080));
    }

    [Fact]
    public void ResolveBindAddress_CodeMatchesLoopback_ReturnsLoopbackSingleUrl()
    {
        var code = Md5Hex("127.0.0.1" + Salt);

        var result = global::Program.ResolveBindAddress(
            SettingsWithCode(code), new[] { "192.0.2.10", "127.0.0.1" });

        Assert.Equal("127.0.0.1", result);
        Assert.Equal("http://127.0.0.1:8080", global::Program.BuildListenUrls(result, 8080));
    }

    [Fact]
    public void ResolveBindAddress_TwoAddresses_ReturnsMatchingAddressInListOrder()
    {
        var code = Md5Hex("192.0.2.10" + Salt);
        var settings = SettingsWithCode(code);

        // Matching address first: returned.
        Assert.Equal("192.0.2.10",
            global::Program.ResolveBindAddress(settings, new[] { "192.0.2.10", "198.51.100.7" }));

        // Matching address second: the first address does not match, so the second is returned.
        Assert.Equal("192.0.2.10",
            global::Program.ResolveBindAddress(settings, new[] { "198.51.100.7", "192.0.2.10" }));
    }

    [Fact]
    public void ResolveBindAddress_SingleArgumentWrapper_UsesLocalAddresses()
    {
        var addresses = global::Program.GetLocalIPv4Addresses().ToList();
        var first = addresses[0];
        var settings = SettingsWithCode(Md5Hex(first + Salt));

        Assert.Equal(first, global::Program.ResolveBindAddress(settings, addresses));
        Assert.Equal(global::Program.ResolveBindAddress(settings, addresses),
            global::Program.ResolveBindAddress(settings));
        Assert.Equal("127.0.0.1", global::Program.ResolveBindAddress(SettingsWithCode("")));
    }
}
