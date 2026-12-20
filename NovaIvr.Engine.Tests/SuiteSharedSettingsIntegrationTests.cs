using System.Text.Json;
using Microsoft.Data.SqlClient;
using NovaIvr.Telephony;
using NovaIvr.Workflow;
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

    private string NewDir(string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string WriteSuite(string dir, string json)
    {
        var path = Path.Combine(dir, "suite.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string WriteLocal(string baseDir, string connectionString)
    {
        var path = Path.Combine(baseDir, "appsettings.local.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["connectionString"] = connectionString,
        }));
        return path;
    }

    private static async Task<(int ExitCode, string Output)> RunMainAsync(params string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var capturedOut = new StringWriter();
        var capturedError = new StringWriter();
        Console.SetOut(capturedOut);
        Console.SetError(capturedError);
        int exitCode;
        try
        {
            exitCode = await Program.Main(args);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return (exitCode, capturedOut.ToString() + capturedError.ToString());
    }

    private static string FindRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Could not find {relativePath} above {AppContext.BaseDirectory}");
    }

    private static string WriteDatabaseSettings(string audioFolder)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nova-suite-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["listenIp"] = "127.0.0.1",
            ["sipPort"] = 5060,
            ["mediaIp"] = "127.0.0.1",
            ["rtpPortStart"] = 20000,
            ["rtpPortEnd"] = 20100,
            ["allowedPeers"] = new[] { "127.0.0.0/8" },
            ["acceptedNumbers"] = new[] { "888" },
            ["audioFolder"] = audioFolder,
            ["workflowSource"] = "Database",
            ["workflowName"] = "main",
            ["recordingsFolder"] = Path.Combine(audioFolder, "Recordings"),
            ["logLevel"] = "None",
        }));
        return path;
    }

    [Fact]
    public void MissingSuiteFile_YieldsNoSuiteSource()
    {
        var dir = NewDir("missing");
        var result = SuiteSettingsReader.Load(dir);
        Assert.False(result.FileExists);
        Assert.True(result.IsValid);
        Assert.Null(result.Settings!.SqlServer);
        Assert.Empty(result.SecretKeysIgnored);
    }

    [Fact]
    public void ValidSuiteFile_BuildsExactConnectionString()
    {
        var dir = NewDir("valid");
        var json = "{\"sqlServer\":\"host\\\\instance\",\"ivrDatabase\":\"MyDb\",\"encrypt\":false,\"trustServerCertificate\":true}";
        WriteSuite(dir, json);

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.Equal("Server=host\\instance;Database=MyDb;Integrated Security=True;Encrypt=False;TrustServerCertificate=True", resolution.ConnectionString);
        Assert.Equal($"suite.json ({Path.Combine(dir, "suite.json")})", resolution.Source);
    }

    [Fact]
    public void SecretKey_IsIgnoredWithOneWarningAndValueNotStored()
    {
        var dir = NewDir("secret");
        WriteSuite(dir, "{\"sqlServer\":\"SQL01\",\"password\":\"topsecret-value\"}");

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
        var dir = NewDir("broken");
        WriteSuite(dir, "{bad json");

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
        var dir = NewDir("broken2");
        WriteSuite(dir, "{bad json");

        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=x;Database=y;");

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.False(resolution.SuiteValid);
        Assert.Equal("Server=x;Database=y;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public void InvalidJson_WhenLocalFilePresent_IsWarningOnly()
    {
        var dir = NewDir("broken-local");
        WriteSuite(dir, "{bad json");
        var baseDir = NewDir("broken-local-base");
        WriteLocal(baseDir, "Server=local;Database=local;");

        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(baseDir, dir);
        Assert.False(resolution.SuiteValid);
        Assert.Equal("Server=local;Database=local;", resolution.ConnectionString);
        Assert.Equal("appsettings.local.json", resolution.Source);
    }

    [Fact]
    public async Task NoSource_ErrorMentionsSuiteJson()
    {
        var dir = NewDir("none");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);
        var settings = WriteDatabaseSettings(dir);
        try
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => EngineRuntime.StartAsync(settings, false, CancellationToken.None));
            Assert.Contains("suite.json", ex.Message);
        }
        finally
        {
            try { File.Delete(settings); } catch { }
        }
    }

    [Theory]
    [InlineData("HOST", "HOST")]
    [InlineData("HOST\\INSTANCE", "HOST\\INSTANCE")]
    [InlineData("HOST,1433", "HOST,1433")]
    public void SqlServerForms_ProduceExpectedDataSource(string sqlServer, string expectedDataSource)
    {
        var dir = NewDir($"form-{Guid.NewGuid():N}");
        WriteSuite(dir, JsonSerializer.Serialize(new Dictionary<string, object> { ["sqlServer"] = sqlServer }));

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.True(resolution.SuiteValid, resolution.SuiteError);
        Assert.NotNull(resolution.ConnectionString);
        var builder = new SqlConnectionStringBuilder(resolution.ConnectionString);
        Assert.Equal(expectedDataSource, builder.DataSource);
        Assert.Equal(expectedDataSource, builder["Server"]);
        Assert.Contains($"Server={sqlServer};", resolution.ConnectionString);
    }

    [Theory]
    [InlineData("{\"sqlServer\":\"x;Integrated Security=False\"}", "sqlServer", "x;Integrated Security=False")]
    [InlineData("{\"sqlServer\":\"x=y\"}", "sqlServer", "x=y")]
    [InlineData("{\"sqlServer\":\"x\\\"y\"}", "sqlServer", "x\"y")]
    [InlineData("{\"sqlServer\":\"x'y\"}", "sqlServer", "x'y")]
    [InlineData("{\"sqlServer\":\"host\\nline\"}", "sqlServer", "host\nline")]
    [InlineData("{\"sqlServer\":\"SQL01\",\"ivrDatabase\":\"a;b\"}", "ivrDatabase", "a;b")]
    [InlineData("{\"sqlServer\":\"SQL01\",\"ivrDatabase\":\"a=b\"}", "ivrDatabase", "a=b")]
    [InlineData("{\"sqlServer\":\"SQL01\",\"ivrDatabase\":\"a\\\"b\"}", "ivrDatabase", "a\"b")]
    [InlineData("{\"sqlServer\":\"SQL01\",\"ivrDatabase\":\"a\\tb\"}", "ivrDatabase", "a\tb")]
    public void InjectionOrBadCharacters_AreRejected_ErrorNamesKeyNotValue(string json, string key, string value)
    {
        var dir = NewDir($"inject-{Guid.NewGuid():N}");
        WriteSuite(dir, json);

        var result = SuiteSettingsReader.Load(dir);
        Assert.False(result.IsValid);
        Assert.Null(result.Settings);
        Assert.NotNull(result.Error);
        Assert.Contains(key, result.Error);
        Assert.DoesNotContain(value, result.Error);

        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);
        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.False(resolution.SuiteValid);
        Assert.Null(resolution.ConnectionString);
        Assert.Contains(key, resolution.SuiteError);
        Assert.DoesNotContain(value, resolution.SuiteError);
    }

    [Fact]
    public void TooLongValues_AreRejected_ErrorNamesKeyNotValue()
    {
        var dir = NewDir("too-long");
        var longValue = new string('A', 129) + "VALUE";
        WriteSuite(dir, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sqlServer"] = longValue,
        }));

        var result = SuiteSettingsReader.Load(dir);
        Assert.False(result.IsValid);
        Assert.Contains("sqlServer", result.Error);
        Assert.DoesNotContain("VALUE", result.Error);

        var dir2 = NewDir("too-long-db");
        var longDb = new string('B', 129);
        WriteSuite(dir2, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sqlServer"] = "SQL01",
            ["ivrDatabase"] = longDb,
        }));
        var result2 = SuiteSettingsReader.Load(dir2);
        Assert.False(result2.IsValid);
        Assert.Contains("ivrDatabase", result2.Error);
        Assert.DoesNotContain(longDb, result2.Error);
    }

    [Fact]
    public void EncryptAndTrust_DefaultsAreTrueAndFalse()
    {
        var dir = NewDir("defaults");
        WriteSuite(dir, "{\"sqlServer\":\"SQL01\"}");

        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid);
        Assert.True(result.Settings!.Encrypt);
        Assert.False(result.Settings.TrustServerCertificate);

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.Equal("Server=SQL01;Database=NovaIvr;Integrated Security=True;Encrypt=True;TrustServerCertificate=False", resolution.ConnectionString);
    }

    [Fact]
    public void EncryptAndTrust_ExplicitValuesRoundTrip()
    {
        var dir = NewDir("explicit");
        WriteSuite(dir, "{\"sqlServer\":\"SQL01\",\"encrypt\":false,\"trustServerCertificate\":true}");

        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid);
        Assert.False(result.Settings!.Encrypt);
        Assert.True(result.Settings.TrustServerCertificate);

        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.Equal("Server=SQL01;Database=NovaIvr;Integrated Security=True;Encrypt=False;TrustServerCertificate=True", resolution.ConnectionString);
    }

    [Fact]
    public void Precedence_EnvOnly_UsesEnv()
    {
        var suiteDir = NewDir("prec-env-suite");
        var baseDir = NewDir("prec-env-base");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=env;Database=env;");

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=env;Database=env;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public void Precedence_LocalOnly_UsesLocal()
    {
        var suiteDir = NewDir("prec-local-suite");
        var baseDir = NewDir("prec-local-base");
        WriteLocal(baseDir, "Server=local;Database=local;");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=local;Database=local;", resolution.ConnectionString);
        Assert.Equal("appsettings.local.json", resolution.Source);
    }

    [Fact]
    public void Precedence_SuiteOnly_UsesSuite()
    {
        var suiteDir = NewDir("prec-suite-suite");
        var baseDir = NewDir("prec-suite-base");
        var suitePath = WriteSuite(suiteDir, "{\"sqlServer\":\"SUITE01\"}");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=SUITE01;Database=NovaIvr;Integrated Security=True;Encrypt=True;TrustServerCertificate=False", resolution.ConnectionString);
        Assert.Equal($"suite.json ({suitePath})", resolution.Source);
    }

    [Fact]
    public void Precedence_EnvAndLocal_EnvWins()
    {
        var suiteDir = NewDir("prec-el-suite");
        var baseDir = NewDir("prec-el-base");
        WriteLocal(baseDir, "Server=local;Database=local;");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=env;Database=env;");

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=env;Database=env;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public void Precedence_EnvAndSuite_EnvWins()
    {
        var suiteDir = NewDir("prec-es-suite");
        var baseDir = NewDir("prec-es-base");
        WriteSuite(suiteDir, "{\"sqlServer\":\"SUITE01\"}");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=env;Database=env;");

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=env;Database=env;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public void Precedence_LocalAndSuite_LocalWins()
    {
        var suiteDir = NewDir("prec-ls-suite");
        var baseDir = NewDir("prec-ls-base");
        WriteSuite(suiteDir, "{\"sqlServer\":\"SUITE01\"}");
        WriteLocal(baseDir, "Server=local;Database=local;");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=local;Database=local;", resolution.ConnectionString);
        Assert.Equal("appsettings.local.json", resolution.Source);
    }

    [Fact]
    public void Precedence_AllThree_EnvWins()
    {
        var suiteDir = NewDir("prec-all-suite");
        var baseDir = NewDir("prec-all-base");
        WriteSuite(suiteDir, "{\"sqlServer\":\"SUITE01\"}");
        WriteLocal(baseDir, "Server=local;Database=local;");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=env;Database=env;");

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Equal("Server=env;Database=env;", resolution.ConnectionString);
        Assert.Equal("environment variable", resolution.Source);
    }

    [Fact]
    public void Precedence_None_HasNoConnection()
    {
        var suiteDir = NewDir("prec-none-suite");
        var baseDir = NewDir("prec-none-base");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", suiteDir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var resolution = EngineConfiguration.ResolveConnection(baseDir, suiteDir);
        Assert.Null(resolution.ConnectionString);
        Assert.Equal("none", resolution.Source);
        Assert.True(resolution.SuiteValid);
    }

    [Fact]
    public async Task SecretLikeKeys_AreIgnored_ValuesNeverAppearInAnyOutput()
    {
        var dir = NewDir("secret-matrix");
        const string v1 = "VAL-PASSWORD-111";
        const string v2 = "VAL-PWD-222";
        const string v3 = "VAL-SECRET-333";
        const string v4 = "VAL-CONNSTR-444";
        WriteSuite(dir, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["sqlServer"] = "SQL01",
            ["Password"] = v1,
            ["PWD"] = v2,
            ["mySecret"] = v3,
            ["ConnectionString"] = v4,
        }));

        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid);
        Assert.Equal(4, result.SecretKeysIgnored.Count);
        Assert.Contains("Password", result.SecretKeysIgnored, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("PWD", result.SecretKeysIgnored, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("mySecret", result.SecretKeysIgnored, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ConnectionString", result.SecretKeysIgnored, StringComparer.OrdinalIgnoreCase);

        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var (exitCode, output) = await RunMainAsync("--suite-show");
        Assert.Equal(0, exitCode);
        Assert.Contains("suite.json must not contain secrets", output);
        foreach (var value in new[] { v1, v2, v3, v4 })
        {
            Assert.DoesNotContain(value, output);
        }

        var warnings = EngineRuntime.CollectSuiteWarnings(EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir));
        Assert.Single(warnings);
        Assert.Contains("suite.json must not contain secrets", warnings[0]);
        foreach (var value in new[] { v1, v2, v3, v4 })
        {
            Assert.DoesNotContain(value, warnings[0]);
        }
    }

    [Fact]
    public async Task SuiteShow_ValidFile_PrintsValuesAndSourceWithoutConnectionString()
    {
        var dir = NewDir("show-valid");
        WriteSuite(dir, "{\"sqlServer\":\"SQLSERVER01\",\"ivrDatabase\":\"NovaIvrX\",\"encrypt\":true,\"trustServerCertificate\":false}");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var (exitCode, output) = await RunMainAsync("--suite-show");

        Assert.Equal(0, exitCode);
        Assert.Contains($"Suite folder: {dir}", output);
        Assert.Contains("exists=true", output);
        Assert.Contains("sqlServer: SQLSERVER01", output);
        Assert.Contains("ivrDatabase: NovaIvrX", output);
        Assert.Contains("encrypt: True", output);
        Assert.Contains("trustServerCertificate: False", output);
        Assert.Contains($"connection source: suite.json ({Path.Combine(dir, "suite.json")})", output);
        Assert.DoesNotContain("Server=", output);
        Assert.DoesNotContain("Password", output);
        Assert.DoesNotContain("Integrated Security", output);
        Assert.DoesNotContain("Server=SQLSERVER01;Database=NovaIvrX;Integrated Security=True", output);
    }

    [Fact]
    public async Task SuiteShow_WithEnvVar_SaysEnvironmentVariableWins()
    {
        var dir = NewDir("show-env");
        WriteSuite(dir, "{\"sqlServer\":\"SQLSERVER01\"}");
        const string envConn = "Server=ENVHOST;Database=EnvDb;User Id=sa;Password=ENV-SECRET-555";
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", envConn);

        var (exitCode, output) = await RunMainAsync("--suite-show");

        Assert.Equal(0, exitCode);
        Assert.Contains("connection source: environment variable", output);
        Assert.DoesNotContain(envConn, output);
        Assert.DoesNotContain("ENV-SECRET-555", output);
        Assert.DoesNotContain("Server=", output);
        Assert.DoesNotContain("Integrated Security", output);
    }

    [Fact]
    public async Task SuiteShow_MissingFile_PrintsAndExitsZero()
    {
        var dir = NewDir("show-missing");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", null);

        var (exitCode, output) = await RunMainAsync("--suite-show");

        Assert.Equal(0, exitCode);
        Assert.Contains("suite.json: missing", output);
        Assert.Contains("exists=false", output);
        Assert.Contains("connection source: none", output);
    }

    [Fact]
    public async Task SuiteShow_InvalidFile_ExitsNonZero()
    {
        var dir = NewDir("show-invalid");
        WriteSuite(dir, "{bad json");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", dir);

        var (exitCode, output) = await RunMainAsync("--suite-show");

        Assert.NotEqual(0, exitCode);
        Assert.Contains(dir, output);
    }

    [Fact]
    public void Banner_ShowsSourceAndNeverTheConnectionString()
    {
        var audioDir = NewDir("banner-audio");
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = 5060,
            MediaIp = "127.0.0.1",
            RtpPortStart = 20000,
            RtpPortEnd = 20100,
            AllowedPeers = new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = new List<string> { "888" },
            AudioFolder = audioDir,
            RecordingsFolder = Path.Combine(audioDir, "Recordings"),
            LogLevel = "None",
        };
        var workflow = WorkflowParser.Parse(
            "{\"schemaVersion\":1,\"name\":\"banner\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var startup = new EngineStartupResult(
            new List<string>(),
            new List<string>(),
            workflow,
            "database:main",
            new EnginePublishedWorkflow(1, 1));
        const string secretConn = "Server=BANNERHOST;Database=BannerDb;User Id=sa;Password=BANNER-SECRET-666";

        foreach (var source in new[] { "environment variable", "appsettings.local.json", $"suite.json ({Path.Combine(_root, "suite.json")})" })
        {
            using var server = new SipTestServer(settings, null, new SipLogOptions { FilePrefix = "nova-ivr-engine-", LogDemoPrompt = false });
            var config = new EngineConfiguration
            {
                Sip = settings,
                WorkflowSource = "Database",
                WorkflowName = "main",
            };

            var originalOut = Console.Out;
            var captured = new StringWriter();
            Console.SetOut(captured);
            try
            {
                Program.PrintStartup("0.14.0", "appsettings.json", startup, settings, server, config, secretConn, source);
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            var output = captured.ToString();
            Assert.Contains($"connection: {source}", output);
            Assert.DoesNotContain(secretConn, output);
            Assert.DoesNotContain("BANNER-SECRET-666", output);
            Assert.DoesNotContain("Password=", output);
        }
    }

    [Fact]
    public void SampleFile_IsValidWithExpectedDefaultsAndNoSecretKeys()
    {
        var samplePath = FindRepoFile(Path.Combine("NovaIvr.Engine", "suite.sample.json"));
        var dir = NewDir("sample");
        File.Copy(samplePath, Path.Combine(dir, "suite.json"));

        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid, result.Error);
        Assert.True(result.FileExists);
        Assert.Empty(result.SecretKeysIgnored);
        Assert.False(result.Settings!.TrustServerCertificate);
        Assert.True(result.Settings.Encrypt);
        Assert.False(string.IsNullOrWhiteSpace(result.Settings.SqlServer));

        using var doc = JsonDocument.Parse(File.ReadAllText(samplePath));
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var lower = property.Name.ToLowerInvariant();
            Assert.DoesNotContain("password", lower);
            Assert.DoesNotContain("pwd", lower);
            Assert.DoesNotContain("secret", lower);
            Assert.DoesNotContain("connectionstring", lower);
        }
    }

    [Fact]
    public void SampleFile_IsCopiedToOutputAndPackage()
    {
        var outputSample = Path.Combine(AppContext.BaseDirectory, "suite.sample.json");
        Assert.True(File.Exists(outputSample), $"suite.sample.json must be copied to the output: {outputSample}");

        var csproj = FindRepoFile(Path.Combine("NovaIvr.Engine", "NovaIvr.Engine.csproj"));
        var text = File.ReadAllText(csproj);
        Assert.Contains("suite.sample.json", text);
        Assert.Contains("CopyToOutputDirectory", text);
        Assert.Contains("CopyToPublishDirectory", text);

        var dir = NewDir("sample-output");
        File.Copy(outputSample, Path.Combine(dir, "suite.json"));
        var result = SuiteSettingsReader.Load(dir);
        Assert.True(result.IsValid, result.Error);
        Assert.False(result.Settings!.TrustServerCertificate);
    }

    [Fact]
    public void SuiteWarnings_SecretKey_WrittenOnceToEngineLogWithoutValue()
    {
        var dir = NewDir("log-secret");
        const string secret = "LOG-SECRET-VALUE-777";
        WriteSuite(dir, $"{{\"sqlServer\":\"SQL01\",\"password\":\"{secret}\"}}");
        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);

        var logDir = NewDir("log-secret-logs");
        var warnings = EngineRuntime.CollectSuiteWarnings(resolution);
        Assert.Single(warnings);

        using (var log = new SipLog(logDir, "Warning", new SipLogOptions { FilePrefix = "nova-ivr-engine-", LogDemoPrompt = false }))
        {
            EngineRuntime.WriteSuiteWarnings(warnings, log, isService: false);
        }

        var logFile = Directory.GetFiles(logDir, "nova-ivr-engine-*.log").Single();
        var text = File.ReadAllText(logFile);
        Assert.Contains("suite.json must not contain secrets", text);
        Assert.Contains("password", text);
        Assert.DoesNotContain(secret, text);
        Assert.Equal(1, CountOccurrences(text, "suite.json must not contain secrets"));
    }

    [Fact]
    public void SuiteWarnings_InvalidSuiteFileWithEnvConnection_WrittenOnceToEngineLogWithPath()
    {
        var dir = NewDir("log-invalid");
        var suitePath = WriteSuite(dir, "{bad json");
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", "Server=env;Database=env;");
        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory, dir);
        Assert.False(resolution.SuiteValid);

        var logDir = NewDir("log-invalid-logs");
        var warnings = EngineRuntime.CollectSuiteWarnings(resolution);
        Assert.Single(warnings);
        Assert.Contains(suitePath, warnings[0]);

        using (var log = new SipLog(logDir, "Warning", new SipLogOptions { FilePrefix = "nova-ivr-engine-", LogDemoPrompt = false }))
        {
            EngineRuntime.WriteSuiteWarnings(warnings, log, isService: true);
        }

        var logFile = Directory.GetFiles(logDir, "nova-ivr-engine-*.log").Single();
        var text = File.ReadAllText(logFile);
        Assert.Contains(suitePath, text);
        Assert.Contains("is invalid", text);
        Assert.Equal(1, CountOccurrences(text, "is invalid"));
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }
}
