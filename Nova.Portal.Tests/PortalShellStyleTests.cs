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

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static string FunctionBody(string js, string name)
    {
        var start = js.IndexOf("function " + name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, name + " not found");
        var next = js.IndexOf("function ", start + 1, StringComparison.Ordinal);
        return next < 0 ? js.Substring(start) : js.Substring(start, next - start);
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

        Assert.Equal(1, Occurrences(js, "function eccErrorText"));
        Assert.Equal(0, Occurrences(js, "eccErrorMessage"));
        Assert.Equal(0, Occurrences(js, "function errorText"));
        Assert.Equal(0, Occurrences(js, "toEccError"));

        foreach (var name in new[] { "refreshEccStatus", "saveEccUrl", "generateEccKey" })
        {
            var body = FunctionBody(js, name);
            Assert.True(body.Contains("eccErrorText(", StringComparison.Ordinal),
                name + " must use eccErrorText");
        }

        var helper = FunctionBody(js, "eccErrorText");
        Assert.DoesNotContain("undefined", helper);
        Assert.Contains("return 'Network error.';", helper);
    }
}
