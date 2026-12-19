using NovaSuite;

namespace NovaIvr.Engine.Tests;

public sealed class SuiteSharedSettingsIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-suite-integration-{Guid.NewGuid():N}");
    private readonly string? _previousSuiteDir;
    private readonly string? _previousConnStr;

    public SuiteSharedSettingsIntegrationTests()
    {
        Directory.CreateDirectory(_root);
        _previousSuiteDir = Environment.GetEnvironmentVariable("NOVASUITE_DIR");
        _previousConnStr = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _previousSuiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", _previousConnStr);
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void MissingSuiteFile_YieldsNoSuiteSource()
    {
        var dir = Path.Combine(_root, "missing");
        Directory.CreateDirectory(dir);
        var result = SuiteSettingsReader.Load(dir);
        Assert.False(result.FileExists);
        Assert.True(result.IsValid);
        Assert.Null(result.Settings!.SqlServer);
        Assert.Empty(result.SecretKeysIgnored);
    }

    [Fact]
    public void ValidSuiteFile_BuildsExactConnectionString()
    {
        var dir = Path.Combine(_root, "valid");
        Directory.CreateDirectory(dir);
        var json = "{\"sqlServer\":\"host\\\\instance\",\"ivrDatabase\":\"MyDb\",\"encrypt\":false,\"trustServerCertificate\":true}";
        File.WriteAllText(Path.Combine(dir, "suite.json"), json);

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.Equal("Server=host\\instance;Database=MyDb;Integrated Security=True;Encrypt=False;TrustServerCertificate=True", resolution.ConnectionString);
        Assert.Equal($"suite.json ({Path.Combine(dir, "suite.json")})", resolution.Source);
    }

    [Fact]
    public void SecretKey_IsIgnoredWithOneWarningAndValueNotStored()
    {
        var dir = Path.Combine(_root, "secret");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "suite.json"),
            "{\"sqlServer\":\"SQL01\",\"password\":\"topsecret-value\"}");

        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid);
        Assert.Equal("SQL01", result.Settings!.SqlServer);
        Assert.Single(result.SecretKeysIgnored);
        Assert.Equal("password", result.SecretKeysIgnored[0]);
        var text = File.ReadAllText(Path.Combine(dir, "suite.json"));
        Assert.Contains("topsecret-value", text); // value on disk, but reader ignores
        Assert.DoesNotContain("topsecret-value", result.Settings.SqlServer ?? "");
    }

    [Fact]
    public void InvalidJson_WhenConnectionNeeded_IsErrorWithPath()
    {
        var dir = Path.Combine(_root, "broken");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "suite.json"), "{bad json");

        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.False(resolution.SuiteValid);
        Assert.NotNull(resolution.SuiteError);
        Assert.Contains(dir, resolution.SuitePath);
        Assert.Null(resolution.ConnectionString);
    }

    [Fact]
    public void InvalidJson_WhenEnvVarPresent_IsWarningOnly()
    {
        var dir = Path.Combine(_root, "broken2");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "suite.json"), "{bad json");

        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=x;Database=y;");

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.False(resolution.SuiteValid);
        Assert.Equal("Server=x;Database=y;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public async Task SuiteShow_MissingFile_PrintsAndExitsZero()
    {
        var dir = Path.Combine(_root, "show-missing");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var capturedOut = new StringWriter();
        var capturedErr = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedErr);
        int exitCode;
        try
        {
            exitCode = await Program.Main(new[] { "--suite-show" });
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        var output = capturedOut.ToString() + capturedErr.ToString();
        Assert.Equal(0, exitCode);
        Assert.Contains("suite.json: missing", output);
        Assert.Contains("connection source: none", output);
    }

    [Fact]
    public async Task SuiteShow_InvalidFile_ExitsNonZero()
    {
        var dir = Path.Combine(_root, "show-invalid");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "suite.json"), "{bad json");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var capturedOut = new StringWriter();
        var capturedErr = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedErr);
        int exitCode;
        try
        {
            exitCode = await Program.Main(new[] { "--suite-show" });
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }

        Assert.NotEqual(0, exitCode);
    }
}
