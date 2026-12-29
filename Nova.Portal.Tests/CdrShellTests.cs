using System.Text.RegularExpressions;

namespace Nova.Portal.Tests;

public class CdrShellTests
{
    private static string ReadWwwroot(string name)
    {
        var asm = typeof(PortalApi).Assembly;
        using var stream = asm.GetManifestResourceStream("Nova.Portal.wwwroot." + name);
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>A file in the repository, found by walking up from the test output folder.</summary>
    private static string RepoFile(string relative)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var candidate = Path.Combine(folder.FullName, relative);
            if (File.Exists(candidate)) return candidate;
            folder = folder.Parent;
        }
        throw new FileNotFoundException(relative);
    }

    [Fact]
    public void CdrNavLinkIsEnabled()
    {
        var html = ReadWwwroot("index.html");
        var match = Regex.Match(html, @"<a\b[^>]*data-route=""cdr""[^>]*>", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "the CDR nav link is missing");
        Assert.DoesNotContain("disabled", match.Value, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("coming soon", match.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"#cdr\"", match.Value);
    }

    [Fact]
    public void CdrViewHasTheIframe()
    {
        var html = ReadWwwroot("index.html");
        var match = Regex.Match(html, @"<iframe\b[^>]*id=""cdr-frame""[^>]*>", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "the CDR iframe is missing");
        Assert.Contains("src=\"/cdr-ui/\"", match.Value);
        Assert.DoesNotContain("style=", match.Value, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SettingsHaveACdrConnectionCard()
    {
        var html = ReadWwwroot("index.html");
        Assert.Contains("CDR connection", html);
        foreach (var id in new[]
                 {
                     "cdr-status", "cdr-status-refresh", "cdr-url", "cdr-url-save",
                     "cdr-generate-key", "cdr-key-box", "cdr-key-value", "cdr-note"
                 })
            Assert.Contains("id=\"" + id + "\"", html);
    }

    [Fact]
    public void PortalCssHasCdrFrameRules()
    {
        var css = ReadWwwroot("portal.css");
        Assert.Contains(".cdr-frame", css);
        Assert.Contains("body.cdr-active", css);
    }

    [Fact]
    public void PortalJsUsesTheCdrEndpointsAndTogglesTheView()
    {
        var js = ReadWwwroot("portal.js");
        Assert.Contains("/api/portal/cdr/status", js);
        Assert.Contains("/api/portal/cdr/key", js);
        Assert.Contains("/api/portal/cdr/settings", js);
        Assert.Contains("cdr-active", js);
        Assert.Contains("function cdrErrorText", js);
        Assert.DoesNotContain("undefined", Regex.Match(js, @"function cdrErrorText[\s\S]*?\n}").Value);
    }

    [Fact]
    public void CdrAreaCspAllowsOnlyWhatTheCdrPageUses()
    {
        var csp = CdrProxy.CdrAreaCsp;

        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.Contains("style-src 'self'", csp);
        Assert.Contains("connect-src 'self'", csp);
        Assert.Contains("frame-ancestors 'self'", csp);
        Assert.Contains("base-uri 'none'", csp);
        Assert.Contains("form-action 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("*", csp);
    }

    [Fact]
    public void RealCdrPageNeedsNoInlineScriptsStylesOrHandlers()
    {
        var html = File.ReadAllText(RepoFile("NovaCdr/wwwroot/index.html"));

        Assert.DoesNotMatch(new Regex(@"\sstyle\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"<style\b", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);

        // Every asset is relative, so the page also works under /cdr-ui/.
        var scripts = Regex.Matches(html, @"<script\b[^>]*>", RegexOptions.IgnoreCase).Select(m => m.Value).ToList();
        Assert.NotEmpty(scripts);
        Assert.All(scripts, tag => Assert.DoesNotMatch(new Regex(@"src=""/"), tag));
        Assert.All(scripts, tag => Assert.Contains("src=", tag));
        var links = Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase).Select(m => m.Value).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, tag => Assert.DoesNotMatch(new Regex(@"href=""/"), tag));
    }

    [Fact]
    public void RealCdrScriptNeedsNoInlineEvalOrInlineStyleWrites()
    {
        var js = File.ReadAllText(RepoFile("NovaCdr/wwwroot/app.js"));

        Assert.DoesNotContain("eval(", js);
        Assert.DoesNotContain("new Function(", js);
        Assert.DoesNotContain("setAttribute('style'", js);
        Assert.DoesNotContain("setAttribute(\"style\"", js);
        Assert.DoesNotContain("<style", js);
    }
}
