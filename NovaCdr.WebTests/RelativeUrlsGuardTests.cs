using System.IO;
using System.Text.RegularExpressions;

namespace NovaCdr.WebTests;

public class RelativeUrlsGuardTests
{
    private static string Wwwroot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "NovaCdr", "wwwroot")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "NovaCdr", "wwwroot");
    }

    [Fact]
    public void WwwrootAssets_HaveNoAbsoluteLocalUrls()
    {
        var root = Wwwroot();
        var files = Directory.GetFiles(root, "*.html")
            .Concat(Directory.GetFiles(root, "*.js"))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(files);

        var pattern = new Regex("[\"']/[A-Za-z0-9]", RegexOptions.Compiled);
        var offenders = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (pattern.IsMatch(lines[i]))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Absolute local URLs found (use relative paths or API_BASE):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void IndexHtml_UsesRelativeAssetsAndExportLink()
    {
        var html = File.ReadAllText(Path.Combine(Wwwroot(), "index.html"));

        Assert.Contains("href=\"styles.css\"", html);
        Assert.Contains("src=\"app.js\"", html);
        Assert.Contains("href=\"api/extensions.csv\"", html);
    }

    [Fact]
    public void AppJs_PrefixesRequestsWithApiBase()
    {
        var js = File.ReadAllText(Path.Combine(Wwwroot(), "app.js"));

        Assert.Contains("const API_BASE = location.pathname.replace(", js);
        Assert.DoesNotContain("fetch(\"/api", js);
        Assert.DoesNotContain("api(\"/api", js);
    }
}
