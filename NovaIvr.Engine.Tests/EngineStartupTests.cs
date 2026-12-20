using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NovaIvr.Engine;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineStartupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-startup-{Guid.NewGuid():N}");
    private readonly TempAudioFolder _audio = new();

    public EngineStartupTests()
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

    private string WriteSettings(
        string workflowFile,
        string audioFolder,
        int sipPort,
        bool logKeyValues = false)
        => WriteFile($"settings-{Guid.NewGuid():N}.json", JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["listenIp"] = "127.0.0.1",
            ["sipPort"] = sipPort,
            ["mediaIp"] = "127.0.0.1",
            ["rtpPortStart"] = 20000,
            ["rtpPortEnd"] = 20100,
            ["allowedPeers"] = new[] { "127.0.0.0/8" },
            ["acceptedNumbers"] = new[] { "888" },
            ["mediaMode"] = "Silence",
            ["audioFolder"] = audioFolder,
            ["workflowFile"] = workflowFile,
            ["recordingsFolder"] = Path.Combine(_root, "Recordings"),
            ["logKeyValues"] = logKeyValues,
            ["logLevel"] = "None",
        }));

    private async Task<(int ExitCode, string Output, bool PortWasFree)> RunProgramRefusalAsync(string settingsPath, int busyPort)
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
            exitCode = await Program.Main(new[] { settingsPath });
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        var bindErrorAbsent = !capturedError.ToString().Contains("Cannot listen for SIP", StringComparison.Ordinal);
        return (exitCode, capturedOut + capturedError.ToString(), bindErrorAbsent);
    }

    private static int BindBusyPort(out UdpClient holder)
    {
        holder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)holder.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public async Task S1_InvalidWorkflow_RefusesToStartBeforeBindingThePort()
    {
        _audio.WritePrompt("greeting.wav");
        var workflowPath = WriteFile("invalid-workflow.json", """
            { "schemaVersion": 1, "name": "invalid", "startStepId": "play", "steps": [
              { "id": "play", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": {} } ] }
            """);
        var busyPort = BindBusyPort(out var holder);
        using (holder)
        {
            var settings = WriteSettings(workflowPath, _audio.Path, busyPort);
            var (exitCode, output, beforeBind) = await RunProgramRefusalAsync(settings, busyPort);

            Assert.NotEqual(0, exitCode);
            Assert.True(beforeBind);
            Assert.Contains("Workflow validation error", output);
            Assert.Contains("does not end in HangUp", output);
        }
    }

    [Fact]
    public async Task S2_DatabaseSteps_AreRefusedWithStepIds()
    {
        var workflowPath = WriteFile("database-workflow.json", """
            { "schemaVersion": 1, "name": "db", "startStepId": "check", "steps": [
              { "id": "check", "type": "CheckBlacklist", "settings": {}, "next": { "allowed": "save", "blocked": "end" } },
              { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "CallId" ] }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        var busyPort = BindBusyPort(out var holder);
        using (holder)
        {
            var settings = WriteSettings(workflowPath, _audio.Path, busyPort);
            var (exitCode, output, beforeBind) = await RunProgramRefusalAsync(settings, busyPort);

            Assert.NotEqual(0, exitCode);
            Assert.True(beforeBind);
            Assert.Contains("database steps", output);
            Assert.Contains("CheckBlacklist step 'check'", output);
            Assert.Contains("SaveCallData step 'save'", output);
        }
    }

    [Fact]
    public async Task S3_MissingAudioFolder_RefusesToStart()
    {
        var workflowPath = WriteFile("valid-workflow.json", """
            { "schemaVersion": 1, "name": "valid", "startStepId": "play", "steps": [
              { "id": "play", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        var missingFolder = Path.Combine(_root, "no-such-audio-folder");
        var busyPort = BindBusyPort(out var holder);
        using (holder)
        {
            var settings = WriteSettings(workflowPath, missingFolder, busyPort);
            var (exitCode, output, beforeBind) = await RunProgramRefusalAsync(settings, busyPort);

            Assert.NotEqual(0, exitCode);
            Assert.True(beforeBind);
            Assert.Contains("audio folder", output);
            Assert.Contains(missingFolder, output);
        }
    }

    [Fact]
    public async Task S4_MissingPromptFiles_AllAreListed()
    {
        _audio.WritePrompt("greeting.wav");
        var workflowPath = WriteFile("missing-prompts-workflow.json", """
            { "schemaVersion": 1, "name": "prompts", "startStepId": "first", "steps": [
              { "id": "first", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "second" } },
              { "id": "second", "type": "PlayAudio", "settings": { "audio": "missing-one.wav" }, "next": { "success": "third" } },
              { "id": "third", "type": "PlayAudio", "settings": { "audio": "missing-two.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        var busyPort = BindBusyPort(out var holder);
        using (holder)
        {
            var settings = WriteSettings(workflowPath, _audio.Path, busyPort);
            var (exitCode, output, beforeBind) = await RunProgramRefusalAsync(settings, busyPort);

            Assert.NotEqual(0, exitCode);
            Assert.True(beforeBind);
            Assert.Contains("missing-one.wav", output);
            Assert.Contains("missing-two.wav", output);
            Assert.DoesNotContain("greeting.wav,", output);
        }
    }

    [Fact]
    public void S5_ShippedSampleWorkflow_IsValidAndAllItsPromptsAreFound()
    {
        foreach (var name in new[] { "greeting.wav", "Code.wav", "CodeRetry.wav", "problem.wav", "problemRetry.wav", "goodbye.wav" })
        {
            _audio.WritePrompt(name);
        }

        var samplePath = Path.Combine(AppContext.BaseDirectory, "sample-workflow.json");
        var workflow = WorkflowParser.Parse(File.ReadAllText(samplePath));
        var validation = WorkflowValidator.Validate(workflow);
        Assert.True(validation.IsValid, string.Join(" | ", validation.Errors));

        var config = new EngineConfiguration
        {
            Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _audio.Path },
            WorkflowFile = samplePath,
        };
        var startup = EngineStartup.Check(config);

        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.NotNull(startup.Workflow);
        Assert.Equal("main-menu", startup.Workflow!.StartStepId);
        Assert.Equal("Menu", startup.Workflow.FindStep("main-menu")!.Type);
        var promptNames = EngineStartup.CollectPromptNames(startup.Workflow);
        Assert.Contains("greeting.wav", promptNames);
        Assert.Contains("Code.wav", promptNames);
        Assert.Contains("CodeRetry.wav", promptNames);
        Assert.Contains("problem.wav", promptNames);
        Assert.Contains("problemRetry.wav", promptNames);
        Assert.Contains("goodbye.wav", promptNames);
    }

    [Fact]
    public void S6_EngineAppSettings_HasSafeEngineDefaults()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "engine-appsettings.json");
        var config = EngineConfiguration.Load(path);

        Assert.Equal("sample-workflow.json", config.WorkflowFile);
        Assert.Equal(@"C:\NovaIvr.Sip\Audio", config.Sip.AudioFolder);
        Assert.False(config.Sip.LogKeyValues);
        Assert.Equal(5060, config.Sip.SipPort);
        Assert.Contains("888", config.Sip.AcceptedNumbers);
        Assert.Empty(config.UnusedSettingKeys);
    }

    [Fact]
    public void S7_MissingWorkflowFile_IsRefused()
    {
        var config = new EngineConfiguration
        {
            Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _audio.Path },
            WorkflowFile = Path.Combine(_root, "does-not-exist.json"),
        };

        var startup = EngineStartup.Check(config);

        Assert.False(startup.IsValid);
        Assert.Contains(startup.Errors, e => e.Contains("workflow file", StringComparison.OrdinalIgnoreCase)
                                             && e.Contains("does not exist", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void S8_ProgramVersion_Is090()
    {
        Assert.Equal("0.14.0", Program.GetVersion());
    }
}
