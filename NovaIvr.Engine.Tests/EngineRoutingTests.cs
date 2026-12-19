using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineRoutingTests
{
    private static WorkflowDefinition Wf(string name, string stepId) =>
        WorkflowParser.Parse($"{{\"schemaVersion\":1,\"name\":\"{name}\",\"startStepId\":\"{stepId}\",\"steps\":[{{\"id\":\"{stepId}\",\"type\":\"HangUp\",\"settings\":{{}},\"next\":{{}}}}]}}");

    [Fact]
    public async Task Routing_ExactMatch_RunsRoutedWorkflowAndStoresCalledNumberAndVersion()
    {
        var defaultWf = Wf("default", "end");
        var routedWf = Wf("routed", "end");
        var publishedDefault = new EnginePublishedWorkflow(10, 1);
        var publishedRouted = new EnginePublishedWorkflow(20, 2);

        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var workflows = new Dictionary<string, WorkflowDefinition> { ["routed"] = routedWf };
        var published = new Dictionary<string, EnginePublishedWorkflow> { ["routed"] = publishedRouted };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, publishedDefault, routes, workflows, published);

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Default" },
            store,
            store);

        var context = new FakeCallContext { CallerId = "5551", CalledNumber = " 888 " };
        await handler.HandleAsync(context, CancellationToken.None);

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(" 888 ", context.CalledNumber); // normalization happens inside handler, not on context
        Assert.Equal("888", store.CompletedCall!.CalledNumber);
        Assert.Equal(20, store.CompletedCall.WorkflowId);
        Assert.Equal(2, store.CompletedCall.WorkflowVersion);
    }

    [Fact]
    public async Task Routing_TwoNumbers_RunsDifferentWorkflows()
    {
        var defaultWf = Wf("default", "end");
        var wfA = Wf("A", "end");
        var wfB = Wf("B", "end");
        var routes = new Dictionary<string, string> { ["888"] = "A", ["889"] = "B" };
        var workflows = new Dictionary<string, WorkflowDefinition> { ["A"] = wfA, ["B"] = wfB };
        var published = new Dictionary<string, EnginePublishedWorkflow>
        {
            ["A"] = new EnginePublishedWorkflow(100, 10),
            ["B"] = new EnginePublishedWorkflow(200, 20),
        };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes, workflows, published);

        var storeA = new FakeCallStore();
        var handlerA = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings(), storeA, storeA);
        await handlerA.HandleAsync(new FakeCallContext { CalledNumber = "888" }, CancellationToken.None);
        Assert.Equal(100, storeA.CompletedCall!.WorkflowId);
        Assert.Equal(10, storeA.CompletedCall.WorkflowVersion);

        var storeB = new FakeCallStore();
        var handlerB = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings(), storeB, storeB);
        await handlerB.HandleAsync(new FakeCallContext { CalledNumber = "889" }, CancellationToken.None);
        Assert.Equal(200, storeB.CompletedCall!.WorkflowId);
        Assert.Equal(20, storeB.CompletedCall.WorkflowVersion);
    }

    [Fact]
    public async Task Routing_UnknownNumber_DefaultBehavior_RunsDefaultWorkflow()
    {
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes);

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Default" },
            store,
            store);

        await handler.HandleAsync(new FakeCallContext { CalledNumber = "999" }, CancellationToken.None);

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(1, store.CompletedCall!.WorkflowId);
        Assert.Equal(1, store.CompletedCall.WorkflowVersion);
        Assert.Equal("999", store.CompletedCall.CalledNumber);
    }

    [Fact]
    public async Task Routing_UnknownNumber_RejectBehavior_StoresRejectedCallAndDoesNotRunWorkflow()
    {
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes);

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" },
            store,
            store);

        await handler.HandleAsync(new FakeCallContext { CalledNumber = "999" }, CancellationToken.None);

        Assert.Null(store.Started);
        Assert.Null(store.Finished);
        Assert.NotNull(store.Saved);
        Assert.Equal(CallStatus.Rejected, store.Saved!.Status);
        Assert.Equal("The called number is not a configured route.", store.Saved.EndReason);
        Assert.Equal("999", store.Saved.CalledNumber);
        Assert.Empty(store.Saved.Events);
    }

    [Fact]
    public void Routing_RejectsCalledNumber_SipLayer_TrueForUnknownWhenReject()
    {
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes);
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" });

        Assert.True(handler.RejectsCalledNumber(" 999 "));
        Assert.False(handler.RejectsCalledNumber("888"));
    }

    [Fact]
    public void Routing_RejectsCalledNumber_FalseWhenDefaultBehavior()
    {
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes);
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Default" });

        Assert.False(handler.RejectsCalledNumber("999"));
    }

    [Fact]
    public void Routing_RejectsCalledNumber_FalseWhenNoRoutes()
    {
        var defaultWf = Wf("default", "end");
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1));
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" });

        Assert.False(handler.RejectsCalledNumber("999"));
    }

    [Fact]
    public async Task Routing_DisabledEntryPoint_Ignored()
    {
        // Disabled entry points must not be present in the snapshot's route map.
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string>(); // disabled -> not routed
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes);

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings(), store, store);
        await handler.HandleAsync(new FakeCallContext { CalledNumber = "888" }, CancellationToken.None);

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(1, store.CompletedCall!.WorkflowId);
    }

    [Fact]
    public async Task Routing_BrokenEntryPoint_FallsBackToDefaultAndLogsOnce()
    {
        var defaultWf = Wf("default", "end");
        var routes = new Dictionary<string, string> { ["888"] = "missing" };
        var workflows = new Dictionary<string, WorkflowDefinition>(); // no "missing"
        var published = new Dictionary<string, EnginePublishedWorkflow>();
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes, workflows, published);

        var logDir = Path.Combine(Path.GetTempPath(), $"routing-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(logDir);
        using var log = new SipLog(logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var context = new FakeCallContext { CalledNumber = "888", Log = log };

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings { UnknownNumberBehavior = "Default" }, store, store);

        await handler.HandleAsync(context, CancellationToken.None);
        await handler.HandleAsync(new FakeCallContext { CalledNumber = "888", Log = log }, CancellationToken.None);
        log.Dispose();

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(1, store.CompletedCall!.WorkflowId);

        var text = File.ReadAllText(Directory.GetFiles(logDir, "nova-ivr-engine-*.log").OrderBy(f => f).Last());
        var lines = text.Split('\n').Count(l => l.Contains("entry point '888' references workflow 'missing'", StringComparison.Ordinal));
        Assert.Equal(1, lines);
    }

    [Fact]
    public async Task Routing_BrokenEntryPoint_RejectBehavior_NoDefault_Rejects()
    {
        var routes = new Dictionary<string, string> { ["888"] = "missing" };
        var snapshot = new EngineWorkflowSnapshot(Wf("default", "end"), null, routes, new Dictionary<string, WorkflowDefinition>(), new Dictionary<string, EnginePublishedWorkflow>());

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" },
            store,
            store);

        await handler.HandleAsync(new FakeCallContext { CalledNumber = "888" }, CancellationToken.None);

        Assert.NotNull(store.Saved);
        Assert.Equal(CallStatus.Rejected, store.Saved!.Status);
    }

    [Fact]
    public void Routing_BrokenEntryPoint_RejectsCalledNumber_WhenNoDefault()
    {
        var routes = new Dictionary<string, string> { ["888"] = "missing" };
        var snapshot = new EngineWorkflowSnapshot(Wf("default", "end"), null, routes, new Dictionary<string, WorkflowDefinition>(), new Dictionary<string, EnginePublishedWorkflow>());
        var handler = new EngineCallHandler(
            new EngineWorkflowHolder(snapshot),
            new EngineCallSettings { UnknownNumberBehavior = "Reject" });

        Assert.True(handler.RejectsCalledNumber("888"));
    }

    [Fact]
    public async Task Routing_NoRoutes_OldBehaviour()
    {
        var wf = Wf("default", "end");
        var snapshot = new EngineWorkflowSnapshot(wf, new EnginePublishedWorkflow(5, 7));
        var store = new FakeCallStore();
        var handler = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings(), store, store);
        await handler.HandleAsync(new FakeCallContext { CalledNumber = "888" }, CancellationToken.None);
        Assert.NotNull(store.CompletedCall);
        Assert.Equal(5, store.CompletedCall!.WorkflowId);
        Assert.Equal(7, store.CompletedCall.WorkflowVersion);
    }

    [Fact]
    public async Task Routing_Normalization_Whitespace()
    {
        var defaultWf = Wf("default", "end");
        var routedWf = Wf("routed", "end");
        var routes = new Dictionary<string, string> { ["888"] = "routed" };
        var workflows = new Dictionary<string, WorkflowDefinition> { ["routed"] = routedWf };
        var published = new Dictionary<string, EnginePublishedWorkflow> { ["routed"] = new EnginePublishedWorkflow(2, 3) };
        var snapshot = new EngineWorkflowSnapshot(defaultWf, new EnginePublishedWorkflow(1, 1), routes, workflows, published);

        var store = new FakeCallStore();
        var handler = new EngineCallHandler(new EngineWorkflowHolder(snapshot), new EngineCallSettings(), store, store);
        await handler.HandleAsync(new FakeCallContext { CalledNumber = "  888  " }, CancellationToken.None);
        Assert.NotNull(store.CompletedCall);
        Assert.Equal(2, store.CompletedCall!.WorkflowId);
    }

    [Fact]
    public async Task Routing_HotReload_AtomicSwap_RunningCallKeepsOldSnapshot()
    {
        var wfV1 = WorkflowParser.Parse("{\"schemaVersion\":1,\"name\":\"v1\",\"startStepId\":\"play\",\"steps\":[{\"id\":\"play\",\"type\":\"PlayAudio\",\"settings\":{\"audio\":\"greeting.wav\"},\"next\":{\"success\":\"end\"}},{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var wfV2 = WorkflowParser.Parse("{\"schemaVersion\":1,\"name\":\"v2\",\"startStepId\":\"play\",\"steps\":[{\"id\":\"play\",\"type\":\"PlayAudio\",\"settings\":{\"audio\":\"greeting.wav\"},\"next\":{\"success\":\"end\"}},{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}");
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(
            wfV1,
            new EnginePublishedWorkflow(1, 1),
            new Dictionary<string, string> { ["888"] = "v1" },
            new Dictionary<string, WorkflowDefinition> { ["v1"] = wfV1 },
            new Dictionary<string, EnginePublishedWorkflow> { ["v1"] = new EnginePublishedWorkflow(1, 1) }));

        var media = new FakeCallMedia();
        media.Player.BlockUntilCancelled = true;
        var context = new FakeCallContext { Media = media, CalledNumber = "888" };
        var store = new FakeCallStore();
        using var cts = new CancellationTokenSource();
        var handler = new EngineCallHandler(holder, new EngineCallSettings(), store, store);

        var handling = handler.HandleAsync(context, cts.Token);
        await media.Player.Started.WaitAsync(TimeSpan.FromSeconds(5));

        holder.Swap(new EngineWorkflowSnapshot(
            wfV2,
            new EnginePublishedWorkflow(2, 2),
            new Dictionary<string, string> { ["888"] = "v2", ["889"] = "v2" },
            new Dictionary<string, WorkflowDefinition> { ["v2"] = wfV2 },
            new Dictionary<string, EnginePublishedWorkflow> { ["v2"] = new EnginePublishedWorkflow(2, 2) }));

        cts.Cancel();
        await handling.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(store.CompletedCall);
        Assert.Equal(1, store.CompletedCall!.WorkflowId);
        Assert.Equal(1, store.CompletedCall.WorkflowVersion);

        var store2 = new FakeCallStore();
        var handler2 = new EngineCallHandler(holder, new EngineCallSettings(), store2, store2);
        await handler2.HandleAsync(new FakeCallContext { CalledNumber = "889" }, CancellationToken.None);
        Assert.NotNull(store2.CompletedCall);
        Assert.Equal(2, store2.CompletedCall!.WorkflowId);
    }

    [Theory]
    [InlineData("Foo")]
    public async Task Routing_Settings_InvalidUnknownNumberBehavior_StartupError(string value)
    {
        var root = Path.GetTempPath();
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = root },
            WorkflowSource = "Database",
            WorkflowName = "main",
            UnknownNumberBehavior = value,
        };
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = new PublishedWorkflow(1, 1, 1, "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}", DateTime.UtcNow, null, null),
        };
        var startup = await EngineStartup.CheckAsync(config, store);
        Assert.False(startup.IsValid);
        Assert.Contains(startup.Errors, e => e.Contains("unknownNumberBehavior must be 'Default' or 'Reject'.", StringComparison.Ordinal));
    }

    [Fact]
    public void Routing_Settings_DefaultWhenKeyMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "settings.json");
        File.WriteAllText(path, "{\"listenIp\":\"127.0.0.1\",\"sipPort\":5060,\"mediaIp\":\"127.0.0.1\",\"rtpPortStart\":20000,\"rtpPortEnd\":20100,\"allowedPeers\":[\"127.0.0.0/8\"],\"acceptedNumbers\":[\"888\"],\"audioFolder\":\"" + root.Replace("\\", "\\\\") + "\",\"workflowFile\":\"w.json\",\"logLevel\":\"None\"}");
        var config = EngineConfiguration.Load(path);
        Assert.Equal("Default", config.UnknownNumberBehavior);
    }

    [Fact]
    public async Task Routing_Startup_WarnsOnBrokenRoute()
    {
        var root = Path.GetTempPath();
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = root },
            WorkflowSource = "Database",
            WorkflowName = "main",
            UnknownNumberBehavior = "Default",
        };
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = new PublishedWorkflow(1, 1, 1, "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}", DateTime.UtcNow, null, null),
            EntryPoints = new List<EntryPoint> { new EntryPoint("888", 999, "missing", true) },
            ExistsByNameMap = { ["missing"] = false },
        };
        var startup = await EngineStartup.CheckAsync(config, store);
        Assert.True(startup.IsValid, string.Join(" | ", startup.Errors));
        Assert.Contains(startup.Warnings, w => w.Contains("Entry point '888' references workflow 'missing'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Routing_Startup_FailsOnlyNoUsableRouteAndReject()
    {
        var root = Path.GetTempPath();
        var config = new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = root },
            WorkflowSource = "Database",
            WorkflowName = "missing-default",
            UnknownNumberBehavior = "Reject",
        };
        var store = new FakeWorkflowStore
        {
            Exists = false,
            SchemaOk = true,
            Published = null,
            EntryPoints = new List<EntryPoint>(),
        };
        var startup = await EngineStartup.CheckAsync(config, store);
        Assert.False(startup.IsValid);
    }

    [Fact]
    public async Task Routing_FailedReload_KeepsOldMap()
    {
        var wfV1 = Wf("v1", "end");
        var store = new FakeWorkflowStore
        {
            Exists = true,
            SchemaOk = true,
            Published = new PublishedWorkflow(1, 1, 1, "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}", DateTime.UtcNow, null, null),
            EntryPoints = new List<EntryPoint>
            {
                new EntryPoint("888", 1, "v1", true),
            },
        };
        // make default published invalid json so reload fails
        store.Published = new PublishedWorkflow(1, 1, 2, "{bad", DateTime.UtcNow, null, null);

        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(
            wfV1,
            new EnginePublishedWorkflow(1, 1),
            new Dictionary<string, string> { ["888"] = "v1" },
            new Dictionary<string, WorkflowDefinition> { ["v1"] = wfV1 },
            new Dictionary<string, EnginePublishedWorkflow> { ["v1"] = new EnginePublishedWorkflow(1, 1) }));

        using var log = new SipLog(Path.GetTempPath(), "None");
        var reloader = new EngineWorkflowReloader("main", new EngineConfiguration
        {
            Sip = new SipTestSettings { AudioFolder = Path.GetTempPath() },
            WorkflowSource = "Database",
            WorkflowName = "main",
            WorkflowReloadSeconds = 30,
        }, store, holder, log, TimeProvider.System, 30);

        var oldRoutes = holder.Current.Routes.ToDictionary(k => k.Key, v => v.Value);
        await reloader.PollOnceAsync();
        Assert.Equal(oldRoutes, holder.Current.Routes);
    }
}
