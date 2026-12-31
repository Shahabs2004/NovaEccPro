using System.Text.RegularExpressions;

namespace NovaCdr.WebTests;

/// <summary>
/// Guards that every form control, button, label and table on the CDR page uses the shared
/// NOVA theme classes, and that every class and CSS token used actually exists in CSS.
/// </summary>
public class FormStylingGuardTests
{
    private static readonly string[] KnownButtonClasses = { "btn", "tab", "theme-icon", "signout" };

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
    private static string NovaCssPath() => Path.Combine(RepoRoot(), "Shared", "NovaTheme", "nova.css");
    private static string CdrCssPath() => Path.Combine(Wwwroot(), "cdr.css");
    private static string IndexPath() => Path.Combine(Wwwroot(), "index.html");
    private static string AppJsPath() => Path.Combine(Wwwroot(), "app.js");

    private static string StripCssComments(string css) => Regex.Replace(css, @"/\*[\s\S]*?\*/", " ");

    private static List<string> ClassesOf(string attributes)
    {
        var m = Regex.Match(attributes, @"\bclass\s*=\s*(""([^""]*)""|'([^']*)')",
            RegexOptions.IgnoreCase);
        if (!m.Success) return new List<string>();
        var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static string AttrOf(string attributes, string name)
    {
        var m = Regex.Match(attributes, @"\b" + Regex.Escape(name) + @"\s*=\s*(""([^""]*)""|'([^']*)')",
            RegexOptions.IgnoreCase);
        if (!m.Success) return "";
        return m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
    }

    private sealed record TagMatch(int Index, string Tag, string Attributes, List<string> Classes, string Id);

    private static List<TagMatch> Tags(string html, params string[] tags)
    {
        var pattern = @"<(?<tag>" + string.Join("|", tags) + @")\b(?<attrs>[^>]*)>";
        var list = new List<TagMatch>();
        foreach (Match m in Regex.Matches(html, pattern, RegexOptions.IgnoreCase))
        {
            var attrs = m.Groups["attrs"].Value;
            list.Add(new TagMatch(m.Index, m.Groups["tag"].Value.ToLowerInvariant(), attrs,
                ClassesOf(attrs), AttrOf(attrs, "id")));
        }
        return list;
    }

    private static string Describe(TagMatch t) =>
        "<" + t.Tag + (t.Id.Length > 0 ? " id=\"" + t.Id + "\"" : "") + "> missing";

    private static HashSet<string> DefinedCssClasses()
    {
        var css = StripCssComments(File.ReadAllText(NovaCssPath())) + "\n" +
                  StripCssComments(File.ReadAllText(CdrCssPath()));
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(css, @"\.([A-Za-z_][\w-]*)"))
            set.Add(m.Groups[1].Value);
        return set;
    }

    private static List<string> AppJsLiteralClasses(string js)
    {
        var classes = new List<string>();
        // className assignment literals, including both branches of a ternary.
        foreach (Match assign in Regex.Matches(js, @"\bclassName\s*=\s*([^;]+);"))
        {
            foreach (Match str in Regex.Matches(assign.Groups[1].Value, @"['""]([^'""]*)['""]"))
                classes.AddRange(str.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        // classList.add / toggle / remove literal arguments.
        foreach (Match m in Regex.Matches(js, @"\bclassList\.(?:add|toggle|remove)\(\s*['""]([^'""]+)['""]"))
            classes.AddRange(m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return classes;
    }

    [Fact]
    public void IndexHtml_FormControls_HaveInputClass()
    {
        var html = File.ReadAllText(IndexPath());
        var controls = Tags(html, "input", "select", "textarea");
        Assert.NotEmpty(controls);

        // Checkbox exemption: only an input[type=checkbox] inside a label with both the
        // "field" and "checkbox" classes is exempt from the "input" class. It uses the same
        // pattern as ECC: <label class="field checkbox"><input type="checkbox">...</label>.
        var checkboxLabelRanges = new List<(int Start, int End)>();
        foreach (Match m in Regex.Matches(html, @"<label\b(?<attrs>[^>]*)>(?<inner>[\s\S]*?)</label>",
                     RegexOptions.IgnoreCase))
        {
            var cls = ClassesOf(m.Groups["attrs"].Value);
            if (cls.Contains("field") && cls.Contains("checkbox"))
                checkboxLabelRanges.Add((m.Index, m.Index + m.Length));
        }

        foreach (var t in controls)
        {
            if (t.Tag == "input" &&
                string.Equals(AttrOf(t.Attributes, "type"), "checkbox", StringComparison.OrdinalIgnoreCase))
            {
                var inside = checkboxLabelRanges.Any(r => t.Index > r.Start && t.Index < r.End);
                Assert.True(inside,
                    Describe(t) + " checkbox must be inside a label with class \"field checkbox\".");
                continue;
            }

            Assert.True(t.Classes.Contains("input"),
                Describe(t) + " the \"input\" class: class=\"" + string.Join(" ", t.Classes) + "\".");
        }
    }

    [Fact]
    public void IndexHtml_Buttons_HaveKnownButtonClass()
    {
        var html = File.ReadAllText(IndexPath());
        var buttons = Tags(html, "button");
        Assert.NotEmpty(buttons);
        foreach (var b in buttons)
        {
            Assert.True(b.Classes.Any(c => KnownButtonClasses.Contains(c)),
                Describe(b) + " one of the known button classes (" + string.Join(", ", KnownButtonClasses) +
                "): class=\"" + string.Join(" ", b.Classes) + "\".");
        }
    }

    [Fact]
    public void IndexHtml_Tables_HaveTableClass()
    {
        var html = File.ReadAllText(IndexPath());
        var tables = Tags(html, "table");
        Assert.NotEmpty(tables);
        foreach (var t in tables)
            Assert.True(t.Classes.Contains("table"),
                Describe(t) + " the \"table\" class: class=\"" + string.Join(" ", t.Classes) + "\".");
    }

    [Fact]
    public void IndexHtml_Labels_HaveFieldClass()
    {
        var html = File.ReadAllText(IndexPath());
        var labels = Tags(html, "label");
        Assert.NotEmpty(labels);
        foreach (var l in labels)
            Assert.True(l.Classes.Contains("field"),
                Describe(l) + " the \"field\" class: class=\"" + string.Join(" ", l.Classes) + "\".");
    }

    [Fact]
    public void AppJs_GeneratedMarkup_HasThemeClasses()
    {
        var js = File.ReadAllText(AppJsPath());

        // What this test scans in app.js (source text only, it does not execute app.js):
        // 1. Every document.createElement("button") call. Before the next createElement call,
        //    it must set className with a class token from the known button classes.
        // 2. The literal strings in the say() message className assignment. Each non-empty
        //    string must contain the "message" class token.
        // 3. Literal innerHTML / outerHTML / insertAdjacentHTML markup strings, if any exist.
        //    Every input/select/textarea in them needs "input" (checkbox exemption as in test 1),
        //    every button one of the known button classes, every table "table", every label "field".
        // Class names are then checked against CSS by IndexAndAppClasses_AreDefinedInCss.
        var buttonCreates = Regex.Matches(js, @"document\.createElement\(\s*[""']button[""']\s*\)");
        Assert.NotEmpty(buttonCreates);
        foreach (Match create in buttonCreates)
        {
            var end = js.IndexOf("document.createElement(", create.Index + create.Length, StringComparison.Ordinal);
            var block = js.Substring(create.Index, (end < 0 ? js.Length : end) - create.Index);
            var m = Regex.Match(block, @"\bclassName\s*=\s*([^;]+);");
            Assert.True(m.Success, "Generated button must set className: " + block.Trim());
            var classes = new List<string>();
            foreach (Match str in Regex.Matches(m.Groups[1].Value, @"['""]([^'""]*)['""]"))
                classes.AddRange(str.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            Assert.True(classes.Any(c => KnownButtonClasses.Contains(c)),
                "Generated button must use a known button class: " + block.Trim());
        }

        var sayMatch = Regex.Match(js, @"\bm\.className\s*=\s*([^;]+);");
        Assert.True(sayMatch.Success, "say() must set the message className.");
        var messageStrings = Regex.Matches(sayMatch.Groups[1].Value, @"['""]([^'""]*)['""]");
        Assert.NotEmpty(messageStrings);
        foreach (Match str in messageStrings)
        {
            var classes = str.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.True(classes.Contains("message"),
                "say() must include the \"message\" class, got: \"" + str.Groups[1].Value + "\".");
        }

        var markupRegex = new Regex(
            @"\.(?:innerHTML|outerHTML)\s*=\s*(['""])(?<s1>[\s\S]*?)\1|" +
            @"insertAdjacentHTML\s*\(\s*['""][^'""]*['""]\s*,\s*(['""])(?<s2>[\s\S]*?)\3");
        foreach (Match m in markupRegex.Matches(js))
        {
            var html = m.Groups["s1"].Success ? m.Groups["s1"].Value : m.Groups["s2"].Value;
            if (html.Length == 0) continue;
            foreach (var t in Tags(html, "input", "select", "textarea"))
            {
                if (t.Tag == "input" &&
                    string.Equals(AttrOf(t.Attributes, "type"), "checkbox", StringComparison.OrdinalIgnoreCase))
                    continue;
                Assert.True(t.Classes.Contains("input"), "Generated markup control lacks input class: " + html);
            }
            foreach (var b in Tags(html, "button"))
                Assert.True(b.Classes.Any(c => KnownButtonClasses.Contains(c)),
                    "Generated markup button lacks a known button class: " + html);
            foreach (var t in Tags(html, "table"))
                Assert.True(t.Classes.Contains("table"), "Generated markup table lacks table class: " + html);
            foreach (var l in Tags(html, "label"))
                Assert.True(l.Classes.Contains("field") || l.Classes.Contains("switch"),
                    "Generated markup label lacks field class: " + html);
        }
    }

    [Fact]
    public void IndexAndAppClasses_AreDefinedInCss()
    {
        var html = File.ReadAllText(IndexPath());
        var appJs = File.ReadAllText(AppJsPath());
        var defined = DefinedCssClasses();
        Assert.NotEmpty(defined);

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in Tags(html, "div", "section", "form", "p", "span", "a", "button", "input", "select",
                     "textarea", "label", "table", "header", "nav", "img", "ul", "dl", "h2", "h3"))
            foreach (var c in t.Classes) used.Add(c);
        foreach (var c in AppJsLiteralClasses(appJs)) used.Add(c);

        Assert.NotEmpty(used);
        var missing = used.Where(c => !defined.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "Classes used in markup but not defined in nova.css or cdr.css: " +
            string.Join(", ", missing));
    }

    [Fact]
    public void CdrCss_FormRules_UseTokensAndLogicalProperties()
    {
        var nova = StripCssComments(File.ReadAllText(NovaCssPath()));
        var cdr = StripCssComments(File.ReadAllText(CdrCssPath()));

        // Every custom property used in cdr.css must be defined in nova.css or cdr.css.
        var definedTokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var css in new[] { nova, cdr })
            foreach (Match m in Regex.Matches(css, @"(--[\w-]+)\s*:"))
                definedTokens.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(cdr, @"var\(\s*(--[\w-]+)"))
            Assert.True(definedTokens.Contains(m.Groups[1].Value),
                "Token used in cdr.css is not defined in nova.css or cdr.css: " + m.Groups[1].Value);

        // Filter grid rule exists in cdr.css.
        Assert.Matches(new Regex(@"\.filter-grid\s*\{" ), cdr);

        // No hard-coded hex colours in cdr.css: use shared tokens.
        Assert.DoesNotMatch(new Regex(@"#[0-9a-fA-F]{3,8}\b"), cdr);

        // Logical layout only, so RTL keeps working.
        Assert.DoesNotMatch(
            new Regex(@"(?im)(?<![-\w])(?:margin|padding|border)-(?:left|right)(?![-\w])\s*:|" +
                      @"(?<![-\w])(?:left|right)\s*:|text-align\s*:\s*(?:left|right)"), cdr);
    }
}
