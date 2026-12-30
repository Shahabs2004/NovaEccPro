using System.Net;
using System.Text.RegularExpressions;

namespace NovaCdr.WebTests;

public class ThemeGuardTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !(Directory.Exists(Path.Combine(dir.FullName, "Shared")) &&
                                Directory.Exists(Path.Combine(dir.FullName, "NovaCdr"))))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Wwwroot() => Path.Combine(RepoRoot(), "NovaCdr", "wwwroot");

    private static string SharedThemeDir() => Path.Combine(RepoRoot(), "Shared", "NovaTheme");

    private static async Task<string> GetTextAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task CdrPage_LinksSharedStylesheet()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();

        var html = await GetTextAsync(client, "/");

        // Relative links, in the right order: shared base, CDR rules, legacy shim, then blocking theme script.
        var iNova = html.IndexOf("href=\"nova.css\"", StringComparison.Ordinal);
        var iCdr = html.IndexOf("href=\"cdr.css\"", StringComparison.Ordinal);
        var iStyles = html.IndexOf("href=\"styles.css\"", StringComparison.Ordinal);
        var iTheme = html.IndexOf("src=\"theme.js\"", StringComparison.Ordinal);
        Assert.True(iNova >= 0 && iCdr > iNova && iStyles > iCdr && iTheme > iStyles,
            "Expected relative links in order: nova.css, cdr.css, styles.css, theme.js.");

        // No leading slash on any of them.
        Assert.DoesNotContain("href=\"/nova.css\"", html);
        Assert.DoesNotContain("href=\"/cdr.css\"", html);
        Assert.DoesNotContain("href=\"/styles.css\"", html);
        Assert.DoesNotContain("src=\"/theme.js\"", html);

        // Every asset is served, with the right content type.
        async Task CheckCss(string path)
        {
            var r = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("text/css; charset=utf-8", r.Content.Headers.ContentType!.ToString());
        }
        await CheckCss("/nova.css");
        await CheckCss("/cdr.css");
        await CheckCss("/styles.css");

        var js = await client.GetAsync("/theme.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Equal("text/javascript; charset=utf-8", js.Content.Headers.ContentType!.ToString());

        var logo = await client.GetAsync("/logo.png");
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType!.MediaType);
        var logoBytes = await logo.Content.ReadAsByteArrayAsync();
        Assert.True(logoBytes.Length > 0, "logo.png must be non-empty.");
    }

    [Fact]
    public async Task CdrPage_HasNoInlineStyleOrScriptOrHandlers()
    {
        var html = await File.ReadAllTextAsync(Path.Combine(Wwwroot(), "index.html"));

        // No style= attributes.
        Assert.DoesNotMatch(new Regex(@"\sstyle\s*=", RegexOptions.IgnoreCase), html);
        // No <style> blocks.
        Assert.DoesNotMatch(new Regex(@"<style\b", RegexOptions.IgnoreCase), html);
        // No inline <script> bodies (scripts must use src=).
        var inlineScripts = Regex.Matches(html,
            @"<script(?![^>]*\bsrc\s*=)[^>]*>([\s\S]*?)</script>",
            RegexOptions.IgnoreCase);
        foreach (Match m in inlineScripts)
            Assert.True(string.IsNullOrWhiteSpace(m.Groups[1].Value),
                "Inline script body found: " + m.Value);
        // No on* event handlers.
        Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);
    }

    [Fact]
    public async Task CdrPage_HasThemeToggleAndHeadScript()
    {
        var html = await File.ReadAllTextAsync(Path.Combine(Wwwroot(), "index.html"));

        Assert.Contains("id=\"themeToggle\"", html);

        var headStart = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
        var headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        Assert.True(headStart >= 0 && headEnd > headStart);
        var head = html.Substring(headStart, headEnd - headStart);
        Assert.Contains("src=\"theme.js\"", head);

        var themeIdx = html.IndexOf("src=\"theme.js\"", StringComparison.Ordinal);
        var appIdx = html.IndexOf("src=\"app.js\"", StringComparison.Ordinal);
        Assert.True(themeIdx >= 0 && appIdx > themeIdx, "theme.js must be loaded before app.js.");
    }

    [Fact]
    public async Task CdrAssets_HaveNoExternalUrls()
    {
        await using var host = await TestHost.StartAsync();
        var client = host.NewClient();

        var paths = new[] { "/", "/app.js", "/nova.css", "/cdr.css", "/styles.css", "/theme.js" };
        foreach (var p in paths)
        {
            var text = await GetTextAsync(client, p);
            Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
            // Protocol-relative URL: // followed directly by a host character (not a comment space).
            Assert.DoesNotMatch(new Regex(@"//[A-Za-z0-9]"), text);
        }
    }

    [Fact]
    public void SharedTheme_HasMatchingTokenSets()
    {
        var css = File.ReadAllText(Path.Combine(SharedThemeDir(), "nova.css"));
        var rootBlock = ExtractBlock(css, ":root");
        var lightBlock = ExtractBlock(css, "html[data-theme=\"light\"]");

        var rootTokens = TokenNames(rootBlock);
        var lightTokens = TokenNames(lightBlock);

        Assert.NotEmpty(rootTokens);
        Assert.Equal(rootTokens.OrderBy(x => x), lightTokens.OrderBy(x => x));
    }

    // WCAG contrast. Translucent colours (rgba with alpha < 1) are alpha-blended over the
    // theme background (--bg) to obtain an opaque equivalent; --panel also has a --panel-solid
    // fallback which is used for the panel pairs, as documented below.
    [Fact]
    public void SharedTheme_ContrastMeetsWcag()
    {
        var css = File.ReadAllText(Path.Combine(SharedThemeDir(), "nova.css"));
        var rootBlock = ExtractBlock(css, ":root");
        var lightBlock = ExtractBlock(css, "html[data-theme=\"light\"]");

        var dark = Tokens(rootBlock);
        var light = Tokens(lightBlock);

        // Dark mode pairs.
        AssertContrast(dark, "--text", "--bg", 4.5);
        // --panel is translucent in dark mode; use its solid fallback --panel-solid.
        AssertContrastWithBg(dark, "--muted", "--panel-solid", 4.5);
        AssertContrastWithBg(dark, "--err-text", "--panel-solid", 4.5);
        AssertContrastWithBg(dark, "--ok-text", "--panel-solid", 4.5);
        // --pre-bg is translucent; blended over --bg.
        AssertContrastBlend(dark, "--code", "--pre-bg", "--bg", 4.5);

        // Light mode pairs.
        AssertContrast(light, "--text", "--bg", 4.5);
        AssertContrastWithBg(light, "--muted", "--panel-solid", 4.5);
        AssertContrastWithBg(light, "--err-text", "--panel-solid", 4.5);
        AssertContrastWithBg(light, "--ok-text", "--panel-solid", 4.5);
        AssertContrast(light, "--code", "--pre-bg", 4.5);

        // Owner decision: --accent on --bg in light mode is 4.19 and is allowed to stay.
        // Documented minimum: 4.19 (see owner decision; token values are not changed).
        var accentOnBgLight = Contrast(ParseColor(light["--accent"]), ParseColor(light["--bg"]));
        Assert.True(accentOnBgLight >= 4.19 - 0.005,
            $"--accent on --bg in light = {accentOnBgLight:F2}, below documented minimum 4.19.");
    }

    [Fact]
    public void SharedTheme_ThemeScript_UsesSameStorageKeyAsEcc()
    {
        var themeJs = File.ReadAllText(Path.Combine(SharedThemeDir(), "nova-theme.js"));
        var eccAppJs = File.ReadAllText(Path.Combine(RepoRoot(), "NovaEccPro", "wwwroot", "app.js"));

        var themeKeyMatch = Regex.Match(themeJs, @"STORAGE_KEY\s*=\s*['""]([^'""]+)['""]");
        Assert.True(themeKeyMatch.Success, "Could not find STORAGE_KEY in nova-theme.js.");
        var themeKey = themeKeyMatch.Groups[1].Value;

        Assert.Contains("'" + themeKey + "'", eccAppJs);
        Assert.Contains("localStorage", eccAppJs);

        Assert.Equal("nova.theme", themeKey);
    }

    // ---------- helpers ----------

    private static string ExtractBlock(string css, string selector)
    {
        var idx = css.IndexOf(selector, StringComparison.Ordinal);
        Assert.True(idx >= 0, "Selector not found: " + selector);
        var open = css.IndexOf('{', idx);
        Assert.True(open >= 0);
        var depth = 0;
        for (var i = open; i < css.Length; i++)
        {
            if (css[i] == '{') depth++;
            else if (css[i] == '}')
            {
                depth--;
                if (depth == 0) return css.Substring(open + 1, i - open - 1);
            }
        }
        throw new InvalidOperationException("Unbalanced braces for " + selector);
    }

    private static HashSet<string> TokenNames(string block)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(block, @"(--[\w-]+)\s*:"))
            set.Add(m.Groups[1].Value);
        return set;
    }

    private static Dictionary<string, string> Tokens(string block)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(block, @"(--[\w-]+)\s*:\s*([^;]+);"))
            dict[m.Groups[1].Value] = m.Groups[2].Value.Trim();
        return dict;
    }

    private static void AssertContrast(Dictionary<string, string> tokens, string fgToken, string bgToken, double min)
    {
        var fg = ParseColor(tokens[fgToken]);
        var bg = ParseColor(tokens[bgToken]);
        var ratio = Contrast(fg, bg);
        Assert.True(ratio >= min - 0.005,
            $"{fgToken} on {bgToken} = {ratio:F2}, required {min}.");
    }

    private static void AssertContrastWithBg(Dictionary<string, string> tokens, string fgToken, string bgToken, double min)
    {
        // Uses the solid fallback token as the background.
        AssertContrast(tokens, fgToken, bgToken, min);
    }

    private static void AssertContrastBlend(Dictionary<string, string> tokens, string fgToken, string translucentBgToken, string baseBgToken, double min)
    {
        var fg = ParseColor(tokens[fgToken]);
        var translucent = ParseColor(tokens[translucentBgToken]);
        var baseBg = ParseColor(tokens[baseBgToken]);
        var solidBg = Blend(translucent, baseBg);
        var ratio = Contrast(fg, solidBg);
        Assert.True(ratio >= min - 0.005,
            $"{fgToken} on {translucentBgToken} (blended) = {ratio:F2}, required {min}.");
    }

    private readonly struct Rgb { public readonly byte R, G, B; public readonly double A; public Rgb(byte r, byte g, byte b, double a) { R = r; G = g; B = b; A = a; } }

    private static Rgb ParseColor(string value)
    {
        value = value.Trim();
        if (value.StartsWith("#", StringComparison.Ordinal))
        {
            var hex = value.TrimStart('#');
            if (hex.Length == 3)
            {
                return new Rgb(
                    Convert.ToByte(new string(hex[0], 2), 16),
                    Convert.ToByte(new string(hex[1], 2), 16),
                    Convert.ToByte(new string(hex[2], 2), 16), 1.0);
            }
            if (hex.Length == 6)
            {
                return new Rgb(
                    Convert.ToByte(hex.Substring(0, 2), 16),
                    Convert.ToByte(hex.Substring(2, 2), 16),
                    Convert.ToByte(hex.Substring(4, 2), 16), 1.0);
            }
            throw new FormatException("Unsupported hex color: " + value);
        }
        var m = Regex.Match(value, @"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([0-9.]+)\s*)?\)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var a = m.Groups[4].Success ? double.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture) : 1.0;
            return new Rgb(byte.Parse(m.Groups[1].Value), byte.Parse(m.Groups[2].Value), byte.Parse(m.Groups[3].Value), a);
        }
        throw new FormatException("Unsupported color: " + value);
    }

    private static Rgb Blend(Rgb fg, Rgb bg)
    {
        if (fg.A >= 1.0) return fg;
        var a = fg.A;
        return new Rgb(
            (byte)Math.Round(fg.R * a + bg.R * (1 - a)),
            (byte)Math.Round(fg.G * a + bg.G * (1 - a)),
            (byte)Math.Round(fg.B * a + bg.B * (1 - a)), 1.0);
    }

    private static double Contrast(Rgb a, Rgb b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        var lighter = Math.Max(la, lb);
        var darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance(Rgb c)
    {
        double R = Channel(c.R);
        double G = Channel(c.G);
        double B = Channel(c.B);
        return 0.2126 * R + 0.7152 * G + 0.0722 * B;
    }

    private static double Channel(byte v)
    {
        var s = v / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
