using System.Text.Json;
using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

public sealed class DatabaseStartWaitSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-dbwait-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public DatabaseStartWaitSettingsTests() { Directory.CreateDirectory(_root); }

    public void Dispose()
    {
        _audio.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string WriteSettings(Dictionary<string, object> dict)
    {
        var path = Path.Combine(_root, $"settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(dict));
        return path;
    }

    private Dictionary<string, object> BaseSettings() => new()
    {
        ["listenIp"] = "127.0.0.1",
        ["sipPort"] = 5060,
        ["mediaIp"] = "127.0.0.1",
        ["rtpPortStart"] = 20000,
        ["rtpPortEnd"] = 20100,
        ["allowedPeers"] = new[] { "127.0.0.0/8" },
        ["acceptedNumbers"] = new[] { "888" },
        ["audioFolder"] = _audio.Path,
        ["workflowFile"] = Path.Combine(_root, "w.json"),
        ["logLevel"] = "None",
    };

    [Fact]
    public void DefaultIs300WhenKeyAbsent()
    {
        var path = WriteSettings(BaseSettings());
        var config = EngineConfiguration.Load(path);
        Assert.Equal(300, config.DatabaseStartWaitSeconds);
        Assert.False(config.HasDatabaseStartWaitSeconds);
        Assert.DoesNotContain("databaseStartWaitSeconds", config.UnusedSettingKeys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    [InlineData(1800)]
    public void AcceptedValuesAreParsedAndProduceNoStartupError(int value)
    {
        var dict = BaseSettings();
        dict["databaseStartWaitSeconds"] = value;
        var path = WriteSettings(dict);
        var config = EngineConfiguration.Load(path);
        Assert.Equal(value, config.DatabaseStartWaitSeconds);
        Assert.True(config.HasDatabaseStartWaitSeconds);
        Assert.Empty(config.UnusedSettingKeys);

        var startup = EngineStartup.Check(config);
        Assert.DoesNotContain(startup.Errors, e => e.Contains("databaseStartWaitSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1801)]
    public void RejectedValuesProduceStartupError(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            DatabaseStartWaitSeconds = value,
        };
        var startup = EngineStartup.Check(config);
        Assert.False(startup.IsValid);
        Assert.Contains(startup.Errors, e => e.Contains("databaseStartWaitSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1801)]
    public async Task RejectedValue_ProducesDatabaseStartupError(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            WorkflowSource = "Database",
            WorkflowName = "main",
            DatabaseStartWaitSeconds = value,
        };
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = null };
        var result = await EngineStartup.CheckAsync(config, store);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("databaseStartWaitSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void ShippedAppSettings_HasDefault300AndNoUnusedKeys()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "engine-appsettings.json");
        var config = EngineConfiguration.Load(path);
        Assert.Equal(300, config.DatabaseStartWaitSeconds);
        Assert.Empty(config.UnusedSettingKeys);
    }
}
