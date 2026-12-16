using System.Text.Json;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineStartupFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-fix-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public EngineStartupFixTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        _audio.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string WriteSettings(bool includeUnusedKey)
    {
        var dict = new Dictionary<string, object>
        {
            ["listenIp"] = "127.0.0.1",
            ["sipPort"] = 5060,
            ["mediaIp"] = "127.0.0.1",
            ["rtpPortStart"] = 20000,
            ["rtpPortEnd"] = 20100,
            ["allowedPeers"] = new[] { "127.0.0.0/8" },
            ["acceptedNumbers"] = new[] { "888" },
            ["audioFolder"] = _audio.Path,
            ["workflowFile"] = "workflow.json",
            ["logLevel"] = "None",
        };

        if (includeUnusedKey)
        {
            dict["mediaMode"] = "Silence";
        }

        return WriteFile($"settings-{Guid.NewGuid():N}.json", JsonSerializer.Serialize(dict));
    }

    [Fact]
    public void ShippedTrimmedAppSettings_LoadsValidatesAndPassesStartup()
    {
        foreach (var name in new[] { "greeting.wav", "Code.wav", "CodeRetry.wav", "problem.wav", "problemRetry.wav", "goodbye.wav" })
        {
            _audio.WritePrompt(name);
        }

        var settingsPath = Path.Combine(AppContext.BaseDirectory, "engine-appsettings.json");
        var config = EngineConfiguration.Load(settingsPath);

        config.Sip.Validate();

        Assert.Equal("sample-workflow.json", config.WorkflowFile);
        Assert.Empty(config.UnusedSettingKeys);

        var startupConfig = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = _audio.Path },
            WorkflowFile = Path.Combine(AppContext.BaseDirectory, "sample-workflow.json"),
            UnusedSettingKeys = config.UnusedSettingKeys,
        };

        var startup = EngineStartup.Check(startupConfig);

        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.NotNull(startup.Workflow);
    }

    [Fact]
    public void LogFilePrefix_Engine_UsesEngineName()
    {
        var directory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(directory);
        var options = new SipLogOptions
        {
            FilePrefix = "nova-ivr-engine-",
        };
        using var log = new SipLog(directory, "Information", options);

        Assert.NotNull(log.FilePath);
        Assert.Contains("nova-ivr-engine-", Path.GetFileName(log.FilePath!));
    }

    [Fact]
    public void CheckBlacklistWarning_IsNotPrintedAtEngineStartup()
    {
        _audio.WritePrompt("greeting.wav");
        var workflowPath = WriteFile("workflow.json", """
            { "schemaVersion": 1, "name": "valid", "startStepId": "play", "steps": [
              { "id": "play", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        var settingsPath = WriteSettings(includeUnusedKey: false);
        var json = File.ReadAllText(settingsPath).Replace("workflow.json", workflowPath.Replace("\\", "\\\\"));
        File.WriteAllText(settingsPath, json);

        var config = EngineConfiguration.Load(settingsPath);
        var startup = EngineStartup.Check(config);

        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.DoesNotContain(startup.Warnings, w => w.Contains("CheckBlacklist", StringComparison.Ordinal));
    }

    [Fact]
    public void UnusedSetting_ProducesStartupWarning()
    {
        _audio.WritePrompt("greeting.wav");
        var workflowPath = WriteFile("workflow.json", """
            { "schemaVersion": 1, "name": "valid", "startStepId": "play", "steps": [
              { "id": "play", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        var settingsPath = WriteSettings(includeUnusedKey: true);
        // point workflowFile at the temp workflow by rewriting settings
        var json = File.ReadAllText(settingsPath).Replace("workflow.json", workflowPath.Replace("\\", "\\\\"));
        File.WriteAllText(settingsPath, json);

        var config = EngineConfiguration.Load(settingsPath);
        var startup = EngineStartup.Check(config);

        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.Contains(
            startup.Warnings,
            warning => warning == "setting 'mediaMode' is not used by the engine (the workflow decides this)");
    }
}
