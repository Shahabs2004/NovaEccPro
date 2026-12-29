using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using Xunit;

namespace NovaCdr.WebTests;

/// <summary>Guards the served web assets against embedded SQL credentials.</summary>
public class NoEmbeddedCredentialsTests
{
    private static readonly string[] Projects = { "NovaCdr", "NovaEccPro", "Nova.Portal" };

    private static readonly (string Rule, Regex Pattern)[] Rules =
    {
        ("Password or Pwd with a value", new Regex(@"\b(?:Password|Pwd)=(?![=&\s""'<{]).",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("User Id or Uid", new Regex(@"\b(?:User Id|Uid)\s*=",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("TrustServerCertificate=True", new Regex(@"TrustServerCertificate\s*=\s*True",
            RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "NovaCdr", "wwwroot")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void WwwrootAssets_HaveNoEmbeddedSqlCredentials()
    {
        var root = RepoRoot();
        var files = Projects
            .Select(p => Path.Combine(root, p, "wwwroot"))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.html").Concat(Directory.GetFiles(d, "*.js")))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(files);

        var offenders = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var (rule, pattern) in Rules)
                {
                    if (pattern.IsMatch(lines[i]))
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1} ({rule})");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Embedded SQL credentials found in web assets:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public async Task SetupPage_ConnectionFieldHasNoDefaultValue()
    {
        await using var host = await TestHost.StartAsync();
        using var client = host.NewClient();

        var html = await client.GetStringAsync("/");
        var tag = Regex.Match(html, "<input[^>]*id=\"setup-connection\"[^>]*>").Value;

        Assert.True(tag.Length > 0, "The setup connection field was not found in the served page.");
        Assert.True(!tag.Contains("value=", StringComparison.OrdinalIgnoreCase),
            "The setup connection field has a default value.");
        Assert.True(tag.Contains(
                "placeholder=\"Server=SQLHOST;Database=NovaCdr;Integrated Security=True;Encrypt=True\""),
            "The setup connection field does not show the generic placeholder.");
    }
}
