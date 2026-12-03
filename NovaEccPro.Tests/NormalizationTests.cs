using Xunit;
using NovaEccPro;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that DID-to-extension mapping works with normalized candidates on both sides.
/// 07132921400, 7132921400 and +987132921400 should all match one mapping entry.
/// </summary>
public class NormalizationTests
{
    [Theory]
    [InlineData("07132921400", "400")]
    [InlineData("7132921400", "400")]
    [InlineData("+987132921400", "400")]
    [InlineData("00987132921400", "400")]
    public void DidMapping_NormalizedCandidatesMatch(string incomingNumber, string expectedExtension)
    {
        // Configure normalizer for Iran country code 98, trunk prefix 0, international prefix 00.
        PhoneNormalizer.Configure("98", "0", "00");

        var settings = new CucmSettings
        {
            DidMappings = "7132921400=400"
        };

        var resolver = new CucmCalledNameResolver(
            database: null!,
            axl: null!,
            uds: null!,
            cache: null!,
            logger: null!);

        var result = resolver.ResolveDidMapping(settings, incomingNumber);

        Assert.Equal(expectedExtension, result);
    }

    [Fact]
    public void DidMapping_NoSuffixPartialMatching()
    {
        PhoneNormalizer.Configure("98", "0", "00");

        var settings = new CucmSettings
        {
            DidMappings = "7132921400=400"
        };

        var resolver = new CucmCalledNameResolver(null!, null!, null!, null!, null!);

        // 7132921401 should NOT match 7132921400.
        var result = resolver.ResolveDidMapping(settings, "7132921401");
        Assert.Null(result);

        // 713292140 should NOT match (shorter number, no partial match).
        result = resolver.ResolveDidMapping(settings, "713292140");
        Assert.Null(result);
    }

    [Fact]
    public void DidMapping_MultipleEntries_FirstMatchWins()
    {
        PhoneNormalizer.Configure("98", "0", "00");

        var settings = new CucmSettings
        {
            DidMappings = "7132921400=400\n7132921401=401"
        };

        var resolver = new CucmCalledNameResolver(null!, null!, null!, null!, null!);

        var result = resolver.ResolveDidMapping(settings, "7132921401");
        Assert.Equal("401", result);
    }

    [Fact]
    public void DidMapping_EmptyMappings_ReturnsNull()
    {
        var settings = new CucmSettings { DidMappings = string.Empty };
        var resolver = new CucmCalledNameResolver(null!, null!, null!, null!, null!);

        var result = resolver.ResolveDidMapping(settings, "400");
        Assert.Null(result);
    }

    [Fact]
    public void DidMapping_MalformedLine_Skipped()
    {
        var settings = new CucmSettings { DidMappings = "badline\n7132921400=400\nanother=bad" };
        var resolver = new CucmCalledNameResolver(null!, null!, null!, null!, null!);

        var result = resolver.ResolveDidMapping(settings, "7132921400");
        Assert.Equal("400", result);
    }
}
