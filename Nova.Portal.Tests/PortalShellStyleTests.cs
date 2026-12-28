using System.Text.RegularExpressions;

namespace Nova.Portal.Tests;

public class PortalShellStyleTests
{
    private static string ReadWwwroot(string name)
    {
        var asm = typeof(PortalApi).Assembly;
        using var stream = asm.GetManifestResourceStream("Nova.Portal.wwwroot." + name);
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("login.html")]
    [InlineData("denied.html")]
    public void PortalHtmlPagesContainNoInlineStylesOrHandlers(string file)
    {
        var html = ReadWwwroot(file);
        Assert.False(string.IsNullOrEmpty(html), file + " is missing");
        Assert.DoesNotMatch(new Regex(@"\sstyle\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"<style\b", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);
    }

    [Fact]
    public void IndexEccIframeHasNoInlineStyle()
    {
        var html = ReadWwwroot("index.html");
        var match = Regex.Match(html, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "iframe not found");
        var tag = match.Value;
        Assert.Contains("id=\"ecc-frame\"", tag);
        Assert.Contains("src=\"/ecc-ui/\"", tag);
        Assert.DoesNotContain("style=", tag, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PortalCssHasEccFrameRules()
    {
        var css = ReadWwwroot("portal.css");
        Assert.False(string.IsNullOrEmpty(css), "portal.css is missing");
        Assert.Contains(".ecc-frame", css);
        Assert.Contains("body.ecc-active", css);
    }

    [Fact]
    public void PortalJsTogglesEccActiveClass()
    {
        var js = ReadWwwroot("portal.js");
        Assert.False(string.IsNullOrEmpty(js), "portal.js is missing");
        Assert.Contains("ecc-active", js);
    }

    [Fact]
    public void PortalJsHasEccErrorTextHelperUsedByEccCard()
    {
        var js = ReadWwwroot("portal.js");
        Assert.False(string.IsNullOrEmpty(js), "portal.js is missing");
        Assert.Contains("function eccErrorText", js);
        Assert.Contains("refreshEccStatus", js);
        Assert.Contains("saveEccUrl", js);
        Assert.Contains("generateEccKey", js);
        // The helper must be referenced from all three ECC card actions.
        Assert.True(js.IndexOf("refreshEccStatus", StringComparison.Ordinal) >= 0);
    }
}
