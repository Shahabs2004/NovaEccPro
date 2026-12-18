namespace NovaIvr.Engine.Tests;

public sealed class PackageLayoutTests
{
    [Fact]
    public void AppSettingsLocalJson_IsNotInOutput()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.local.json");
        Assert.False(File.Exists(path), $"appsettings.local.json must not be copied to the output: {path}");
    }
}