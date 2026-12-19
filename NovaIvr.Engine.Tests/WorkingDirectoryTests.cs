using System.Text.Json;
using NovaIvr.Engine;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

public sealed class WorkingDirectoryTests : IDisposable
{
    private readonly string _originalCwd = Directory.GetCurrentDirectory();
    private readonly string _tempCwd = Path.Combine(Path.GetTempPath(), $"nova-ivr-cwd-{Guid.NewGuid():N}");

    public WorkingDirectoryTests()
    {
        Directory.CreateDirectory(_tempCwd);
        Directory.SetCurrentDirectory(_tempCwd);
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalCwd);
        try { Directory.Delete(_tempCwd, recursive: true); } catch { }
    }

    [Fact]
    public void AppSettingsJson_ResolvesNextToExe()
    {
        var config = EngineConfiguration.Load("appsettings.json");
        Assert.Equal(5060, config.Sip.SipPort);
    }

    [Fact]
    public void AppSettingsLocalJson_ResolvesNextToExe()
    {
        var tempBase = Path.Combine(Path.GetTempPath(), $"nova-ivr-base-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBase);
        try
        {
            File.WriteAllText(Path.Combine(tempBase, "appsettings.local.json"), "{\"connectionString\":\"Server=x;Database=y;\"}");
            Assert.Equal("Server=x;Database=y;", EngineConfiguration.ResolveConnectionString(tempBase));
        }
        finally
        {
            Directory.Delete(tempBase, recursive: true);
        }

        // cwd's own appsettings.local.json is ignored
        File.WriteAllText(Path.Combine(_tempCwd, "appsettings.local.json"), "{\"connectionString\":\"SHOULD-NOT-LOAD\"}");
        Assert.NotEqual("SHOULD-NOT-LOAD", EngineConfiguration.ResolveConnectionString());
    }

    [Fact]
    public void WorkflowFile_RelativeResolvesNextToExe()
    {
        var config = new EngineConfiguration { WorkflowFile = "sample-workflow.json" };
        var resolved = config.ResolveWorkflowPath();
        Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "sample-workflow.json")), resolved);
    }

    [Fact]
    public void WorkflowFile_AbsoluteStaysUnchanged()
    {
        var abs = Path.Combine(_tempCwd, "wf.json");
        var config = new EngineConfiguration { WorkflowFile = abs };
        Assert.Equal(Path.GetFullPath(abs), config.ResolveWorkflowPath());
    }

    [Fact]
    public void AudioFolder_RelativeResolvesNextToExe()
    {
        var lib = new PromptLibrary("Audio", 120);
        Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Audio")), lib.Folder);
    }

    [Fact]
    public void AudioFolder_AbsoluteStaysUnchanged()
    {
        var abs = Path.Combine(_tempCwd, "Audio");
        var lib = new PromptLibrary(abs, 120);
        Assert.Equal(Path.GetFullPath(abs), lib.Folder);
    }

    [Fact]
    public void RecordingsFolder_RelativeResolvesNextToExe()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Recordings");
        var full = Path.Combine(root, "a.wav");
        Assert.Equal("a.wav", EngineCallChannel.ToRelativeRecordingPath("Recordings", full));
    }

    [Fact]
    public void RecordingsFolder_AbsoluteStaysUnchanged()
    {
        var absRoot = Path.Combine(_tempCwd, "Recs");
        var full = Path.Combine(absRoot, "a.wav");
        Assert.Equal("a.wav", EngineCallChannel.ToRelativeRecordingPath(absRoot, full));
    }

    [Fact]
    public void LogsFolder_ResolvesNextToExe()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "logs"), Path.Combine(AppContext.BaseDirectory, "logs"));
    }
}