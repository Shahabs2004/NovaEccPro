using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using NovaCdr;

namespace NovaCdr.WebTests;

[CollectionDefinition("Suite env", DisableParallelization = true)]
public sealed class SuiteEnvCollection { }

[Collection("Suite env")]
public class SuiteSuggestionTests : IDisposable
{
    private const string FullSuite =
        "{\"sqlServer\":\"SQLHOST\",\"cdrDatabase\":\"CdrDb\",\"encrypt\":false,\"trustServerCertificate\":true}";

    private readonly string _dataDir;
    private readonly string _suiteDir;
    private readonly string? _previousDataDir;
    private readonly string? _previousSuiteDir;

    public SuiteSuggestionTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "novacdr-suite-data-" + Guid.NewGuid().ToString("N"));
        _suiteDir = Path.Combine(Path.GetTempPath(), "novacdr-suite-shared-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_suiteDir);

        _previousDataDir = Environment.GetEnvironmentVariable("NOVACDR_DATA_DIR");
        _previousSuiteDir = Environment.GetEnvironmentVariable("NOVASUITE_DIR");
        Environment.SetEnvironmentVariable("NOVACDR_DATA_DIR", _dataDir);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _suiteDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVACDR_DATA_DIR", _previousDataDir);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _previousSuiteDir);
        try { Directory.Delete(_dataDir, recursive: true); } catch { }
        try { Directory.Delete(_suiteDir, recursive: true); } catch { }
    }

    private string SettingsPath => Path.Combine(_dataDir, "settings.json");
    private string SuitePath => Path.Combine(_suiteDir, "suite.json");

    private void WriteSuite(string json) => File.WriteAllText(SuitePath, json);

    private SettingsStore NewStore() => new(SettingsPath, new FakeProtector());

    private static object? SuggestionOf(SettingsStore store)
    {
        var property = typeof(SettingsStore).GetProperty("SuiteSuggestion");
        Assert.True(property is not null, "SettingsStore.SuiteSuggestion property is missing.");
        return property!.GetValue(store);
    }

    private static string Text(object suggestion, string name)
    {
        var property = suggestion.GetType().GetProperty(name);
        Assert.True(property is not null, $"SuiteSuggestion.{name} property is missing.");
        return property!.GetValue(suggestion)?.ToString() ?? "";
    }

    private static bool Flag(object suggestion, string name)
    {
        var property = suggestion.GetType().GetProperty(name);
        Assert.True(property is not null, $"SuiteSuggestion.{name} property is missing.");
        return (bool)(property!.GetValue(suggestion) ?? false);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static SqlConnectionStringBuilder ParseConnection(string connection) => new(connection);

    private static StringContent Raw(string text) => new(text, Encoding.UTF8, "application/json");

    [Fact]
    public void ExistingSettings_SuiteIsIgnored_NoSuggestion()
    {
        File.WriteAllText(SettingsPath, "{}");
        WriteSuite(FullSuite);

        var store = NewStore();

        Assert.Null(SuggestionOf(store));
        Assert.Equal("", store.ConnectionString);
        Assert.Equal("", store.Current.ConnectionStringProtected);
    }

    [Fact]
    public void NoSettings_SuitePresent_IsSuggestionOnly()
    {
        WriteSuite(FullSuite);

        var store = NewStore();

        var suggestion = SuggestionOf(store);
        Assert.NotNull(suggestion);
        Assert.Equal("SQLHOST", Text(suggestion!, "Server"));
        Assert.Equal("CdrDb", Text(suggestion!, "Database"));
        Assert.False(Flag(suggestion!, "Encrypt"));
        Assert.True(Flag(suggestion!, "TrustServerCertificate"));
        Assert.Equal(SuitePath, Text(suggestion!, "SourcePath"));

        Assert.Equal("", store.ConnectionString);
        Assert.Equal("", store.Current.ConnectionStringProtected);
        Assert.False(store.Current.IsSetUp);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void AbsentKeys_UseAppDefaults()
    {
        WriteSuite("{\"sqlServer\":\"SQLHOST\"}");

        var suggestion = SuggestionOf(NewStore());
        Assert.NotNull(suggestion);
        Assert.Equal("SQLHOST", Text(suggestion!, "Server"));
        Assert.Equal("NovaCdr", Text(suggestion!, "Database"));
        Assert.True(Flag(suggestion!, "Encrypt"));
        Assert.False(Flag(suggestion!, "TrustServerCertificate"));
    }

    [Fact]
    public void BrokenSuite_IsIgnored_NoException_NoSuggestion()
    {
        WriteSuite("{bad json");

        var store = NewStore();

        Assert.Null(SuggestionOf(store));
        Assert.Equal("", store.ConnectionString);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void SecretSuite_IsIgnored_NoException_NoSuggestion()
    {
        WriteSuite("{\"sqlServer\":\"SQLHOST\",\"password\":\"topsecret\"}");

        var store = NewStore();

        Assert.Null(SuggestionOf(store));
        Assert.Equal("", store.ConnectionString);
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void SuiteFile_IsByteForByteUnchanged_AfterLoadAndAfterSave()
    {
        WriteSuite(FullSuite);
        var before = File.ReadAllBytes(SuitePath);

        var store = NewStore();
        Assert.Equal(before, File.ReadAllBytes(SuitePath));

        store.Update(s =>
        {
            s.PasswordHash = PasswordHasher.Hash("a-long-enough-password");
            s.ConnectionStringProtected = store.Protector.Protect("Server=db;Database=NovaCdr;Integrated Security=true");
        });

        Assert.Equal(before, File.ReadAllBytes(SuitePath));
        Assert.True(File.Exists(SettingsPath));
        Assert.Equal("Server=db;Database=NovaCdr;Integrated Security=true", store.ConnectionString);
    }

    [Fact]
    public async Task SetupApi_PrefillsTheForm_WithoutWritingSettings()
    {
        WriteSuite(FullSuite);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);
        Assert.False(File.Exists(SettingsPath));

        var response = await host.NewClient().GetAsync("/api/setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var connection = (await Json(response)).GetProperty("connectionString").GetString();
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = ParseConnection(connection!);
        Assert.Equal("SQLHOST", parsed.DataSource);
        Assert.Equal("CdrDb", parsed.InitialCatalog);
        Assert.True(parsed.IntegratedSecurity);
        Assert.False(parsed.Encrypt);
        Assert.True(parsed.TrustServerCertificate);
        Assert.Equal("", parsed.UserID);
        Assert.Equal("", parsed.Password);
        Assert.False(File.Exists(SettingsPath));
        Assert.Equal("", host.Settings.ConnectionString);
        Assert.Equal("", host.Settings.Current.ConnectionStringProtected);
    }

    [Fact]
    public async Task SetupApi_NoSuite_ReturnsEmptyConnection()
    {
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);

        var response = await host.NewClient().GetAsync("/api/setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("", (await Json(response)).GetProperty("connectionString").GetString());
        Assert.False(File.Exists(SettingsPath));
    }

    [Theory]
    [InlineData("{bad json")]
    [InlineData("{\"sqlServer\":\"SQLHOST\",\"password\":\"topsecret\"}")]
    public async Task SetupApi_BrokenOrSecretSuite_ReturnsEmptyConnection(string suiteJson)
    {
        WriteSuite(suiteJson);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);

        var response = await host.NewClient().GetAsync("/api/setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("", (await Json(response)).GetProperty("connectionString").GetString());
        Assert.Null(SuggestionOf(host.Settings));
    }

    [Fact]
    public async Task SetupApi_SqlServerAbsent_EmptyServerInForm()
    {
        WriteSuite("{\"cdrDatabase\":\"Other\"}");
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);

        var response = await host.NewClient().GetAsync("/api/setup");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var connection = (await Json(response)).GetProperty("connectionString").GetString();
        Assert.False(string.IsNullOrWhiteSpace(connection));
        var parsed = ParseConnection(connection!);
        Assert.Equal("", parsed.DataSource);
        Assert.Equal("Other", parsed.InitialCatalog);
        Assert.True(parsed.IntegratedSecurity);
        Assert.True(parsed.Encrypt);
        Assert.False(parsed.TrustServerCertificate);
    }

    [Fact]
    public async Task SetupApiFromRemoteAddress_403()
    {
        WriteSuite(FullSuite);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);
        host.Remote = IPAddress.Parse("192.0.2.10");

        var response = await host.NewClient().GetAsync("/api/setup");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task SetupApiThroughProxy_403()
    {
        WriteSuite(FullSuite);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/setup");
        request.Headers.Add("X-Forwarded-For", "192.0.2.10");

        var response = await host.NewClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task BeforeOwnerSaves_NoConnectionAttempt_AndNoMigration()
    {
        WriteSuite(FullSuite);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);

        var stores = new StoreProvider(host.Settings);
        Assert.Equal("", stores.ConnectionString);
        await Assert.ThrowsAsync<StorageNotConfiguredException>(() => stores.GetAsync(CancellationToken.None));
        var importer = new ImporterFactory(host.Settings, stores, ImportService.Settle, host.Clock);
        Assert.Null(await importer.ScanAsync(CancellationToken.None));

        var client = host.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/setup")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/state")).StatusCode);

        Assert.False(File.Exists(SettingsPath));
        Assert.Null(host.Calls.LastQuery);
        Assert.Equal(0, host.Calls.StreamCalls);
        Assert.Equal(0, host.Calls.CountCalls);
        Assert.Equal(0, host.Extensions.GetCalls);
        Assert.Equal("", stores.ConnectionString);
    }

    [Fact]
    public async Task AfterOwnerSaves_AppIsConfigured_AndSetupApiReturnsEmpty()
    {
        WriteSuite(FullSuite);
        var suiteBefore = File.ReadAllBytes(SuitePath);
        await using var host = await TestHost.StartAsync(dataFolder: _dataDir);
        var client = host.NewClient();
        var prefill = (await Json(await client.GetAsync("/api/setup")))
            .GetProperty("connectionString").GetString()!;

        var save = await client.PostAsJsonAsync("/api/setup",
            new { password = TestHost.Password, connectionString = prefill });

        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.True(File.Exists(SettingsPath));
        Assert.True(host.Settings.Current.IsSetUp);
        Assert.Equal(prefill, host.Settings.ConnectionString);

        var after = await client.GetAsync("/api/setup");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal("", (await Json(after)).GetProperty("connectionString").GetString());
        Assert.Equal(suiteBefore, File.ReadAllBytes(SuitePath));
    }
}
