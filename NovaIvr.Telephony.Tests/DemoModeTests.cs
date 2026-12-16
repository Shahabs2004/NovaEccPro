using System.Net;
using NovaIvr.Telephony;
using SIPSorcery.SIP;
using Xunit.Abstractions;

namespace NovaIvr.Telephony.Tests;

public sealed class DemoModeTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _folder = new();

    public DemoModeTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _folder.Dispose();

    private string? _logDirectory;

    private SipTestServer CreateServer(
        int maxCallSeconds = 30,
        string logLevel = "None",
        int hangUpDelayMilliseconds = 0,
        string demoPrompt = "greeting.wav",
        int collectRetries = 2,
        bool withLogDirectory = false,
        int recordInitialSilenceSeconds = 1)
    {
        SampleAudio.EnsureFiles(_folder.Path);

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
            MediaMode = "Demo",
            AudioFolder = _folder.Path,
            DemoPrompt = demoPrompt,
            CollectPrompt = "code.wav",
            CollectRetryPrompt = "problem.wav",
            GoodbyePrompt = "goodbye.wav",
            CollectMinDigits = 1,
            CollectMaxDigits = 10,
            CollectEndKey = "#",
            CollectFirstDigitTimeoutSeconds = 10,
            CollectInterDigitTimeoutSeconds = 5,
            CollectRetries = collectRetries,
            RecordPrompt = "problem.wav",
            RecordRetryPrompt = "problem.wav",
            RecordingsFolder = Path.Combine(_folder.Path, "Recordings"),
            RecordMaxSeconds = 10,
            RecordMinSeconds = 0.5,
            RecordSilenceTimeoutSeconds = 3,
            RecordInitialSilenceTimeoutSeconds = recordInitialSilenceSeconds,
            RecordRetries = 0,
            RecordStartBeep = false,
            MinFreeDiskMegabytes = 0,
            HangUpAfterGoodbye = true,
            HangUpDelayMilliseconds = hangUpDelayMilliseconds,
            MaxPromptSeconds = 120,
            MaxCallSeconds = maxCallSeconds,
            MaxConcurrentCalls = 4,
            LogKeyValues = true,
            LogLevel = logLevel,
        };
        settings.Validate();

        if (withLogDirectory)
        {
            _logDirectory = Path.Combine(_folder.Path, "logs");
            Directory.CreateDirectory(_logDirectory);
        }

        var server = new SipTestServer(settings, _logDirectory);
        server.Start();
        return server;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 25000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    private static string ReadLog(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-siptest-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task SendSpeechAsync(TestSipCaller caller, int packets)
    {
        var remote = caller.ServerMediaEndPoint!;
        var socket = caller.RtpSocket;
        ushort seq = 2000;
        uint ts = 2000;
        for (var i = 0; i < packets; i++)
        {
            var payload = new byte[160];
            for (var j = 0; j < 160; j++)
            {
                payload[j] = ToneAudio.LinearToMuLaw((short)(Math.Sin(2 * Math.PI * 440 * (i * 160 + j) / 8000.0) * 8000));
            }

            var packet = new byte[12 + payload.Length];
            packet[0] = 0x80;
            packet[1] = 0;
            packet[2] = (byte)(seq >> 8);
            packet[3] = (byte)seq;
            packet[4] = (byte)(ts >> 24);
            packet[5] = (byte)(ts >> 16);
            packet[6] = (byte)(ts >> 8);
            packet[7] = (byte)ts;
            packet[8] = 0x11;
            packet[9] = 0x22;
            packet[10] = 0x33;
            packet[11] = 0x44;
            Array.Copy(payload, 0, packet, 12, payload.Length);
            await socket.SendAsync(packet, packet.Length, remote);
            seq++;
            ts += 160;
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task D1HappyPathCompletesAndHangsUp()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0, withLogDirectory: true, logLevel: "Information", recordInitialSilenceSeconds: 10);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        // Let the greeting play, then send the branch code.
        await Task.Delay(3200);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#');

        // Feed speech while the recording is active.
                _ = Task.Run(async () =>
        {
            await Task.Delay(7000);
            var remote = caller.ServerMediaEndPoint!;
            var socket = caller.RtpSocket;
            ushort seq = 5000;
            uint ts = 5000;
            for (var i = 0; i < 300; i++)
            {
                var payload = new byte[160];
                for (var j = 0; j < 160; j++)
                {
                    payload[j] = ToneAudio.LinearToMuLaw((short)(Math.Sin(2 * Math.PI * 440 * (i * 160 + j) / 8000.0) * 8000));
                }

                var packet = new byte[12 + payload.Length];
                packet[0] = 0x80;
                packet[1] = 0;
                packet[2] = (byte)(seq >> 8);
                packet[3] = (byte)seq;
                packet[4] = (byte)(ts >> 24);
                packet[5] = (byte)(ts >> 16);
                packet[6] = (byte)(ts >> 8);
                packet[7] = (byte)ts;
                packet[8] = 0x11;
                packet[9] = 0x22;
                packet[10] = 0x33;
                packet[11] = 0x44;
                Array.Copy(payload, 0, packet, 12, payload.Length);
                try { await socket.SendAsync(packet, packet.Length, remote); } catch { }
                seq++;
                ts += 160;
                await Task.Delay(20);
            }
        });

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not hang up after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        _output.WriteLine("COLLECT=" + call.CollectOutcome + " RECORD=" + call.RecordOutcome + " DEMO=" + call.DemoOutcome);
        if (_logDirectory != null)
        {
            try { _output.WriteLine(ReadLog(_logDirectory)); } catch (Exception ex) { _output.WriteLine("LOG ERR: " + ex.Message); }
        }
        Assert.Equal("Demo", call.MediaMode);
        Assert.Equal("Completed", call.PromptOutcome);
        Assert.Equal("Success", call.CollectOutcome);
        Assert.Equal("12", call.CollectDigits);
        Assert.Equal("Success", call.RecordOutcome);
        Assert.Equal("goodbye.wav", call.GoodbyePromptFile);
        Assert.Equal("Completed", call.GoodbyePromptOutcome);
        Assert.Equal("Completed", call.DemoOutcome);
        Assert.Equal("the IVR flow finished", call.EndReason);
    }

    [Fact]
    public async Task D2DigitsDuringGreetingAreDiscarded()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(200);
        await caller.SendKeyAsync('9');
        await caller.SendKeyAsync('8');

        await Task.Delay(3200);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#');

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not hang up after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("Success", call.CollectOutcome);
        Assert.Equal("12", call.CollectDigits);
        Assert.Equal(2, call.CollectIgnoredKeyCount);
        Assert.True(call.KeyEventsReceived >= 4);
    }

    [Fact]
    public async Task D3CollectRetryLimitReachedSkipsRecording()
    {
        using var server = CreateServer(collectRetries: 0, hangUpDelayMilliseconds: 0);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not hang up after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("RetryLimitReached", call.CollectOutcome);
        Assert.Equal("", call.RecordOutcome);
        Assert.Equal("NoBranchCode", call.DemoOutcome);
        Assert.Equal("Completed", call.GoodbyePromptOutcome);
        Assert.Equal("the IVR flow finished", call.EndReason);
    }

    [Fact]
    public async Task D4HangUpDuringGreetingStopsTheFlow()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(400);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");
        await Task.Delay(300);

        var call = server.Calls[0];
        Assert.Equal("CallerHungUp", call.DemoOutcome);
        Assert.Equal("", call.CollectOutcome);
        Assert.Equal("", call.RecordOutcome);
        Assert.Equal(0, caller.ByeCount);
        Assert.Contains("caller hung up", call.EndReason);

        if (_logDirectory != null)
        {
            var log = ReadLog(_logDirectory);
            Assert.DoesNotContain("goodbye prompt start", log);
        }
    }

    [Fact]
    public async Task D5HangUpDuringCollectStopsRecording()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(3500);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("CallEnded", call.CollectOutcome);
        Assert.Equal("", call.RecordOutcome);
        Assert.Equal("CallerHungUp", call.DemoOutcome);
        Assert.Contains("caller hung up", call.EndReason);
    }

    [Fact]
    public async Task D6HangUpDuringRecordingKeepsNoPartFile()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0, recordInitialSilenceSeconds: 10);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(3200);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#');

        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            var remote = caller.ServerMediaEndPoint!;
            var socket = caller.RtpSocket;
            ushort seq = 7000;
            uint ts = 7000;
            for (var i = 0; i < 100; i++)
            {
                var payload = new byte[160];
                for (var j = 0; j < 160; j++)
                {
                    payload[j] = ToneAudio.LinearToMuLaw((short)(Math.Sin(2 * Math.PI * 440 * (i * 160 + j) / 8000.0) * 8000));
                }

                var packet = new byte[12 + payload.Length];
                packet[0] = 0x80;
                packet[1] = 0;
                packet[2] = (byte)(seq >> 8);
                packet[3] = (byte)seq;
                packet[4] = (byte)(ts >> 24);
                packet[5] = (byte)(ts >> 16);
                packet[6] = (byte)(ts >> 8);
                packet[7] = (byte)ts;
                packet[8] = 0x11;
                packet[9] = 0x22;
                packet[10] = 0x33;
                packet[11] = 0x44;
                Array.Copy(payload, 0, packet, 12, payload.Length);
                await socket.SendAsync(packet, packet.Length, remote);
                seq++;
                ts += 160;
                await Task.Delay(20);
            }
        });

        await Task.Delay(9000);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");
        await Task.Delay(500);

        var call = server.Calls[0];
        Assert.Equal("CallEnded", call.RecordOutcome);
        Assert.Equal("CallerHungUp", call.DemoOutcome);
        Assert.DoesNotContain("goodbye prompt start", ReadLogIfAny());
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder.Path, "Recordings"), "*.part", SearchOption.AllDirectories));
    }

    private string ReadLogIfAny()
    {
        if (_logDirectory == null) return "";
        try { return ReadLog(_logDirectory); } catch { return ""; }
    }

    [Fact]
    public async Task D7RecordingRetryLimitReachedStillPlaysGoodbyeAndHangsUp()
    {
        using var server = CreateServer(hangUpDelayMilliseconds: 0);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(3200);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#');

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not hang up after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("RetryLimitReached", call.RecordOutcome);
        Assert.Equal("RecordingFailed", call.DemoOutcome);
        Assert.Equal("Completed", call.GoodbyePromptOutcome);
        Assert.Equal("the IVR flow finished", call.EndReason);
    }

    [Fact]
    public async Task D8MissingGreetingContinuesTheFlow()
    {
        using var server = CreateServer(demoPrompt: "missing.wav", hangUpDelayMilliseconds: 0, withLogDirectory: true, logLevel: "Information");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(500);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('#');

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not hang up after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        var call = server.Calls[0];
        Assert.Equal("Failed", call.PromptOutcome);
        Assert.Equal("Success", call.CollectOutcome);
        Assert.Equal("Completed", call.GoodbyePromptOutcome);
        Assert.Contains("missing.wav", ReadLog(_logDirectory!));
    }

    [Fact]
    public void D9DemoModeIsAcceptedAndUnknownIsRejected()
    {
        var settings = new SipTestSettings { MediaMode = "Demo" };
        settings.Validate();
        Assert.True(settings.DemoMedia);

        var bad = new SipTestSettings { MediaMode = "Music" };
        var error = Assert.Throws<SipTestConfigurationException>(bad.Validate);
        Assert.Contains("mediaMode", error.Message);
    }
}
