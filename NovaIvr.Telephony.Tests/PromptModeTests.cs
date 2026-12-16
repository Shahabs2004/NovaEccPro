using System.Net;
using NovaIvr.Telephony;
using SIPSorcery.SIP;
using Xunit.Abstractions;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// Media mode Prompt through a real loopback call. Simulated: a SIPSorcery caller on this machine,
/// not CUCM.
/// </summary>
public sealed class PromptModeTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _folder = new();

    public PromptModeTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _folder.Dispose();

    private SipTestServer CreateServer(string mediaMode, string demoPrompt, string? logDirectory = null, int maxCallSeconds = 20, string logLevel = "None")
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
            MediaMode = mediaMode,
            AudioFolder = _folder.Path,
            DemoPrompt = demoPrompt,
            MaxPromptSeconds = 120,
            LogKeyValues = true,
            ToneOnMilliseconds = 200,
            ToneOffMilliseconds = 100,
            MaxCallSeconds = maxCallSeconds,
            MaxConcurrentCalls = 4,
            LogLevel = logLevel,
        };
        settings.Validate();

        var server = new SipTestServer(settings, logDirectory);
        server.Start();
        return server;
    }

    private void WriteGreeting(double seconds)
        => _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, seconds, 440), 8000, 1));

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }

    private static int IndexOf(byte[] bytes, string text)
    {
        for (var i = 0; i + text.Length <= bytes.Length; i++)
        {
            var found = true;
            for (var j = 0; j < text.Length; j++)
            {
                if (bytes[i + j] != text[j])
                {
                    found = false;
                    break;
                }
            }

            if (found)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"'{text}' is not in the file.");
    }

    private static string ReadLog(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-siptest-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task PromptModePlaysTheDemoPromptOnceAndThenSendsSilence()
    {
        WriteGreeting(1.0);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(
            await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 80),
            "The caller did not receive the prompt and the silence after it.");

        var packets = caller.ReceivedPackets;
        Assert.True(packets[0].Marker, "The first packet of the prompt has no marker bit.");
        Assert.All(packets.Skip(1), packet => Assert.False(packet.Marker));

        // The prompt has audio. After it, every frame is G.711 digital silence: 0xFF for PCMU.
        Assert.Contains(packets.Take(55), packet => packet.FirstPayloadByte != 0xFF);
        Assert.All(packets.Skip(60), packet => Assert.Equal(0xFF, packet.FirstPayloadByte));
        Assert.All(packets, packet => Assert.Equal(0, packet.PayloadType));

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Prompt", call.MediaMode);
        Assert.Equal("greeting.wav", call.PromptFile);
        Assert.Equal("Completed", call.PromptOutcome);
        Assert.InRange(call.PromptFramesSent, 48, 52);
    }

    [Fact]
    public async Task AMissingDemoPromptLogsAnErrorAndTheCallContinuesWithSilence()
    {
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateServer("Prompt", "missing.wav", logDirectory, logLevel: "Information");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 20), "No silence frames arrived.");
        Assert.All(caller.ReceivedPackets, packet => Assert.Equal(0xFF, packet.FirstPayloadByte));

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Failed", call.PromptOutcome);
        Assert.Equal(0, call.PromptFramesSent);
        Assert.Contains("missing.wav", call.PromptReason);
        Assert.Contains("caller hung up", call.EndReason);

        var log = ReadLog(logDirectory);
        Assert.Contains("missing.wav", log);
    }

    [Fact]
    public async Task AnInvalidDemoPromptLogsAnErrorAndTheCallContinuesWithSilence()
    {
        _folder.WriteWave("broken.wav", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateServer("Prompt", "broken.wav", logDirectory, logLevel: "Information");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 20), "No silence frames arrived.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Failed", call.PromptOutcome);
        Assert.Contains("broken.wav", call.PromptReason);

        var log = ReadLog(logDirectory);
        Assert.Contains("broken.wav", log);
    }

    [Fact]
    public async Task AKeyDuringTheDemoPromptDoesNotStopItBecauseInterruptOnKeyIsFalse()
    {
        WriteGreeting(1.5);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(200);
        await caller.SendKeyAsync('5');
        await caller.SendKeyAsync('7');

        // 1.5 s is 75 frames. The prompt is complete when the silence after it starts.
        Assert.True(
            await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 85),
            "The prompt did not play to the end after the keys.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Completed", call.PromptOutcome);
        Assert.InRange(call.PromptFramesSent, 73, 77);
        Assert.Equal(2, call.KeyEventsReceived);
    }

    [Fact]
    public async Task TheCallerHangsUpDuringThePromptAndTheCallEndsCleanly()
    {
        WriteGreeting(3.0);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(400);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("CallEnded", call.PromptOutcome);
        Assert.Contains("caller hung up", call.EndReason);
        Assert.InRange(call.PromptFramesSent, 1, 60);
        Assert.Equal(0, server.ActiveCallCount);
    }

    [Fact]
    public async Task AHoldReInvitePausesThePromptAndResumeContinuesIt()
    {
        WriteGreeting(2.0);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 10), "The prompt did not start.");

        var beforeHold = caller.ReceivedPackets.Count;
        var hold = await caller.ReInviteAsync("a=sendonly");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, hold.Status);

        await Task.Delay(300);
        var whileHeld = caller.ReceivedPackets.Count;

        _output.WriteLine($"packets before hold={beforeHold}, during hold={whileHeld - beforeHold}");

        Assert.InRange(whileHeld - beforeHold, 0, 3);

        var resume = await caller.ReInviteAsync("a=sendrecv");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, resume.Status);
        // 2 s is 100 frames. Wait for the whole prompt plus the silence after it.
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 105), "The prompt did not resume and finish.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Completed", call.PromptOutcome);
        Assert.InRange(call.PromptFramesSent, 98, 104);
    }

    [Fact]
    public async Task AFileDeletedDuringThePlaybackDoesNotDisturbTheCall()
    {
        var path = _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 2.0, 440), 8000, 1));
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 10), "The prompt did not start.");

        File.Delete(path);

        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 100), "The playback stopped after the file was deleted.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal("Completed", call.PromptOutcome);
        Assert.InRange(call.PromptFramesSent, 97, 103);
    }

    [Fact]
    public async Task AFileReplacedDuringThePlaybackDoesNotDisturbTheCall()
    {
        var path = _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 2.0, 440), 8000, 1));
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 10), "The prompt did not start.");

        _folder.WriteWave("greeting.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 0.2, 300), 8000, 1));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 100), "The playback stopped after the file was replaced.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        Assert.InRange(server.Calls[0].PromptFramesSent, 97, 103);
    }

    [Fact]
    public async Task APcmaCallReceivesThePromptAsALaw()
    {
        WriteGreeting(1.0);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(codecs: new[] { "PCMA" }, telephoneEventPayloadType: 96);

        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 60), "The caller received no A-law audio.");

        var promptPackets = caller.ReceivedPackets.Take(50).ToList();
        Assert.All(promptPackets, packet => Assert.Equal(8, packet.PayloadType));

        // A-law silence is 0xD5, mu-law silence is 0xFF. The silence after the prompt proves the A-law encoder ran.
        Assert.Contains(caller.ReceivedPackets.Skip(55), packet => packet.FirstPayloadByte == 0xD5);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");
        Assert.Equal("PCMA", server.Calls[0].Codec);
    }

    [Fact]
    public async Task ADemoFileWithABrokenChunkDoesNotEndTheCall()
    {
        // An unknown chunk that claims more bytes than the file has. It must be refused as a prompt
        // error, never as a crash, so the answered call goes on with silence.
        var wav = TestWav.Build16Bit(
            TestWav.Sine(8000, 1, 0.3, 440), 8000, 1, chunks: new[] { ("JUNK", new byte[4]) });
        var junk = IndexOf(wav, "JUNK");
        BitConverter.GetBytes(0x7FFFFFF0).CopyTo(wav, junk + 4);
        _folder.WriteWave("broken-chunk.wav", wav);

        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateServer("Prompt", "broken-chunk.wav", logDirectory, logLevel: "Information");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(
            await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 20),
            "The call sent no silence, so the broken demo file ended it.");
        Assert.All(caller.ReceivedPackets, packet => Assert.Equal(0xFF, packet.FirstPayloadByte));

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE, so the program lost the call.");

        var call = server.Calls[0];
        Assert.Equal("Failed", call.PromptOutcome);
        Assert.Contains("broken-chunk.wav", call.PromptReason);
        Assert.Contains("caller hung up", call.EndReason);
        Assert.Contains("broken-chunk.wav", ReadLog(logDirectory));
    }

    [Fact]
    public async Task AnInviteThatStartsOnHoldPlaysNoPromptUntilResume()
    {
        WriteGreeting(1.0);
        using var server = CreateServer("Prompt", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync(direction: "a=sendonly");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        await Task.Delay(500);
        Assert.Empty(caller.ReceivedPackets);

        var resume = await caller.ReInviteAsync("a=sendrecv");
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, resume.Status);

        Assert.True(
            await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 20),
            "The prompt did not start after the resume re-INVITE.");
        Assert.True(caller.ReceivedPackets[0].Marker, "The first frame after resume has no marker bit.");

        // The whole 1 s prompt is 50 frames. Wait for it and the silence after it.
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 60), "The prompt did not finish.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");
        Assert.InRange(server.Calls[0].PromptFramesSent, 45, 55);
    }

    [Fact]
    public async Task SilenceModeSendsNoPrompt()
    {
        WriteGreeting(1.0);
        using var server = CreateServer("Silence", "greeting.wav");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 30), "No silence frames arrived.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not end after BYE.");

        var call = server.Calls[0];
        Assert.Equal(0, call.PromptFramesSent);
        Assert.Equal("", call.PromptFile);
        Assert.All(caller.ReceivedPackets, packet => Assert.Equal(0xFF, packet.FirstPayloadByte));
    }
}
