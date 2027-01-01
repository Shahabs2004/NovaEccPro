using System.Text.RegularExpressions;

namespace NovaCdr.WebTests;

/// <summary>
/// Guards that the CDR page replaces the Portal key, Change password and Database connection
/// cards with a note when it is opened through the portal.
/// </summary>
public class PortalCardsGuardTests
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

    private static string IndexPath() => Path.Combine(RepoRoot(), "NovaCdr", "wwwroot", "index.html");
    private static string AppJsPath() => Path.Combine(RepoRoot(), "NovaCdr", "wwwroot", "app.js");

    private const string NoteText =
        "Opened through the portal. The Portal key, Change password and Database connection cards are only available on the CDR page itself. Use the CDR page directly on the server for these.";

    [Fact]
    public void IndexHtml_And_AppJs_ShowNoteAndHideExactlyTheThreeCardsViaPortal()
    {
        var html = File.ReadAllText(IndexPath());
        var js = File.ReadAllText(AppJsPath());

        Assert.True(html.Contains(NoteText),
            "NovaCdr/wwwroot/index.html must contain the portal note text: " + NoteText);
        Assert.Matches(new Regex("<p[^>]*id=\"portal-only-note\"[^>]*\\bhidden\\b[^>]*>"), html);

        foreach (var id in new[] { "portal-key-card", "password-card", "connection-card" })
            Assert.Matches(new Regex("<div[^>]*id=\"" + Regex.Escape(id) + "\"[^>]*>"), html);

        var list = Regex.Match(js, @"const\s+portalCards\s*=\s*\[(?<ids>[^\]]*)\];");
        Assert.True(list.Success, "NovaCdr/wwwroot/app.js must define the portalCards list.");
        var ids = Regex.Matches(list.Groups["ids"].Value, @"""([^""]+)""")
            .Select(m => m.Groups[1].Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "connection-card", "password-card", "portal-key-card" }, ids);

        Assert.Contains("viaPortal", js);
        Assert.Contains("portal-only-note", js);
    }
}
