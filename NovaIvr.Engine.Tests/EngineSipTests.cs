using System.Net;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Telephony.Tests;
using NovaIvr.Workflow;
using SIPSorcery.SIP;
using Xunit.Abstractions;

namespace NovaIvr.Engine.Tests;

public sealed class EngineSipTests : IDisposable
{
    private static readonly string[] SamplePrompts =
    {
        "greeting.wav", "Code.wav", "CodeRetry.wav", "problem.wav", "problemRetry.wav", "goodbye.wav",
    };

    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _audio = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-engine-sip-{Guid.NewGuid():N}");
    private readonly string _recordingsFolder;

    public EngineSipTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
        _recordingsFolder = Path.Combine(_root, "Recordings");
        foreach (var name in SamplePrompts)
        {
            _audio.WritePrompt(name, 0.5);
        }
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

    private string CreateLogDirectory()
    {
        var directory = Path.Combine(_root, "logs");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static WorkflowDefinition SampleWorkflow()
        => WorkflowParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sample-workflow.json")));

    private SipTestServer CreateServer(WorkflowDefinition workflow, bool logKeyValues = false, string? logDirectory = null)
        => CreateServer(
            new EngineCallHandler(workflow, new EngineCallSettings
            {
                LogKeyValues = logKeyValues,
                RecordStartBeep = false,
                RecordInitialSilenceTimeoutSeconds = 10,
                RecordSilenceThresholdDb = -45,
                RecordingsFolder = _recordingsFolder,
                MinFreeDiskMegabytes = 0,
            }),
            logKeyValues,
            logDirectory);

    private SipTestServer CreateServer(ICallHandler handler, bool logKeyValues = false, string? logDirectory = null)
    {
        const int rangeLength = 12;
        var rtpStart = TestSipCaller.FreeRtpRange(IPAddress.Loopback, rangeLength);
        var settings = new SipTestSettings
        {
            ListenIp = "127.0.0.1",
            SipPort = TestSipCaller.FreeUdpPort(IPAddress.Loopback),
            MediaIp = "127.0.0.1",
            RtpPortStart = rtpStart,
            RtpPortEnd = rtpStart + rangeLength - 1,
            AllowedPeers = new List<string> { "127.0.0.0/8" },
            AcceptedNumbers = new List<string> { "888" },
            MediaMode = "Silence",
            AudioFolder = _audio.Path,
            DemoPrompt = "greeting.wav",
            RecordingsFolder = _recordingsFolder,
            RecordStartBeep = false,
            RecordMinSeconds = 0.5,
            RecordMaxSeconds = 10,
            MinFreeDiskMegabytes = 0,
            HangUpAfterGoodbye = true,
            HangUpDelayMilliseconds = 0,
            MaxPromptSeconds = 120,
            MaxCallSeconds = 60,
            MaxConcurrentCalls = 4,
            LogKeyValues = logKeyValues,
            LogLevel = logDirectory == null ? "None" : "Information",
        };
        settings.Validate();

        var displayOptions = new SipLogOptions
        {
            FilePrefix = "nova-ivr-engine-",
            StopMessage = "Stopping the engine.",
            LogDemoPrompt = false,
        };
        var server = new SipTestServer(settings, logDirectory, displayOptions);
        server.CallHandler = handler;
        server.Start();
        return server;
    }

    private static string ReadLog(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-engine-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static List<string> RecordingFiles(string folder, string pattern)
        => Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).ToList()
            : new List<string>();

    private static async Task PressCodeAsync(TestSipCaller caller, string digits, char endKey = '#')
    {
        foreach (var digit in digits)
        {
            await caller.SendKeyAsync(digit);
        }

        await caller.SendKeyAsync(endKey);
    }

    [Fact]
    public async Task E1_SampleFullPath_TypedAheadCodeAndRecording_EndsWithBye()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1'); // during the greeting prompt: barge-in menu selection

        await Task.Delay(180);
        // Type the whole code while the Code.wav prompt is still playing.
        await PressCodeAsync(caller, "1856");

        await Task.Delay(950);
        await TestVoice.SendSpeechAsync(caller, 70);
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up after the workflow.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("Workflow", call.MediaMode);
        Assert.Equal("the IVR flow finished", call.EndReason);
        var log = ReadLog(logDirectory);
        Assert.Contains("digits '1856'", log);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Single(RecordingFiles(_recordingsFolder, "*.wav"));
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E2_Key2_PlaysGoodbyeAndHangsUpWithoutRecording()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('2');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Equal("the IVR flow finished", server.Calls[0].EndReason);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.wav"));
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E3_MenuTimeout_PlaysGoodbyeAndHangsUp()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 30000), "The engine did not hang up after the menu timeout.");

        var log = ReadLog(logDirectory);
        Assert.Equal(2, log.Split('\n').Count(line => line.Contains("ended: outcome NoInput", StringComparison.Ordinal)));
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.wav"));
    }

    [Fact]
    public async Task E4_WrongCodeThenRetry_RetryPromptKeyIsFirstDigit()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');

        await Task.Delay(180);
        await PressCodeAsync(caller, "12"); // too short -> invalid on attempt 1

        await Task.Delay(220);
        // The first key arrives during the CodeRetry.wav prompt and counts as the first digit.
        await PressCodeAsync(caller, "1856");

        await Task.Delay(950);
        await TestVoice.SendSpeechAsync(caller, 70);
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("prompt='CodeRetry.wav'", log);
        Assert.Contains("digits '1856'", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Single(RecordingFiles(_recordingsFolder, "*.wav"));
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    private static string PlayAudioThenMenuWorkflow() => """
        {
          "schemaVersion": 1,
          "name": "playaudio-menu",
          "startStepId": "announce",
          "steps": [
            { "id": "announce", "type": "PlayAudio", "settings": { "audio": "greeting.wav" }, "next": { "success": "menu" } },
            { "id": "menu", "type": "Menu",
              "settings": { "prompt": "greeting.wav", "keys": [ "1", "2" ], "timeoutSeconds": 5, "maxAttempts": 1 },
              "next": { "1": "goodbye", "2": "goodbye", "timeout": "end", "invalid": "end" } },
            { "id": "goodbye", "type": "PlayAudio", "settings": { "audio": "goodbye.wav" }, "next": { "success": "end" } },
            { "id": "end", "type": "HangUp", "settings": {}, "next": {} }
          ]
        }
        """;

    [Fact]
    public async Task E5_KeysDuringPlayAudio_AreDiscardedCountedAndHiddenWhenLogKeyValuesIsFalse()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse(PlayAudioThenMenuWorkflow());
        using var server = CreateServer(workflow, logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(100);
        await caller.SendKeyAsync('9');
        await caller.SendKeyAsync('8');

        await Task.Delay(250);
        await caller.SendKeyAsync('1');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 15000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("2 key(s) pressed during the prompt 'greeting.wav' were discarded", log);
        Assert.Contains("Total ignored keys so far: 2.", log);
        Assert.DoesNotContain("Keys: 98", log);
        Assert.Contains("workflow finished: status Completed", log);
    }

    [Fact]
    public async Task E6_KeysDuringPlayAudio_ValuesAreLoggedWhenLogKeyValuesIsTrue()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse(PlayAudioThenMenuWorkflow());
        using var server = CreateServer(workflow, logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(100);
        await caller.SendKeyAsync('9');
        await caller.SendKeyAsync('8');

        await Task.Delay(250);
        await caller.SendKeyAsync('1');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 15000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("2 key(s) pressed during the prompt 'greeting.wav' were discarded", log);
        Assert.Contains("Keys: 98.", log);
    }

    [Fact]
    public async Task E7_HangUpDuringGreeting_EndsCleanlyWithoutBye()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(200);
        await caller.HangUpAsync();

        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 10000), "The call did not finish.");
        await Task.Delay(300);

        var call = server.Calls[0];
        Assert.Contains("caller hung up", call.EndReason);
        Assert.Equal(0, caller.ByeCount);
        var log = ReadLog(logDirectory);
        Assert.Contains("workflow finished: status CallerHungUp", log);
        Assert.DoesNotContain("prompt 'goodbye.wav': outcome", log);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E8_HangUpDuringCodeEntry_EndsCleanlyWithoutBye()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');
        await Task.Delay(200);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('8');
        await caller.HangUpAsync();

        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 10000), "The call did not finish.");
        await Task.Delay(300);

        var call = server.Calls[0];
        Assert.Contains("caller hung up", call.EndReason);
        Assert.Equal(0, caller.ByeCount);
        var log = ReadLog(logDirectory);
        Assert.Contains("workflow finished: status CallerHungUp", log);
        Assert.DoesNotContain("prompt 'goodbye.wav': outcome", log);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E9_HangUpDuringRecording_LeavesNoPartFile()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');
        await Task.Delay(180);
        await PressCodeAsync(caller, "1856");
        await Task.Delay(950);
        await TestVoice.SendSpeechAsync(caller, 40); // 0.8 s, below the 1 s minimum
        await caller.HangUpAsync();

        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 10000), "The call did not finish.");
        await Task.Delay(500);

        var call = server.Calls[0];
        Assert.Contains("caller hung up", call.EndReason);
        Assert.Equal(0, caller.ByeCount);
        var log = ReadLog(logDirectory);
        Assert.Contains("workflow finished: status CallerHungUp", log);
        Assert.DoesNotContain("prompt 'goodbye.wav': outcome", log);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E10_TwoSimultaneousCalls_AreIndependent()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var callerA = new TestSipCaller(server.LocalEndPoint);
        using var callerB = new TestSipCaller(server.LocalEndPoint);

        var responseA = await callerA.InviteAsync();
        var responseB = await callerB.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, responseA.Status);
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, responseB.Status);

        // Call B takes key 2 and ends while call A stays in the menu.
        await Task.Delay(150);
        await callerB.SendKeyAsync('2');
        Assert.True(await TestVoice.WaitUntilAsync(() => callerB.ByeCount >= 1, 15000), "Call B did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "Call B did not finish.");
        Assert.True(server.ActiveCallCount >= 1, "Call A should still be active.");

        // Call A takes key 1, enters a code and records while call B is gone.
        await callerA.SendKeyAsync('1');
        await Task.Delay(180);
        await PressCodeAsync(callerA, "1856");
        await Task.Delay(950);
        await TestVoice.SendSpeechAsync(callerA, 70);
        await callerA.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => callerA.ByeCount >= 1, 20000), "Call A did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 2, 5000), "Call A did not finish.");
        Assert.Equal(2, server.Calls.Count);
        Assert.All(server.Calls, call => Assert.Equal("the IVR flow finished", call.EndReason));
        Assert.Single(RecordingFiles(_recordingsFolder, "*.wav"));
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task E11_MenuHashKey_IsAccepted()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "hash-menu", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu",
                "settings": { "prompt": "greeting.wav", "keys": [ "#" ], "timeoutSeconds": 1, "maxAttempts": 1 },
                "next": { "#": "goodbye", "timeout": "end", "invalid": "end" } },
              { "id": "goodbye", "type": "PlayAudio", "settings": { "audio": "goodbye.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        using var server = CreateServer(workflow, logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        await Task.Delay(150);
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 10000), "The engine did not hang up.");
        var log = ReadLog(logDirectory);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
    }

    [Fact]
    public async Task E12_MenuStarKey_IsAccepted()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "star-menu", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu",
                "settings": { "prompt": "greeting.wav", "keys": [ "*" ], "timeoutSeconds": 1, "maxAttempts": 1 },
                "next": { "*": "goodbye", "timeout": "end", "invalid": "end" } },
              { "id": "goodbye", "type": "PlayAudio", "settings": { "audio": "goodbye.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        using var server = CreateServer(workflow, logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        await Task.Delay(150);
        await caller.SendKeyAsync('*');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 10000), "The engine did not hang up.");
        var log = ReadLog(logDirectory);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
    }

    [Fact]
    public async Task E13_MenuWithEmptyEndKey_AcceptsADigit()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "empty-end-key-menu", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu",
                "settings": { "prompt": "greeting.wav", "keys": [ "1" ], "timeoutSeconds": 2, "maxAttempts": 1 },
                "next": { "1": "goodbye", "timeout": "end", "invalid": "end" } },
              { "id": "goodbye", "type": "PlayAudio", "settings": { "audio": "goodbye.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        using var server = CreateServer(workflow, logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        await Task.Delay(150);
        await caller.SendKeyAsync('1');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 10000), "The engine did not hang up.");
        var log = ReadLog(logDirectory);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
    }

    [Fact]
    public async Task E14_CollectDigitsStarEndKey_IsAcceptedAlthoughAllowedDigitsIsDigitsOnly()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "star-end-key", "startStepId": "collect", "steps": [
              { "id": "collect", "type": "CollectDigits",
                "settings": { "prompt": "Code.wav", "minDigits": 1, "maxDigits": 4, "endKey": "*", "timeoutSeconds": 2, "maxAttempts": 1, "output": "Code" },
                "next": { "success": "goodbye", "timeout": "end", "invalid": "end" } },
              { "id": "goodbye", "type": "PlayAudio", "settings": { "audio": "goodbye.wav" }, "next": { "success": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        using var server = CreateServer(workflow, logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        await Task.Delay(150);
        await PressCodeAsync(caller, "123", '*');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 10000), "The engine did not hang up.");
        var log = ReadLog(logDirectory);
        Assert.Contains("digits '123'", log);
        Assert.Contains("prompt 'goodbye.wav': outcome Completed", log);
    }

    [Fact]
    public async Task A1_FixedLengthCode_TypedWithoutEndKey_CompletesImmediately()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1'); // menu selection during greeting

        await Task.Delay(180);
        foreach (var c in "1856") await caller.SendKeyAsync(c); // no end key

        await Task.Delay(1500); // grace period
        await TestVoice.SendSpeechAsync(caller, 70);
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up after the workflow.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("digits '1856'", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Single(RecordingFiles(_recordingsFolder, "*.wav"));
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task A2_FixedLengthCode_TrailingEndKey_DoesNotEndRecordingEarly()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1'); // menu selection during greeting

        await Task.Delay(180);
        foreach (var c in "1856") await caller.SendKeyAsync(c); // fixed length completes, grace starts

        await Task.Delay(300);
        await caller.SendKeyAsync('#'); // trailing end key inside the grace period

        await Task.Delay(1500);
        await TestVoice.SendSpeechAsync(caller, 150); // about 3 seconds of speech, no end key

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 30000), "The engine did not hang up after the workflow.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("digits '1856'", log);
        Assert.Contains("terminating key '#'", log);
        Assert.Contains("workflow finished: status Completed", log);
        Assert.Contains("endReason EndedBySilence", log);
        Assert.DoesNotContain("endReason EndedByKey", log);

        var wavFiles = RecordingFiles(_recordingsFolder, "*.wav");
        Assert.Single(wavFiles);
        Assert.True(new FileInfo(wavFiles[0]).Length > 20000,
            $"Recording is too short: {new FileInfo(wavFiles[0]).Length} bytes.");
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task A3_ShortCodeWithEndKey_IsInvalidAndPlaysRetryPrompt()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');

        await Task.Delay(180);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#'); // too short -> invalid

        await Task.Delay(300);
        var log = ReadLog(logDirectory);
        Assert.Contains("prompt='CodeRetry.wav'", log);

        // finish the call cleanly
        await caller.HangUpAsync();
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 10000), "The call did not finish.");
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task A4_HangUpDuringGracePeriod_EndsCleanly()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');

        await Task.Delay(180);
        foreach (var c in "1856") await caller.SendKeyAsync(c); // triggers grace period
        await Task.Delay(100);
        await caller.HangUpAsync();

        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 10000), "The call did not finish.");
        await Task.Delay(300);
        var call = server.Calls[0];
        Assert.Contains("caller hung up", call.EndReason);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task B1_TwoRecordVoiceSteps_ProduceTwoDistinctFiles()
    {
        var logDirectory = CreateLogDirectory();
        var workflow = WorkflowParser.Parse("""
            { "schemaVersion": 1, "name": "two-record", "startStepId": "menu", "steps": [
              { "id": "menu", "type": "Menu",
                "settings": { "prompt": "greeting.wav", "keys": [ "1" ], "timeoutSeconds": 2, "maxAttempts": 1 },
                "next": { "1": "rec1", "timeout": "end", "invalid": "end" } },
              { "id": "rec1", "type": "RecordVoice",
                "settings": { "prompt": "problem.wav", "maxSeconds": 10, "minSeconds": 1, "silenceTimeoutSeconds": 2, "maxAttempts": 1, "endKey": "#" },
                "next": { "success": "rec2", "silent": "rec2", "error": "rec2" } },
              { "id": "rec2", "type": "RecordVoice",
                "settings": { "prompt": "problem.wav", "maxSeconds": 10, "minSeconds": 1, "silenceTimeoutSeconds": 2, "maxAttempts": 1, "endKey": "#" },
                "next": { "success": "end", "silent": "end", "error": "end" } },
              { "id": "end", "type": "HangUp", "settings": {}, "next": {} } ] }
            """);
        using var server = CreateServer(workflow, logKeyValues: false, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');
        await Task.Delay(180);
        await TestVoice.SendSpeechAsync(caller, 70);
        await caller.SendKeyAsync('#');
        await Task.Delay(950);
        await TestVoice.SendSpeechAsync(caller, 70);
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var files = RecordingFiles(_recordingsFolder, "*.wav");
        Assert.Equal(2, files.Count);
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    [Fact]
    public async Task B2_SilentFirstAttemptThenGoodRetry_ReferencesRightFile()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(SampleWorkflow(), logKeyValues: true, logDirectory: logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(150);
        await caller.SendKeyAsync('1');
        await Task.Delay(180);
        await PressCodeAsync(caller, "1856");
        await Task.Delay(12000); // first attempt ends by initial silence (silent)
        await Task.Delay(300);
        await TestVoice.SendSpeechAsync(caller, 70); // good retry
        await caller.SendKeyAsync('#');

        Assert.True(await TestVoice.WaitUntilAsync(() => caller.ByeCount >= 1, 20000), "The engine did not hang up.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The call did not finish.");

        var log = ReadLog(logDirectory);
        Assert.Contains("attempt-2.wav", log);
        var goodRecordingFiles = RecordingFiles(_recordingsFolder, "attempt-2.wav");
        Assert.Single(goodRecordingFiles);
        Assert.True(File.Exists(goodRecordingFiles[0]), $"Recording file does not exist: {goodRecordingFiles[0]}");
        Assert.Empty(RecordingFiles(_recordingsFolder, "*.part"));
    }

    private sealed class FailFirstHandler : ICallHandler
    {
        private int _calls;

        public async Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                await Task.Delay(300, cancellationToken);
                throw new InvalidOperationException("deliberate handler failure");
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    [Fact]
    public async Task E15_FailingHandler_EndsCallWithByeAndServerKeepsRunning()
    {
        var logDirectory = CreateLogDirectory();
        using var server = CreateServer(new FailFirstHandler(), logKeyValues: false, logDirectory: logDirectory);
        using var first = new TestSipCaller(server.LocalEndPoint);
        using var second = new TestSipCaller(server.LocalEndPoint);

        var firstResponse = await first.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, firstResponse.Status);
        await Task.Delay(100);
        await first.SendKeyAsync('9');

        Assert.True(await TestVoice.WaitUntilAsync(() => first.ByeCount >= 1, 10000), "The failing call did not get a BYE.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 1, 5000), "The failing call did not finish.");
        Assert.Equal("the call handler failed", server.Calls[0].EndReason);
        Assert.Equal(0, server.ActiveCallCount);

        var log = ReadLog(logDirectory);
        var failureLine = log.Split('\n').Single(line => line.Contains("the call handler failed:", StringComparison.Ordinal));
        Assert.Contains("InvalidOperationException", failureLine);
        Assert.Contains("deliberate handler failure", failureLine);
        Assert.DoesNotContain("Keys:", failureLine);
        Assert.DoesNotContain("received key '9'", log);
        Assert.Contains("received a key event. Total key events so far: 1.", log);

        // The server still answers the next call normally.
        var secondResponse = await second.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, secondResponse.Status);
        Assert.True(await TestVoice.WaitUntilAsync(() => second.ByeCount >= 1, 10000), "The second call did not get a BYE.");
        Assert.True(await TestVoice.WaitUntilAsync(() => server.Calls.Count == 2, 5000), "The second call did not finish.");
        Assert.Equal("the IVR flow finished", server.Calls[1].EndReason);
    }
}
