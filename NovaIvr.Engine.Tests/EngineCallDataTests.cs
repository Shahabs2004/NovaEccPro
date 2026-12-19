using System.Diagnostics;
using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineCallDataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-calldata-{Guid.NewGuid():N}");

    public EngineCallDataTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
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

    private static WorkflowDefinition SaveWorkflow()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "save",
              "startStepId": "set",
              "steps": [
                { "id": "set", "type": "SetVariable", "settings": { "name": "Kept", "value": "yes", "type": "text" }, "next": { "success": "set2" } },
                { "id": "set2", "type": "SetVariable", "settings": { "name": "NotKept", "value": "no", "type": "text" }, "next": { "success": "save" } },
                { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "Kept" ] }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        return WorkflowParser.Parse(json);
    }

    private static WorkflowDefinition RecordWorkflow()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "record-save",
              "startStepId": "record",
              "steps": [
                { "id": "record", "type": "RecordVoice",
                  "settings": { "prompt": "problem.wav", "maxSeconds": 1, "minSeconds": 1, "silenceTimeoutSeconds": 1, "maxAttempts": 1, "endKey": "#" },
                  "next": { "success": "save", "silent": "end", "error": "end" } },
                { "id": "save", "type": "SaveCallData", "settings": { "variables": [ "RecordingPath" ] }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        return WorkflowParser.Parse(json);
    }

    private static WorkflowDefinition PlayThenEndWorkflow()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "play-end",
              "startStepId": "play",
              "steps": [
                { "id": "play", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "end" } },
                { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
              ]
            }
            """;
        return WorkflowParser.Parse(json);
    }

    private static WorkflowDefinition MissingNextWorkflow()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "missing-next",
              "startStepId": "first",
              "steps": [
                { "id": "first", "type": "SetVariable", "settings": { "name": "A", "value": "1", "type": "text" }, "next": { "success": "missing-step" } }
              ]
            }
            """;
        return WorkflowParser.Parse(json);
    }

    private static string ReadSingleLog(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-engine-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task CallData_1_AnsweredCall_StartsAndFinishesCallRow()
    {
        var store = new FakeCallStore();
        var context = new FakeCallContext { CallerId = "5551", CalledNumber = "1000" };
        var handler = new EngineCallHandler(
            SaveWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(context, CancellationToken.None);

        Assert.Equal(new[] { "start", "finish" }, store.Order.ToArray());
        Assert.NotNull(store.Started);
        Assert.NotNull(store.Finished);
        var call = store.Finished!;
        Assert.NotEqual(Guid.Empty, call.Id);
        Assert.Equal("fake-call-id-abc@test", call.SipCallId);
        Assert.Equal("5551", call.CallerNumber);
        Assert.Equal("1000", call.CalledNumber);
        Assert.NotEqual(default, call.StartUtc);
        Assert.Equal(call.StartUtc, call.AnswerUtc);
        Assert.NotNull(call.EndUtc);
        Assert.True(call.DurationSeconds >= 0);
        Assert.Equal(CallStatus.Completed, call.Status);
        Assert.Equal("The workflow completed.", call.EndReason);
        Assert.Equal(7, call.WorkflowId);
        Assert.Equal(3, call.WorkflowVersion);
        Assert.NotEmpty(call.Events);
    }

    [Fact]
    public async Task CallData_2_OnlySaveCallDataVariablesAreStored()
    {
        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            SaveWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(new FakeCallContext(), CancellationToken.None);

        Assert.NotNull(store.Finished);
        var variable = Assert.Single(store.Finished!.Variables);
        Assert.Equal("Kept", variable.Name);
        Assert.Equal("yes", variable.Value);
        Assert.Equal("text", variable.Type);
        Assert.DoesNotContain(store.Finished.Variables, v => v.Name == "NotKept");
        Assert.Contains(store.Finished.Events, e => e.StepId == "save" && e.StepType == "SaveCallData" && e.Outcome == "success");
        Assert.Contains(store.Finished.Events, e => e.StepId == "end" && e.StepType == "HangUp");
    }

    [Fact]
    public async Task CallData_3_RecordingPath_IsStoredRelativeToRecordingsFolder()
    {
        var recordingsFolder = Path.Combine(_root, "Recordings");
        var store = new FakeCallStore();
        var context = new FakeCallContext { CallerId = "5551", CalledNumber = "1000" };
        var handler = new EngineCallHandler(
            RecordWorkflow(),
            new EngineCallSettings
            {
                RecordingsFolder = recordingsFolder,
                RecordStartBeep = false,
                MinFreeDiskMegabytes = 0,
                RecordSilenceThresholdDb = -45,
                RecordInitialSilenceTimeoutSeconds = 10,
            },
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(context, CancellationToken.None);

        var files = Directory.GetFiles(recordingsFolder, "*.wav", SearchOption.AllDirectories);
        var file = Assert.Single(files);
        var expected = Path.GetRelativePath(Path.GetFullPath(recordingsFolder), Path.GetFullPath(file));

        Assert.NotNull(store.Finished);
        var variable = Assert.Single(store.Finished!.Variables);
        Assert.Equal("RecordingPath", variable.Name);
        Assert.False(Path.IsPathRooted(variable.Value));
        Assert.Equal(expected, variable.Value, ignoreCase: true);
        Assert.DoesNotContain(Path.GetFullPath(recordingsFolder), variable.Value, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("attempt-1.wav", variable.Value, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CallData_4_RecordingPathOutsideFolder_IsNotStored()
    {
        var outsidePath = Path.Combine(_root, "outside", "attempt-1.wav");
        var channel = new ScriptedChannel { RecordingPath = outsidePath };

        var result = await new WorkflowInterpreter().RunAsync(RecordWorkflow(), channel);
        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
        Assert.Equal(outsidePath, result.CallData["RecordingPath"].AsText());

        var store = new FakeCallStore();
        var log = new SipLog(null, "None");
        var recorder = new EngineCallRecorder(
            store, channel.CallId, channel.CallerId, channel.CalledNumber, log, new EnginePublishedWorkflow(7, 3));
        recorder.Start();
        await recorder.FinishAsync(result, DateTime.UtcNow);

        Assert.NotNull(store.Finished);
        Assert.DoesNotContain(store.Finished!.Variables, v => v.Name == "RecordingPath");
        Assert.DoesNotContain(store.Finished.Variables, v => v.Value.Contains("outside", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CallStatus.Completed, store.Finished.Status);
    }

    [Fact]
    public async Task CallData_5_CallerHungUp_StoresStatusAndEvents()
    {
        var media = new FakeCallMedia();
        media.Player.BlockUntilCancelled = true;
        var context = new FakeCallContext { Media = media };
        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            PlayThenEndWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        using var cts = new CancellationTokenSource();
        var handling = handler.HandleAsync(context, cts.Token);
        await media.Player.Started.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await handling.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(store.Finished);
        Assert.Equal(CallStatus.CallerHungUp, store.Finished!.Status);
        Assert.Equal("The caller hung up.", store.Finished.EndReason);
        Assert.Contains(store.Finished.Events, e => e.StepId == "play" && e.Outcome == "hungUp");
    }

    [Fact]
    public async Task CallData_6_FailedRun_StoresFailedStatusAndReason()
    {
        var store = new FakeCallStore();
        var handler = new EngineCallHandler(
            MissingNextWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(new FakeCallContext(), CancellationToken.None);

        Assert.NotNull(store.Finished);
        Assert.Equal(CallStatus.Failed, store.Finished!.Status);
        Assert.Contains("does not exist", store.Finished.EndReason);
        Assert.Contains(store.Finished.Events, e => e.StepId == "first" && e.Outcome == "success");
    }

    [Fact]
    public async Task CallData_7_StartWriteFails_FinishUsesSaveCall_AndCallCompletes()
    {
        var store = new FakeCallStore
        {
            StartFailure = new IvrStoreException(
                "The IVR database on server 'srv1', database 'NovaIvr' could not be reached or a command failed. SQL error 4060: start failed"),
        };
        var handler = new EngineCallHandler(
            SaveWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(new FakeCallContext(), CancellationToken.None);

        Assert.Equal(1, store.StartCalls);
        Assert.Equal(0, store.FinishCalls);
        Assert.Equal(1, store.SaveCalls);
        Assert.NotNull(store.Saved);
        Assert.Equal(CallStatus.Completed, store.Saved!.Status);
        Assert.Equal("Kept", Assert.Single(store.Saved.Variables).Name);
    }

    [Fact]
    public async Task CallData_8_DbFailureDuringCall_DoesNotBreakCall_LogsOneLineWithoutNumbers()
    {
        var logDirectory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(logDirectory);
        var failure = new IvrStoreException(
            "The IVR database on server 'srv1', database 'NovaIvr' could not be reached or a command failed. SQL error 4060: test failure");
        var store = new FakeCallStore { StartFailure = failure, SaveFailure = failure };
        using var log = new SipLog(
            logDirectory,
            "Information",
            new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var context = new FakeCallContext { CallerId = "5551", CalledNumber = "1000", Log = log };
        var handler = new EngineCallHandler(
            SaveWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        await handler.HandleAsync(context, CancellationToken.None);
        log.Dispose();

        var text = ReadSingleLog(logDirectory);
        Assert.Contains("workflow finished: status Completed", text);
        var errorLines = text.Split('\n').Where(line => line.Contains("call data was not saved", StringComparison.Ordinal)).ToList();
        var errorLine = Assert.Single(errorLines);
        Assert.Contains("SQL error 4060", errorLine);
        Assert.Contains("srv1", errorLine);
        Assert.Contains("NovaIvr", errorLine);
        Assert.DoesNotContain("5551", errorLine);
        Assert.DoesNotContain("1000", errorLine);
        Assert.Null(store.Finished);
        Assert.Null(store.Saved);
    }

    [Fact]
    public async Task CallData_9_DbWriteHangs_IsBoundedByShortTimeout()
    {
        var store = new FakeCallStore
        {
            StartDelay = TimeSpan.FromSeconds(30),
            SaveDelay = TimeSpan.FromSeconds(30),
        };
        var handler = new EngineCallHandler(
            SaveWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        var stopwatch = Stopwatch.StartNew();
        await handler.HandleAsync(new FakeCallContext(), CancellationToken.None);
        stopwatch.Stop();

        Assert.Equal(1, store.StartCalls);
        Assert.Equal(1, store.SaveCalls);
        Assert.Equal(0, store.FinishCalls);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"The handler took {stopwatch.Elapsed}, longer than the short write timeouts.");
    }

    [Fact]
    public async Task CallData_10_HangingStartWrite_DoesNotDelayFirstPrompt_AndFinishStillStoresCall()
    {
        var store = new FakeCallStore { StartDelay = TimeSpan.FromSeconds(20) };
        var media = new FakeCallMedia();
        var context = new FakeCallContext { Media = media };
        var handler = new EngineCallHandler(
            PlayThenEndWorkflow(),
            new EngineCallSettings(),
            store,
            store,
            new EnginePublishedWorkflow(7, 3));

        var stopwatch = Stopwatch.StartNew();
        var handling = handler.HandleAsync(context, CancellationToken.None);

        await media.Player.Started.WaitAsync(TimeSpan.FromSeconds(1));
        var promptElapsed = stopwatch.Elapsed;
        Assert.True(
            promptElapsed < TimeSpan.FromSeconds(1),
            $"The first prompt started after {promptElapsed}, so the start write delayed it.");
        Assert.Contains("greeting.wav", media.Player.PlayedPrompts);

        await handling.WaitAsync(TimeSpan.FromSeconds(8));
        stopwatch.Stop();

        Assert.Equal(1, store.StartCalls);
        Assert.Equal(1, store.SaveCalls);
        Assert.Equal(0, store.FinishCalls);
        Assert.NotNull(store.Saved);
        Assert.Equal(CallStatus.Completed, store.Saved!.Status);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(8),
            $"The handler took {stopwatch.Elapsed}.");
    }

    /// <summary>A test channel that returns one fixed recording path, for the outside-folder case.</summary>
    private sealed class ScriptedChannel : ICallChannel
    {
        public string CallId => "fake-call-id-abc@test";

        public string? CallerId => "5551";

        public string? CalledNumber => "1000";

        public string? RecordingPath { get; set; }

        public Task PlayAsync(string audioName, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<DigitsResult> CollectDigitsAsync(DigitsRequest request, CancellationToken cancellationToken)
            => Task.FromResult(DigitsResult.TimedOut());

        public Task<RecordResult> RecordAsync(RecordRequest request, CancellationToken cancellationToken)
            => Task.FromResult(RecordResult.Recorded(RecordingPath ?? "", 1.0));

        public Task<bool> IsBlacklistedAsync(string? callerId, CancellationToken cancellationToken)
            => Task.FromResult(false);
    }
}
