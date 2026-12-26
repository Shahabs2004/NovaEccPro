using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NovaEccPro.Tests;

public class AbsoluteUrlsGuardTests
{
    [Fact]
    public void AbsoluteUrlsGuard()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "NovaEccPro", "wwwroot")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var root = Path.Combine(dir!.FullName, "NovaEccPro", "wwwroot");

        var files = Directory.GetFiles(root, "*.html")
            .Concat(Directory.GetFiles(root, "*.js"))
            .ToList();

        var pattern = new Regex(@"[""']\/[A-Za-z0-9]", RegexOptions.Compiled);
        var offenders = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("placeholder=", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (pattern.IsMatch(lines[i]))
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Absolute local URLs found (use relative paths or API_BASE):\n" + string.Join("\n", offenders));
    }
}
