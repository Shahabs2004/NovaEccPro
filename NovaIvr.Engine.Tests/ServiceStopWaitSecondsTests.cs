using System.Text.Json;
using NovaIvr.Engine;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

public sealed class ServiceStopWaitSecondsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-ssws-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public ServiceStopWaitSecondsTests() { Directory.CreateDirectory(_root); }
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

    [Fact]
    public void DefaultIs30WhenKeyAbsent()
    {
        var path = WriteSettings(new Dictionary<string, object>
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
        });
        var config = EngineConfiguration.Load(path);
        Assert.Equal(30, config.ServiceStopWaitSeconds);
        Assert.False(config.HasServiceStopWaitSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    public void AcceptedValuesProduceNoStartupError(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            ServiceStopWaitSeconds = value,
            WorkflowFile = Path.Combine(_root, "missing.json"),
        };
        var startup = EngineStartup.Check(config);
        Assert.DoesNotContain(startup.Errors, e => e.Contains("serviceStopWaitSeconds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(301)]
    public void RejectedValuesProduceStartupError(int value)
    {
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            ServiceStopWaitSeconds = value,
        };
        var startup = EngineStartup.Check(config);
        Assert.False(startup.IsValid);
        Assert.Contains(startup.Errors, e => e.Contains("serviceStopWaitSeconds", StringComparison.Ordinal));
    }
}