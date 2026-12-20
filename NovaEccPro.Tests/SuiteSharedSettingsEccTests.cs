using System.Text.Json;
using NovaEccPro;
using NovaSuite;

namespace NovaEccPro.Tests;

public sealed class SuiteSharedSettingsEccTests : IDisposable
{
    private readonly string _dataDir;
    private readonly string _suiteDir;
    private readonly string? _prevDataDir;
    private readonly string? _prevSuiteDir;

    public SuiteSharedSettingsEccTests()
    {
        _dataDir = Path.Combine(Path.GetTempPath(), "nova-ecc-suite-" + Guid.NewGuid().ToString("N"));
        _suiteDir = Path.Combine(Path.GetTempPath(), "nova-suite-ecc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_suiteDir);

        _prevDataDir = Environment.GetEnvironmentVariable("NOVAECC_DATA_DIR");
        _prevSuiteDir = Environment.GetEnvironmentVariable("NOVASUITE_DIR");
        Environment.SetEnvironmentVariable("NOVAECC_DATA_DIR", _dataDir);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _suiteDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVAECC_DATA_DIR", _prevDataDir);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _prevSuiteDir);
        try { Directory.Delete(_dataDir, recursive: true); } catch { }
        try { Directory.Delete(_suiteDir, recursive: true); } catch { }
    }

    private string SettingsPath => Path.Combine(_dataDir, "settings.json");
    private string SuitePath => Path.Combine(_suiteDir, "suite.json");

    private void WriteSuite(string json) => File.WriteAllText(SuitePath, json);

    private void WriteSavedSettings(AppSettings settings) =>
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));

    [Fact]
    public void SavedSettings_Present_SuiteIsIgnored()
    {
        var saved = new AppSettings
        {
            Sql = new SqlSettings
            {
                Server = "SAVED",
                Database = "SavedDb",
                IntegratedSecurity = false,
                User = "u",
                Password = "p",
                Encrypt = true,
                TrustServerCertificate = false,
            }
        };
        WriteSavedSettings(saved);
        WriteSuite("{\"sqlServer\":\"SUITE\",\"eccDatabase\":\"SuiteDb\",\"encrypt\":false,\"trustServerCertificate\":true}");

        var store = SettingsStore.Load();

        Assert.Equal("SAVED", store.Current.Sql.Server);
        Assert.Equal("SavedDb", store.Current.Sql.Database);
        Assert.True(store.Current.Sql.Encrypt);
        Assert.False(store.Current.Sql.TrustServerCertificate);
        Assert.Null(store.SuiteDefaultsPath);
    }

    [Fact]
    public void NoSavedSettings_SuitePresent_ValuesComeFromSuite()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"eccDatabase\":\"SuiteDb\",\"encrypt\":false,\"trustServerCertificate\":true}");

        var store = SettingsStore.Load();

        Assert.Equal("SUITE", store.Current.Sql.Server);
        Assert.Equal("SuiteDb", store.Current.Sql.Database);
        Assert.False(store.Current.Sql.Encrypt);
        Assert.True(store.Current.Sql.TrustServerCertificate);
        Assert.Equal(SuitePath, store.SuiteDefaultsPath);
    }

    [Fact]
    public void NoSavedSettings_NoSuite_DefaultsAreToday()
    {
        var store = SettingsStore.Load();

        Assert.Equal("localhost", store.Current.Sql.Server);
        Assert.Equal("PhoneBook", store.Current.Sql.Database);
        Assert.False(store.Current.Sql.Encrypt);
        Assert.True(store.Current.Sql.TrustServerCertificate);
        Assert.Null(store.SuiteDefaultsPath);
    }

    [Fact]
    public void BrokenSuite_DefaultsAreToday_NoException()
    {
        WriteSuite("{bad json");

        var store = SettingsStore.Load();

        Assert.Equal("localhost", store.Current.Sql.Server);
        Assert.Equal("PhoneBook", store.Current.Sql.Database);
        Assert.False(store.Current.Sql.Encrypt);
        Assert.True(store.Current.Sql.TrustServerCertificate);
        Assert.Null(store.SuiteDefaultsPath);
    }

    [Fact]
    public void SecretSuite_DefaultsAreToday()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"password\":\"topsecret-value\"}");

        var store = SettingsStore.Load();

        Assert.Equal("localhost", store.Current.Sql.Server);
        Assert.Equal("PhoneBook", store.Current.Sql.Database);
        Assert.Null(store.SuiteDefaultsPath);
    }

    [Fact]
    public void EncryptAbsent_KeepsFalse()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"eccDatabase\":\"SuiteDb\"}");

        var store = SettingsStore.Load();

        Assert.Equal("SUITE", store.Current.Sql.Server);
        Assert.Equal("SuiteDb", store.Current.Sql.Database);
        Assert.False(store.Current.Sql.Encrypt);
        Assert.True(store.Current.Sql.TrustServerCertificate);
    }

    [Fact]
    public void TrustPresentFalse_IsApplied()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"trustServerCertificate\":false}");

        var store = SettingsStore.Load();

        Assert.False(store.Current.Sql.TrustServerCertificate);
    }

    [Fact]
    public void SqlServerAbsent_KeepsLocalhost()
    {
        WriteSuite("{\"eccDatabase\":\"SuiteDb\"}");

        var store = SettingsStore.Load();

        Assert.Equal("localhost", store.Current.Sql.Server);
        Assert.Equal("SuiteDb", store.Current.Sql.Database);
    }

    [Fact]
    public void EccDatabaseAbsent_KeepsPhoneBook()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\"}");

        var store = SettingsStore.Load();

        Assert.Equal("SUITE", store.Current.Sql.Server);
        Assert.Equal("PhoneBook", store.Current.Sql.Database);
        Assert.False(store.Current.Sql.Encrypt);
        Assert.True(store.Current.Sql.TrustServerCertificate);
    }

    [Fact]
    public void CorruptSettingsFile_BehaviourUnchanged()
    {
        File.WriteAllText(SettingsPath, "{ not json");
        WriteSuite("{\"sqlServer\":\"SUITE\"}");

        var store = SettingsStore.Load();

        Assert.Equal("localhost", store.Current.Sql.Server);
        Assert.Equal("PhoneBook", store.Current.Sql.Database);
        Assert.Null(store.SuiteDefaultsPath);
    }

    [Fact]
    public void Save_DoesNotTouchSuiteFile()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"eccDatabase\":\"SuiteDb\",\"encrypt\":false,\"trustServerCertificate\":true}");
        var before = File.ReadAllBytes(SuitePath);

        var store = SettingsStore.Load();
        store.Save(new AppSettings
        {
            Sql = new SqlSettings { Server = "CHANGED", Database = "ChangedDb", Encrypt = true, TrustServerCertificate = false }
        });

        var after = File.ReadAllBytes(SuitePath);
        Assert.Equal(before, after);
        Assert.Equal("CHANGED", store.Current.Sql.Server);
    }

    [Fact]
    public void SuiteFile_ByteForByte_UnchangedAfterLoad()
    {
        WriteSuite("{\"sqlServer\":\"SUITE\",\"eccDatabase\":\"SuiteDb\",\"encrypt\":false,\"trustServerCertificate\":true}");
        var before = File.ReadAllBytes(SuitePath);

        SettingsStore.Load();

        var after = File.ReadAllBytes(SuitePath);
        Assert.Equal(before, after);
    }
}
