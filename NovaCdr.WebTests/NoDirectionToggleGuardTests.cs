namespace NovaCdr.WebTests;

/// <summary>
/// Guards that the CDR page has no LTR / RTL direction toggle and does not restore a saved
/// direction from localStorage. The page always uses the default direction.
/// </summary>
public class NoDirectionToggleGuardTests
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
    private static string IndexPath() => Path.Combine(Wwwroot(), "index.html");
    private static string AppJsPath() => Path.Combine(Wwwroot(), "app.js");

    [Fact]
    public void IndexHtml_And_AppJs_HaveNoDirectionToggleOrSavedDirection()
    {
        var html = File.ReadAllText(IndexPath());
        var js = File.ReadAllText(AppJsPath());

        Assert.False(html.Contains("direction-toggle", StringComparison.Ordinal),
            "NovaCdr/wwwroot/index.html must not contain \"direction-toggle\" (the LTR / RTL button).");
        Assert.False(js.Contains("direction-toggle", StringComparison.Ordinal),
            "NovaCdr/wwwroot/app.js must not contain \"direction-toggle\" (the LTR / RTL click handler).");
        Assert.False(js.Contains("novacdr.dir", StringComparison.Ordinal),
            "NovaCdr/wwwroot/app.js must not contain \"novacdr.dir\" (the saved direction code).");
    }
}
