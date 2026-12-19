using System.Text.Json;
using NovaIvr.Engine;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

public sealed class RecordingRetentionSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-rr-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public RecordingRetentionSettingsTests() { Directory.CreateDirectory(_root); }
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

    private Dictionary<string, object> Base() => new()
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
    public void DefaultsWhenKeysMissing()
    {
        var path = WriteSettings(Base());
        var config = EngineConfiguration.Load(path);
        Assert.Equal(0, config.RecordingRetentionDays);
        Assert.False(config.HasRecordingRetentionDays);
        Assert.Equal(60, config.RecordingCleanupIntervalMinutes);
        Assert.False(config.HasRecordingCleanupIntervalMinutes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3650)]
    public void AcceptedRetentionValues(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            RecordingRetentionDays = value,
            RecordingCleanupIntervalMinutes = 60,
            WorkflowFile = Path.Combine(_root, "missing.json"),
        };
        var startup = EngineStartup.Check(config);
        Assert.DoesNotContain(startup.Errors, e => e.Contains("recordingRetentionDays", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public void RejectedRetentionValues(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            RecordingRetentionDays = value,
            RecordingCleanupIntervalMinutes = 60,
        };
        var startup = EngineStartup.Check(config);
        Assert.Contains(startup.Errors, e => e.Contains("recordingRetentionDays", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1441)]
    public void RejectedIntervalValues(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            RecordingRetentionDays = 1,
            RecordingCleanupIntervalMinutes = value,
        };
        var startup = EngineStartup.Check(config);
        Assert.Contains(startup.Errors, e => e.Contains("recordingCleanupIntervalMinutes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(1440)]
    public void AcceptedIntervalValues(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            RecordingRetentionDays = 1,
            RecordingCleanupIntervalMinutes = value,
            WorkflowFile = Path.Combine(_root, "missing.json"),
        };
        var startup = EngineStartup.Check(config);
        Assert.DoesNotContain(startup.Errors, e => e.Contains("recordingCleanupIntervalMinutes", StringComparison.Ordinal));
    }
}
