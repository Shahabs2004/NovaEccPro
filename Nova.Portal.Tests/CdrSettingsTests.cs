using System.Text.Json;

namespace Nova.Portal.Tests;

public class CdrSettingsTests
{
    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-cdrsettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void DefaultIsTheCdrPortAndEccDefaultIsKept()
    {
        var store = new PortalSettingsStore(NewFolder());

        Assert.Equal("http://127.0.0.1:8090", store.Current.CdrBaseUrl);
        Assert.Equal("http://127.0.0.1:8080", store.Current.EccBaseUrl);
        Assert.Null(store.CdrProblem);
        Assert.Null(store.EccProblem);
    }

    [Fact]
    public void SettingsFileWithoutTheCdrKeyLoadsWithTheDefault()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "Port": 8443 }""");

        var store = new PortalSettingsStore(folder);

        Assert.Null(store.Problem);
        Assert.Equal("http://127.0.0.1:8090", store.Current.CdrBaseUrl);
    }

    [Fact]
    public void CdrUrlIsSavedAndReloaded()
    {
        var folder = NewFolder();
        var store = new PortalSettingsStore(folder);
        store.Update(s => s.CdrBaseUrl = "http://127.0.0.1:9099");

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")));
        Assert.Equal("http://127.0.0.1:9099", doc.RootElement.GetProperty("CdrBaseUrl").GetString());
        Assert.Equal("http://127.0.0.1:9099", new PortalSettingsStore(folder).Current.CdrBaseUrl);
    }

    [Theory]
    [InlineData("", "The CDR base URL is required.")]
    [InlineData("not a url", "The CDR base URL is not a valid URL.")]
    [InlineData("https://127.0.0.1:8090", "The CDR base URL must use http.")]
    [InlineData("http://user:pw@127.0.0.1:8090", "The CDR base URL must not contain user info.")]
    [InlineData("http://cdr.example:8090", "The CDR base URL host must be loopback (127.0.0.1, ::1, or localhost).")]
    public void BadCdrUrlGivesAClearMessage(string value, string expected)
    {
        var message = PortalSettingsStore.ValidateCdrBaseUrl(value, out var normalized);

        Assert.Equal(expected, message);
        Assert.Null(normalized);
    }

    [Fact]
    public void GoodCdrUrlIsNormalizedWithoutTrailingSlashOrPath()
    {
        var message = PortalSettingsStore.ValidateCdrBaseUrl(" http://localhost:8090/ignored?q=1 ", out var normalized);

        Assert.Null(message);
        Assert.Equal("http://localhost:8090", normalized);
    }

    [Fact]
    public void BadCdrUrlDisablesOnlyCdr()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "CdrBaseUrl": "ftp://evil.example" }""");
        var messages = new List<string>();

        var store = new PortalSettingsStore(folder, messages.Add);

        Assert.Null(store.Problem);
        Assert.Null(store.EccProblem);
        Assert.False(store.EccDisabled);
        Assert.True(store.CdrDisabled);
        Assert.NotNull(store.CdrProblem);
        Assert.Contains(messages, m => m.Contains("CDR disabled", StringComparison.Ordinal));
    }

    [Fact]
    public void BadValueNeverLeavesTheWrongKeyBehind()
    {
        var folder = NewFolder();
        var store = new PortalSettingsStore(folder);

        store.Update(s => s.CdrBaseUrl = "http://127.0.0.1:9099");
        store.Update(s => s.EccBaseUrl = "http://127.0.0.1:8081");

        Assert.Equal("http://127.0.0.1:9099", store.Current.CdrBaseUrl);
        Assert.Equal("http://127.0.0.1:8081", store.Current.EccBaseUrl);
    }
}
