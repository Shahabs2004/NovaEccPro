using System.Net;
using NovaIvr.Telephony;
using SIPSorcery.SIP;
using Xunit.Abstractions;

namespace NovaIvr.Telephony.Tests;

public sealed class CollectModeTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _folder = new();

    public CollectModeTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _folder.Dispose();

    private SipTestServer CreateServer(int maxCallSeconds = 30, string logLevel = "None")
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
            MediaMode = "Collect",
            AudioFolder = _folder.Path,
            CollectPrompt = "code.wav",
            CollectRetryPrompt = "problem.wav",
            GoodbyePrompt = "goodbye.wav",
            CollectMinDigits = 1,
            CollectMaxDigits = 10,
            CollectEndKey = "#",
            CollectFirstDigitTimeoutSeconds = 10,
            CollectInterDigitTimeoutSeconds = 5,
            CollectRetries = 2,
            MaxPromptSeconds = 120,
            LogKeyValues = true,
            ToneOnMilliseconds = 200,
            ToneOffMilliseconds = 100,
            MaxCallSeconds = maxCallSeconds,
            MaxConcurrentCalls = 4,
            LogLevel = logLevel,
        };
        settings.Validate();
        var server = new SipTestServer(settings, null);
        server.Start();
        return server;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    [Fact]
    public async Task CollectModeCollectsDigitsAndPlaysGoodbye()
    {
        // ensure placeholders exist
        SampleAudio.EnsureFiles(_folder.Path);

        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        // wait for code.wav playback to start (2 beeps ~3s) then send keys
        await Task.Delay(500);
        await caller.SendKeyAsync('1');
        await caller.SendKeyAsync('2');
        await caller.SendKeyAsync('3');
        await caller.SendKeyAsync('4');
        await caller.SendKeyAsync('5');
        await caller.SendKeyAsync('#');

        // hang up after goodbye
        await Task.Delay(4000);
        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1));

        var call = server.Calls[0];
        Assert.Equal("Collect", call.MediaMode);
        Assert.Equal("Success", call.CollectOutcome);
        Assert.Equal("12345", call.CollectDigits);
        Assert.Equal('#', call.CollectTerminatingKey);
        Assert.Equal(1, call.CollectAttemptsUsed);
    }

    [Fact]
    public async Task CollectModeMissingPromptIsSkippedAndCallContinues()
    {
        SampleAudio.EnsureFiles(_folder.Path);
        // make code.wav invalid
        File.Delete(Path.Combine(_folder.Path, "code.wav"));
        File.WriteAllText(Path.Combine(_folder.Path, "code.wav"), "not a wav");

        using var server = CreateServer(logLevel: "Information");
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        // should still send silence frames
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 20), "No frames arrived.");

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1));
        var call = server.Calls[0];
        Assert.Contains("caller hung up", call.EndReason);
    }

    [Fact]
    public async Task HangUpDuringCollectWaitShowsCallEndedInSummary()
    {
        SampleAudio.EnsureFiles(_folder.Path);

        using var server = CreateServer();
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        // Let code.wav finish, then hang up during the first-digit wait.
        await Task.Delay(3500);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1));
        var call = server.Calls[0];
        Assert.Equal("CallEnded", call.CollectOutcome);
        Assert.Equal(1, call.CollectAttemptsUsed);
    }
}
