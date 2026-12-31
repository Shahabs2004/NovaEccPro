using System.Net;
using System.Text.RegularExpressions;

namespace Nova.Portal.Tests;

public class PortalThemeGuardTests
{
    private static void Configured(PortalSettings settings)
    {
        settings.EmergencyGroupName = TestData.EmergencyGroupName;
        settings.EmergencyGroupSid = TestData.EmergencySid;
        settings.AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) };
    }

    private static Task<TestHost> HostAsync() => TestHost.StartAsync(Configured);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !(Directory.Exists(Path.Combine(dir.FullName, "Shared")) &&
                                Directory.Exists(Path.Combine(dir.FullName, "Nova.Portal")) &&
                                Directory.Exists(Path.Combine(dir.FullName, "NovaEccPro"))))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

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

    private static async Task<HttpResponseMessage> GetAssetAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.True(response.StatusCode == HttpStatusCode.OK, path + " returned " + response.StatusCode);
        return response;
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response, string path)
    {
        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var cspValues),
            path + " has no CSP header");
        var csp = cspValues!.Single();
        Assert.StartsWith("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("base-uri 'none'", csp);
        Assert.Contains("form-action 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("*", csp);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("no-store", response.Headers.GetValues("Cache-Control").Single());
    }

    private static void AssertAssetContentTypes(HttpResponseMessage response, string path)
    {
        var type = response.Content.Headers.ContentType!.ToString();
        if (path.EndsWith(".css", StringComparison.Ordinal))
            Assert.Equal("text/css; charset=utf-8", type);
        else if (path.EndsWith(".js", StringComparison.Ordinal))
            Assert.Equal("text/javascript; charset=utf-8", type);
        else if (path.EndsWith(".png", StringComparison.Ordinal))
            Assert.Equal("image/png", type);
        else
            Assert.Equal("text/html; charset=utf-8", type);
    }

    private static async Task AssertAllAssetsServedAsync(HttpClient client)
    {
        foreach (var path in new[] { "/nova.css", "/portal.css", "/theme.js", "/portal.js", "/logo.png" })
        {
            using var response = await GetAssetAsync(client, path);
            AssertAssetContentTypes(response, path);
            AssertSecurityHeaders(response, path);
        }

        using var logo = await GetAssetAsync(client, "/logo.png");
        var bytes = await logo.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 0, "logo.png must be non-empty");
    }

    [Fact]
    public void PortalPages_LinkSharedStylesheetAndThemeScript()
    {
        foreach (var page in new[] { "index.html", "login.html", "denied.html" })
        {
            var html = ReadWwwroot(page);
            Assert.False(string.IsNullOrEmpty(html), page + " is missing");

            var iNova = html.IndexOf("href=\"/nova.css\"", StringComparison.Ordinal);
            var iPortal = html.IndexOf("href=\"/portal.css\"", StringComparison.Ordinal);
            Assert.True(iNova >= 0, page + " must link /nova.css");
            Assert.True(iPortal > iNova, page + " must link /nova.css before /portal.css");

            var headStart = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
            var headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            Assert.True(headStart >= 0 && headEnd > headStart, page + " has no head");
            var head = html.Substring(headStart, headEnd - headStart);
            Assert.Contains("src=\"/theme.js\"", head, StringComparison.Ordinal);
            Assert.Contains("href=\"/logo.png\"", head, StringComparison.Ordinal);
        }

        var index = ReadWwwroot("index.html");
        var themeIdx = index.IndexOf("src=\"/theme.js\"", StringComparison.Ordinal);
        var portalIdx = index.IndexOf("src=\"/portal.js\"", StringComparison.Ordinal);
        Assert.True(themeIdx >= 0 && portalIdx > themeIdx, "theme.js must load before portal.js");
    }

    [Fact]
    public void PortalPages_HaveNoInlineStyleOrScriptOrHandlers()
    {
        foreach (var page in new[] { "index.html", "login.html", "denied.html" })
        {
            var html = ReadWwwroot(page);
            Assert.False(string.IsNullOrEmpty(html), page + " is missing");
            Assert.DoesNotMatch(new Regex(@"\sstyle\s*=", RegexOptions.IgnoreCase), html);
            Assert.DoesNotMatch(new Regex(@"<style\b", RegexOptions.IgnoreCase), html);
            var inlineScripts = Regex.Matches(html,
                @"<script(?![^>]*\bsrc\s*=)[^>]*>([\s\S]*?)</script>",
                RegexOptions.IgnoreCase);
            foreach (Match match in inlineScripts)
                Assert.True(string.IsNullOrWhiteSpace(match.Groups[1].Value),
                    page + " has an inline script body: " + match.Value);
            Assert.DoesNotMatch(new Regex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase), html);
        }
    }

    [Fact]
    public async Task PortalAssets_HaveNoExternalUrls()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.GroupSid);

        var paths = new[]
        {
            "/", "/login.html", "/denied.html", "/portal.css", "/portal.js", "/nova.css", "/theme.js"
        };
        foreach (var path in paths)
        {
            using var response = await GetAssetAsync(client, path);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(new Regex(@"//[A-Za-z0-9]"), text);
        }
    }

    [Fact]
    public void PortalShell_HasThemeToggleAndHeadScript()
    {
        var html = ReadWwwroot("index.html");
        Assert.False(string.IsNullOrEmpty(html), "index.html is missing");

        Assert.Contains("id=\"themeToggle\"", html);
        Assert.Contains("class=\"theme-icon\"", html);
        Assert.Contains("<img src=\"/logo.png\"", html);
        Assert.Contains("id=\"who\"", html);
        Assert.Contains("id=\"logout\"", html);
        foreach (var route in new[] { "ecc", "cdr", "ivr", "settings" })
            Assert.Contains("data-route=\"" + route + "\"", html);
        Assert.Contains("ECC", html);
        Assert.Contains("CDR", html);
        Assert.Contains("IVR", html);
        Assert.Contains("Global Settings", html);

        var headStart = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
        var headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        Assert.True(headStart >= 0 && headEnd > headStart);
        var head = html.Substring(headStart, headEnd - headStart);
        Assert.Contains("src=\"/theme.js\"", head, StringComparison.Ordinal);

        var themeIdx = html.IndexOf("src=\"/theme.js\"", StringComparison.Ordinal);
        var portalIdx = html.IndexOf("src=\"/portal.js\"", StringComparison.Ordinal);
        Assert.True(themeIdx >= 0 && portalIdx > themeIdx, "theme.js must load before portal.js");
    }

    [Fact]
    public async Task Assets_AreServedToSignedInButDeniedUser()
    {
        await using var host = await HostAsync();
        var client = host.Client(TestData.UserName, TestData.OtherGroupSid);

        using var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains(PortalApi.DeniedMessage, html);
        Assert.Contains("/nova.css", html);
        Assert.Contains("/theme.js", html);
        Assert.Contains("/portal.css", html);
        Assert.Contains("/logo.png", html);

        // The refused user still cannot reach protected areas.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/portal/state")).StatusCode);

        await AssertAllAssetsServedAsync(client);
    }

    [Fact]
    public async Task Assets_AreServedForTheLoginPage()
    {
        await using var host = await HostAsync();
        var anonymous = host.Client();

        using var login = await anonymous.GetAsync("/login.html");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginHtml = await login.Content.ReadAsStringAsync();
        Assert.Contains("Sign in is automatic", loginHtml);
        Assert.Contains("/nova.css", loginHtml);
        Assert.Contains("/theme.js", loginHtml);
        Assert.Contains("/logo.png", loginHtml);

        using var denied = await anonymous.GetAsync("/denied.html");
        Assert.Equal(HttpStatusCode.OK, denied.StatusCode);

        // Sign-in challenge flow: the 401 page needs the same assets to render.
        using var challenge = await anonymous.GetAsync("/");
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Contains("Negotiate", challenge.Headers.GetValues("WWW-Authenticate").Single());
        Assert.Contains(PortalApi.DeniedMessage, await challenge.Content.ReadAsStringAsync());

        await AssertAllAssetsServedAsync(anonymous);
    }

    [Fact]
    public void ThemeScript_UsesSameStorageKeyAsEcc()
    {
        var themeJs = File.ReadAllText(Path.Combine(RepoRoot(), "Shared", "NovaTheme", "nova-theme.js"));
        var eccAppJs = File.ReadAllText(Path.Combine(RepoRoot(), "NovaEccPro", "wwwroot", "app.js"));

        var themeKeyMatch = Regex.Match(themeJs, @"STORAGE_KEY\s*=\s*['""]([^'""]+)['""]");
        Assert.True(themeKeyMatch.Success, "Could not find STORAGE_KEY in nova-theme.js.");
        var themeKey = themeKeyMatch.Groups[1].Value;

        Assert.Equal("nova.theme", themeKey);
        Assert.Contains("'" + themeKey + "'", eccAppJs);
        Assert.Contains("localStorage", eccAppJs);

        // The portal serves the shared script unchanged.
        Assert.Equal(themeJs, ReadWwwroot("theme.js"));
        Assert.Equal(File.ReadAllText(Path.Combine(RepoRoot(), "Shared", "NovaTheme", "nova.css")), ReadWwwroot("nova.css"));
    }

    [Fact]
    public void SharedTheme_TokenSetsMatchAndContrastOk()
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot(), "Shared", "NovaTheme", "nova.css"));
        var rootBlock = ExtractBlock(css, ":root");
        var lightBlock = ExtractBlock(css, "html[data-theme=\"light\"]");

        var rootTokens = TokenNames(rootBlock);
        var lightTokens = TokenNames(lightBlock);
        Assert.NotEmpty(rootTokens);
        Assert.Equal(rootTokens.OrderBy(x => x), lightTokens.OrderBy(x => x));

        var dark = Tokens(rootBlock);
        var light = Tokens(lightBlock);

        AssertContrast(dark, "--text", "--bg", 4.5);
        AssertContrastWithBg(dark, "--muted", "--panel-solid", 4.5);
        AssertContrastWithBg(dark, "--err-text", "--panel-solid", 4.5);
        AssertContrastWithBg(dark, "--ok-text", "--panel-solid", 4.5);
        AssertContrastBlend(dark, "--code", "--pre-bg", "--bg", 4.5);

        AssertContrast(light, "--text", "--bg", 4.5);
        AssertContrastWithBg(light, "--muted", "--panel-solid", 4.5);
        AssertContrastWithBg(light, "--err-text", "--panel-solid", 4.5);
        AssertContrastWithBg(light, "--ok-text", "--panel-solid", 4.5);
        AssertContrast(light, "--code", "--pre-bg", 4.5);

        // Owner decision: --accent on --bg in light mode is 4.19 and is allowed to stay.
        // Documented minimum: 4.19 (same rule as the CDR theme guard).
        var accentOnBgLight = Contrast(ParseColor(light["--accent"]), ParseColor(light["--bg"]));
        Assert.True(accentOnBgLight >= 4.19 - 0.005,
            $"--accent on --bg in light = {accentOnBgLight:F2}, below documented minimum 4.19.");
    }

    [Fact]
    public void FrameLayoutRules_StillPresent()
    {
        var css = ReadWwwroot("portal.css");
        var js = ReadWwwroot("portal.js");
        Assert.False(string.IsNullOrEmpty(css), "portal.css is missing");
        Assert.False(string.IsNullOrEmpty(js), "portal.js is missing");

        Assert.Contains(".ecc-frame", css);
        Assert.Contains(".cdr-frame", css);
        Assert.Contains("body.ecc-active", css);
        Assert.Contains("body.cdr-active", css);

        Assert.Matches(new Regex(@"\.ecc-frame[\s\S]*?height:\s*100%"), css);
        Assert.Matches(new Regex(@"\.cdr-frame[\s\S]*?height:\s*100%"), css);
        Assert.Matches(new Regex(@"border:\s*0"), css);

        Assert.Matches(new Regex(@"body\.ecc-active,\s*body\.cdr-active\s*\{[^}]*display:\s*flex;[^}]*flex-direction:\s*column;[^}]*height:\s*100vh;[^}]*overflow:\s*hidden;"), css);
        Assert.Matches(new Regex(@"body\.ecc-active main,\s*body\.cdr-active main\s*\{[^}]*display:\s*block;[^}]*flex:\s*1;[^}]*min-height:\s*0;[^}]*max-width:\s*none;[^}]*margin:\s*0;[^}]*padding:\s*0;"), css);
        Assert.Matches(new Regex(@"body\.ecc-active #view-ecc\s*\{[^}]*height:\s*100%;"), css);
        Assert.Matches(new Regex(@"body\.cdr-active #view-cdr\s*\{[^}]*height:\s*100%;"), css);

        Assert.Contains("classList.toggle('ecc-active', name === 'ecc')", js);
        Assert.Contains("classList.toggle('cdr-active', name === 'cdr')", js);
        Assert.Contains("addEventListener('hashchange'", js);
    }

    [Fact]
    public void KeyBoxes_ClearOnHashchange()
    {
        var js = ReadWwwroot("portal.js");
        Assert.False(string.IsNullOrEmpty(js), "portal.js is missing");

        const string marker = "addEventListener('hashchange'";
        var indexes = new List<int>();
        var index = 0;
        while ((index = js.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            indexes.Add(index);
            index += marker.Length;
        }
        Assert.True(indexes.Count >= 2, "expected hashchange handlers for the one-time key boxes");

        var handlerTexts = indexes
            .Select(i => js.Substring(i, Math.Min(400, js.Length - i)))
            .ToList();
        Assert.Contains(handlerTexts, t => t.Contains("ecc-key-box") && t.Contains("hidden = true") && t.Contains("ecc-key-value") && t.Contains("value = ''"));
        Assert.Contains(handlerTexts, t => t.Contains("cdr-key-box") && t.Contains("hidden = true") && t.Contains("cdr-key-value") && t.Contains("value = ''"));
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
        var ratio = Contrast(ParseColor(tokens[fgToken]), ParseColor(tokens[bgToken]));
        Assert.True(ratio >= min - 0.005, $"{fgToken} on {bgToken} = {ratio:F2}, required {min}.");
    }

    private static void AssertContrastWithBg(Dictionary<string, string> tokens, string fgToken, string bgToken, double min)
    {
        AssertContrast(tokens, fgToken, bgToken, min);
    }

    private static void AssertContrastBlend(Dictionary<string, string> tokens, string fgToken, string translucentBgToken, string baseBgToken, double min)
    {
        var fg = ParseColor(tokens[fgToken]);
        var translucent = ParseColor(tokens[translucentBgToken]);
        var baseBg = ParseColor(tokens[baseBgToken]);
        var ratio = Contrast(fg, Blend(translucent, baseBg));
        Assert.True(ratio >= min - 0.005,
            $"{fgToken} on {translucentBgToken} (blended) = {ratio:F2}, required {min}.");
    }

    private readonly struct Rgb
    {
        public readonly byte R, G, B;
        public readonly double A;
        public Rgb(byte r, byte g, byte b, double a) { R = r; G = g; B = b; A = a; }
    }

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
