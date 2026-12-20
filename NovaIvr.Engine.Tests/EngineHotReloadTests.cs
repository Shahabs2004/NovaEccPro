using System.IO;
using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineHotReloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-hotreload-{Guid.NewGuid():N}");
    private readonly string _logDir;

    public EngineHotReloadTests()
    {
        Directory.CreateDirectory(_root);
        _logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static string V1Json => "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";
    private static string V2Json => "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";

    private EngineConfiguration DbConfig(int reloadSeconds = 30) => new EngineConfiguration
    {
        Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root },
        WorkflowSource = "Database",
        WorkflowName = "main",
        WorkflowReloadSeconds = reloadSeconds,
    };

    private static PublishedWorkflow MakePublished(string json, int version) =>
        new(1, 1, version, json, DateTime.UtcNow, null, null);

    private static EntryPoint Ep(string number, string workflow, bool enabled = true) =>
        new(number, 1, workflow, enabled);

    private static string NamedJson(string name) =>
        "{\"schemaVersion\":1,\"name\":\"" + name + "\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";

    private static EngineWorkflowHolder MakeHolder(string json, int version, params (string Number, string Workflow)[] routes)
    {
        var routeMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (number, workflow) in routes)
        {
            routeMap[number] = workflow;
        }

        var publishedMap = new Dictionary<string, EnginePublishedWorkflow>(StringComparer.Ordinal)
        {
            ["main"] = new EnginePublishedWorkflow(1, version),
        };
        foreach (var (_, workflow) in routes)
        {
            if (!publishedMap.ContainsKey(workflow))
            {
                publishedMap[workflow] = new EnginePublishedWorkflow(1, version);
            }
        }

        return new EngineWorkflowHolder(new EngineWorkflowSnapshot(
            WorkflowParser.Parse(json), new EnginePublishedWorkflow(1, version), routeMap, null, publishedMap));
    }

    private static int CountLines(string text, string value) =>
        text.Split('\n').Count(l => l.Contains(value, StringComparison.Ordinal));

    private string ReadLog()
    {
        var files = Directory.GetFiles(_logDir, "nova-ivr-engine-*.log");
        if (files.Length == 0) return "";
        using var s = new FileStream(files.OrderBy(f => f).Last(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    // --- config validation ---

    [Fact]
    public void Config_MissingKey_DefaultsTo30()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{\"listenIp\":\"127.0.0.1\",\"sipPort\":5060,\"mediaIp\":\"127.0.0.1\",\"rtpPortStart\":20000,\"rtpPortEnd\":20100,\"allowedPeers\":[\"127.0.0.0/8\"],\"acceptedNumbers\":[\"888\"],\"audioFolder\":\"" + _root.Replace("\\", "\\\\") + "\",\"workflowFile\":\"w.json\",\"logLevel\":\"None\"}");
        var config = EngineConfiguration.Load(path);
        Assert.Equal(30, config.WorkflowReloadSeconds);
        Assert.False(config.HasWorkflowReloadSeconds);
    }

    [Fact]
    public async Task Config_Value0_IsOff()
    {
        var config = new EngineConfiguration { Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root }, WorkflowSource = "Database", WorkflowName = "main", WorkflowReloadSeconds = 0, HasWorkflowReloadSeconds = true };
        var startup = await EngineStartup.CheckAsync(config, new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) });
        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(3601)]
    public async Task Config_InvalidRange_IsStartupError(int value)
    {
        var config = new EngineConfiguration { Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root }, WorkflowSource = "Database", WorkflowName = "main", WorkflowReloadSeconds = value, HasWorkflowReloadSeconds = true };
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var startup = await EngineStartup.CheckAsync(config, store);
        Assert.False(startup.IsValid);
        Assert.Contains(startup.Errors, e => e.Contains("workflowReloadSeconds must be 0 or between 5 and 3600.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(3600)]
    public async Task Config_ValidRange_Accepted(int value)
    {
        var config = new EngineConfiguration { Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root }, WorkflowSource = "Database", WorkflowName = "main", WorkflowReloadSeconds = value, HasWorkflowReloadSeconds = true };
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var startup = await EngineStartup.CheckAsync(config, store);
        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
    }

    [Fact]
    public void Config_FileMode_NonDefault_ShowsUnusedWarning()
    {
        var config = new EngineConfiguration
        {
            Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root },
            WorkflowFile = Path.Combine(_root, "w.json"),
            WorkflowSource = "File",
            WorkflowReloadSeconds = 60,
            HasWorkflowReloadSeconds = true,
        };
        File.WriteAllText(config.WorkflowFile, "{\"schemaVersion\":1,\"name\":\"x\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var startup = EngineStartup.Check(config);
        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.Contains(startup.Warnings, w => w == "setting 'workflowReloadSeconds' is not used by the engine (the workflow decides this)");
    }

    [Fact]
    public void Config_FileMode_Default_NoUnusedWarning()
    {
        var config = new EngineConfiguration
        {
            Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root },
            WorkflowFile = Path.Combine(_root, "w.json"),
            WorkflowSource = "File",
            WorkflowReloadSeconds = 30,
            HasWorkflowReloadSeconds = false,
        };
        File.WriteAllText(config.WorkflowFile, "{\"schemaVersion\":1,\"name\":\"x\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var startup = EngineStartup.Check(config);
        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.DoesNotContain(startup.Warnings, w => w.Contains("workflowReloadSeconds", StringComparison.Ordinal));
    }

    // --- poll once ---

    [Fact]
    public async Task Poll_SameVersion_NoFullLoad()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);
        await reloader.PollOnceAsync();
        Assert.Equal(0, store.GetPublishedByNameCalls);
    }

    [Fact]
    public async Task Poll_ChangedVersion_LoadsValidatesSwapsAndLogs()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        // switch to v2
        store.Published = MakePublished(V1Json.Replace("\"main\"", "\"main\""), 2);
        await reloader.PollOnceAsync();

        Assert.Equal(1, store.GetPublishedByNameCalls);
        Assert.Equal(2, holder.Current.Published!.VersionNumber);
        var text = ReadLog();
        Assert.Contains("workflow 'main' switched from version 1 to version 2.", text);
    }

    [Fact]
    public async Task Poll_IdenticalRoutesAndVersions_LogsNothingRepeatedly()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("2000", "main"), Ep("1000", "main") },
        };
        var holder = MakeHolder(V1Json, 1, ("1000", "main"), ("2000", "main"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        for (var i = 0; i < 4; i++)
        {
            await reloader.PollOnceAsync();
        }

        Assert.Equal(0, store.GetPublishedByNameCalls);
        var text = ReadLog();
        Assert.DoesNotContain("switched from version", text);
        Assert.DoesNotContain("entry points reloaded", text);
    }

    [Fact]
    public async Task Poll_StartupSnapshot_DoesNotLogEntryPointsReloaded()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main") },
        };
        // EngineRuntime starts with a snapshot that has no routes; the initial LoadAsync fills them.
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(
            WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        var loaded = await reloader.LoadAsync();
        Assert.NotNull(loaded);
        holder.Swap(loaded!);
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.DoesNotContain("entry points reloaded", text);
        Assert.Single(holder.Current.Routes);
    }

    [Fact]
    public async Task Poll_RouteEnabled_LogsEntryPointsReloadedOnce()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main", enabled: false) },
        };
        var holder = MakeHolder(V1Json, 1);
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        Assert.Equal(0, CountLines(ReadLog(), "entry points reloaded"));

        store.EntryPoints = new[] { Ep("1000", "main") };
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.Equal(1, CountLines(text, "entry points reloaded"));
        Assert.Contains("entry points reloaded (1 enabled routes).", text);
        Assert.Equal("main", holder.Current.Routes["1000"]);
    }

    [Fact]
    public async Task Poll_RouteDisabled_LogsEntryPointsReloadedOnce()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main") },
        };
        var holder = MakeHolder(V1Json, 1, ("1000", "main"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        Assert.Equal(0, CountLines(ReadLog(), "entry points reloaded"));

        store.EntryPoints = new[] { Ep("1000", "main", enabled: false) };
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.Equal(1, CountLines(text, "entry points reloaded"));
        Assert.Contains("entry points reloaded (0 enabled routes).", text);
        Assert.Empty(holder.Current.Routes);
        Assert.DoesNotContain("switched from version", text);
    }

    [Fact]
    public async Task Poll_RouteRemoved_LogsEntryPointsReloadedOnce()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main") },
        };
        var holder = MakeHolder(V1Json, 1, ("1000", "main"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        store.EntryPoints = Array.Empty<EntryPoint>();
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.Equal(1, CountLines(text, "entry points reloaded"));
        Assert.Contains("entry points reloaded (0 enabled routes).", text);
        Assert.Empty(holder.Current.Routes);
    }

    [Fact]
    public async Task Poll_RouteAdded_LogsEntryPointsReloadedOnceWithoutNumbers()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main") },
        };
        var holder = MakeHolder(V1Json, 1, ("1000", "main"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        store.EntryPoints = new[] { Ep("1000", "main"), Ep("2000", "main") };
        await reloader.PollOnceAsync();

        var text = ReadLog();
        var lines = text.Split('\n').Where(l => l.Contains("entry points reloaded", StringComparison.Ordinal)).ToList();
        Assert.Single(lines);
        Assert.Contains("entry points reloaded (2 enabled routes).", lines[0]);
        Assert.DoesNotContain("1000", lines[0]);
        Assert.DoesNotContain("2000", lines[0]);
        Assert.Equal(2, holder.Current.Routes.Count);
    }

    [Fact]
    public async Task Poll_VersionChangeOnly_DoesNotLogEntryPointsReloaded()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "main") },
        };
        var holder = MakeHolder(V1Json, 1, ("1000", "main"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        store.Published = MakePublished(V1Json, 2);
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.Equal(1, CountLines(text, "workflow 'main' switched from version 1 to version 2."));
        Assert.DoesNotContain("entry points reloaded", text);
        Assert.Equal(2, holder.Current.Published!.VersionNumber);
    }

    [Fact]
    public async Task Poll_RoutedWorkflowChangedVersion_LogsThatWorkflowSwitchOnly()
    {
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = MakePublished(V1Json, 1),
            EntryPoints = new[] { Ep("1000", "sales") },
        };
        store.PublishedByNameMap["sales"] = MakePublished(NamedJson("sales"), 1);
        var holder = MakeHolder(V1Json, 1, ("1000", "sales"));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        Assert.DoesNotContain("switched from version", ReadLog());

        store.PublishedByNameMap["sales"] = MakePublished(NamedJson("sales"), 2);
        await reloader.PollOnceAsync();

        var text = ReadLog();
        Assert.Equal(1, CountLines(text, "workflow 'sales' switched from version 1 to version 2."));
        Assert.DoesNotContain("entry points reloaded", text);
        Assert.Equal(2, holder.Current.PublishedByName["sales"].VersionNumber);
    }

    [Fact]
    public async Task Poll_InvalidVersion_KeepsActiveAndLogsOnce()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        // invalid: bad json
        store.Published = MakePublished("{not json", 2);
        await reloader.PollOnceAsync();
        Assert.Equal(1, holder.Current.Published!.VersionNumber);
        var text1 = ReadLog();
        var errLines1 = text1.Split('\n').Count(l => l.Contains("version 2 is invalid", StringComparison.Ordinal));
        Assert.Equal(1, errLines1);

        // same version again: no new line
        await reloader.PollOnceAsync();
        var text2 = ReadLog();
        var errLines2 = text2.Split('\n').Count(l => l.Contains("version 2 is invalid", StringComparison.Ordinal));
        Assert.Equal(1, errLines2);

        // later valid version activates
        store.Published = MakePublished(V1Json, 3);
        await reloader.PollOnceAsync();
        Assert.Equal(3, holder.Current.Published!.VersionNumber);
    }

    [Fact]
    public async Task Poll_InvalidMissingPrompt_KeepsActive()
    {
        // workflow referencing missing prompt
        const string json = "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"p\",\"steps\":[{\"id\":\"p\",\"type\":\"PlayAudio\",\"settings\":{\"audio\":\"nope.wav\"},\"next\":{\"success\":\"end\"}},{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        store.Published = MakePublished(json, 2);
        await reloader.PollOnceAsync();
        Assert.Equal(1, holder.Current.Published!.VersionNumber);
        var text = ReadLog();
        Assert.Contains("version 2 is invalid", text);
    }

    [Fact]
    public async Task Poll_DatabaseFailure_LogsOnceAndRecovers()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1), ThrowOnAccess = new IvrStoreException("The IVR database on server 'srv1', database 'NovaIvr' could not be reached or a command failed. SQL error 4060: boom", sqlErrorNumber: 4060, sqlErrorText: "boom") };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        await reloader.PollOnceAsync();
        var text1 = ReadLog();
        var failLines = text1.Split('\n').Count(l => l.Contains("database failed", StringComparison.Ordinal));
        Assert.Equal(1, failLines);
        Assert.Contains("SQL error 4060", text1);
        Assert.Contains("boom", text1);
        Assert.DoesNotContain("secret-pw", text1);

        // recover
        store.ThrowOnAccess = null;
        await reloader.PollOnceAsync();
        var text2 = ReadLog();
        var recoveryLines = text2.Split('\n').Count(l => l.Contains("database recovered", StringComparison.Ordinal));
        Assert.Equal(1, recoveryLines);
    }

    [Fact]
    public async Task Poll_NoPublishedVersion_KeepsActiveAndWarnsOnce()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = null };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        await reloader.PollOnceAsync();
        var text = ReadLog();
        var warnLines = text.Split('\n').Count(l => l.Contains("has no published version", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, warnLines);
        Assert.Equal(1, holder.Current.Published!.VersionNumber);
    }

    [Fact]
    public async Task Poll_MissingWorkflow_KeepsActiveAndWarnsOnce()
    {
        var store = new FakeWorkflowStore { Exists = false, SchemaOk = true, Published = null };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, log, TimeProvider.System, 30);

        await reloader.PollOnceAsync();
        await reloader.PollOnceAsync();
        var text = ReadLog();
        var warnLines = text.Split('\n').Count(l => l.Contains("has no published version", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, warnLines);
        Assert.Equal(1, holder.Current.Published!.VersionNumber);
    }

    [Fact]
    public async Task ReloadLoop_StopsOnCancellation()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        var reloader = new EngineWorkflowReloader("main", DbConfig(), store, holder, null, TimeProvider.System, 1);
        using var cts = new CancellationTokenSource();
        var task = reloader.RunAsync(cts.Token);
        cts.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(task.IsCompleted);
    }

    // --- test 3: real interpreter version retention ---
    [Fact]
    public async Task HotReload_RunningCallKeepsOldVersion_NewCallUsesNewVersion()
    {
        var store = new FakeCallStore();
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(
            WorkflowParser.Parse("{\"schemaVersion\":1,\"name\":\"v1\",\"startStepId\":\"play\",\"steps\":[{\"id\":\"play\",\"type\":\"PlayAudio\",\"settings\":{\"audio\":\"a.wav\"},\"next\":{\"success\":\"end\"}},{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}"),
            new EnginePublishedWorkflow(7, 1)));

        var handler = new EngineCallHandler(holder, new EngineCallSettings(), store, store);

        var media = new FakeCallMedia();
        media.Player.BlockUntilCancelled = true;
        var context = new FakeCallContext { Media = media, CallerId = "5551", CalledNumber = "1000" };

        using var cts = new CancellationTokenSource();
        var handling = handler.HandleAsync(context, cts.Token);
        await media.Player.Started.WaitAsync(TimeSpan.FromSeconds(5));

        // swap while call A is running; must return immediately
        var v2wf = WorkflowParser.Parse("{\"schemaVersion\":1,\"name\":\"v2\",\"startStepId\":\"play2\",\"steps\":[{\"id\":\"play2\",\"type\":\"PlayAudio\",\"settings\":{\"audio\":\"b.wav\"},\"next\":{\"success\":\"end2\"}},{\"id\":\"end2\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        holder.Swap(new EngineWorkflowSnapshot(v2wf, new EnginePublishedWorkflow(7, 2)));

        cts.Cancel();
        await handling.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(store.Finished);
        Assert.Equal(7, store.Finished!.WorkflowId);
        Assert.Equal(1, store.Finished.WorkflowVersion);
        Assert.Contains(store.Finished.Events, e => e.StepId == "play");

        // call B uses v2
        var store2 = new FakeCallStore();
        // reuse same store? Need separate to inspect; but handler uses store captured at construction. Create new handler with same holder (now v2) and new store.
        var handler2 = new EngineCallHandler(holder, new EngineCallSettings(), store2, store2);
        await handler2.HandleAsync(new FakeCallContext(), CancellationToken.None);
        Assert.NotNull(store2.Finished);
        Assert.Equal(2, store2.Finished!.WorkflowVersion);
        Assert.Contains(store2.Finished.Events, e => e.StepId == "play2");
    }
}
