using System.Text.Json;
using NovaEccPro;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

public class PortalKeySettingsTests
{
    [Fact]
    public void OldSettingsFile_NoPortalKey_LoadsWithEmpty()
    {
        var json = """{"mode":"SQL","security":{"apiKey":"","dashboardToken":"","allowedIpPatterns":"","dashboardPasswordHash":""}}""";
        var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(settings);
        Assert.Equal("", settings!.Security.PortalKeyHash);
    }

    [Fact]
    public void ApplyTo_PreservesPortalKeyHash_WhenNotProvided()
    {
        var current = new AppSettings { Security = new SecuritySettings { PortalKeyHash = "abc123hash" } };
        var dto = SettingsDto.From(current);
        var updated = dto.ApplyTo(current);
        Assert.Equal("abc123hash", updated.Security.PortalKeyHash);
    }
}
