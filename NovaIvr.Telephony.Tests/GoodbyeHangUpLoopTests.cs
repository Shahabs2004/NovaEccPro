using System.Globalization;
using System.Net;
using NovaIvr.Telephony;
using SIPSorcery.SIP;
using Xunit.Abstractions;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// The end of a Record or Collect call through a real loopback call: the BYE after the goodbye
/// prompt, the delay before it, and the log lines. Simulated: a SIPSorcery caller on this machine,
/// not CUCM.
/// </summary>
public sealed class GoodbyeHangUpLoopTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _folder = new();

    public GoodbyeHangUpLoopTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _folder.Dispose();

    private SipTestServer CreateRecordServer(
        string logDirectory,
        bool hangUpAfterGoodbye = true,
        int hangUpDelay = 1500,
        double goodbyeSeconds = 0.3,
        int initialSilenceSeconds = 1)
    {
        SampleAudio.EnsureFiles(_folder.Path);
        _folder.WriteWave("goodbye.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, goodbyeSeconds, 440), 8000, 1));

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
            MediaMode = "Record",
            AudioFolder = _folder.Path,
            RecordPrompt = "problem.wav",
            RecordRetryPrompt = "problem.wav",
            GoodbyePrompt = "goodbye.wav",
            RecordingsFolder = Path.Combine(_folder.Path, "Recordings"),
            RecordMaxSeconds = 10,
            RecordMinSeconds = 0.5,
            RecordSilenceTimeoutSeconds = 3,
            RecordInitialSilenceTimeoutSeconds = initialSilenceSeconds,
            RecordRetries = 0,
            RecordStartBeep = false,
            MinFreeDiskMegabytes = 0,
            HangUpAfterGoodbye = hangUpAfterGoodbye,
            HangUpDelayMilliseconds = hangUpDelay,
            MaxPromptSeconds = 120,
            MaxCallSeconds = 25,
            MaxConcurrentCalls = 4,
            LogKeyValues = true,
            LogLevel = "Information",
        };
        settings.Validate();

        var server = new SipTestServer(settings, logDirectory);
        server.Start();
        return server;
    }

    private SipTestServer CreateCollectServer(string logDirectory)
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
            MediaMode = "Collect",
            AudioFolder = _folder.Path,
            CollectPrompt = "code.wav",
            CollectRetryPrompt = "problem.wav",
            GoodbyePrompt = "goodbye.wav",
            CollectFirstDigitTimeoutSeconds = 10,
            CollectInterDigitTimeoutSeconds = 5,
            CollectRetries = 0,
            MaxPromptSeconds = 120,
            MaxCallSeconds = 25,
            MaxConcurrentCalls = 4,
            LogKeyValues = true,
            LogLevel = "Information",
        };
        settings.Validate();

        var server = new SipTestServer(settings, logDirectory);
        server.Start();
        return server;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 25000)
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

    private static string ReadLog(string directory)
    {
        var file = Directory.EnumerateFiles(directory, "nova-ivr-siptest-*.log").OrderBy(name => name).Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static DateTimeOffset? LineTime(string log, string text)
    {
        foreach (var line in log.Split('\n'))
        {
            if (!line.Contains(text, StringComparison.Ordinal))
            {
                continue;
            }

            var stamp = line.Trim();
            if (stamp.Length >= 23 &&
                DateTimeOffset.TryParseExact(
                    stamp[..23],
                    "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out var time))
            {
                return time;
            }
        }

        return null;
    }

    [Fact]
    public async Task RecordModeHangsUpOnceAfterTheGoodbyeAndTheDelay()
    {
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateRecordServer(logDirectory, hangUpDelay: 1500);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        Assert.True(await WaitUntilAsync(() => caller.ByeCount >= 1), "The program did not end the call after the goodbye.");
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");

        // One BYE only, also after the call summary and a further second.
        await Task.Delay(1000);
        Assert.Equal(1, caller.ByeCount);

        var call = server.Calls[0];
        Assert.Equal("the IVR flow finished", call.EndReason);
        Assert.Equal("Record", call.MediaMode);
        Assert.Equal("Completed", call.GoodbyePromptOutcome);

        var log = ReadLog(logDirectory);
        var goodbyeEnd = LineTime(log, "goodbye prompt end");
        var hangingUp = LineTime(log, "hanging up: the IVR flow finished");
        Assert.NotNull(goodbyeEnd);
        Assert.NotNull(hangingUp);
        var waited = (hangingUp!.Value - goodbyeEnd!.Value).TotalMilliseconds;
        _output.WriteLine($"goodbye end {goodbyeEnd:HH:mm:ss.fff}, hanging up {hangingUp:HH:mm:ss.fff}, waited {waited:F0} ms");
        Assert.InRange(waited, 1300, 6000);
    }

    [Fact]
    public async Task TheCallerHangsUpDuringTheRecordingAndNoGoodbyeStarts()
    {
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateRecordServer(logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);

        // The record prompt is playing (3 s), so the goodbye has not started yet.
        await Task.Delay(500);
        await caller.HangUpAsync();

        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");
        await Task.Delay(500);

        Assert.Equal(0, caller.ByeCount);
        var log = ReadLog(logDirectory);
        Assert.DoesNotContain("goodbye prompt start", log);
        Assert.DoesNotContain("goodbye prompt end", log);
        Assert.Equal(1, log.Split('\n').Count(line => line.Contains("call ended:", StringComparison.Ordinal)));
        Assert.Contains("caller hung up", server.Calls[0].EndReason);
    }

    [Fact]
    public async Task TheAnsweredLineNamesRecordMode()
    {
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateRecordServer(logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 5), "The call sent no audio.");

        var log = ReadLog(logDirectory);
        Assert.DoesNotContain("Media mode TestTone", log);
        Assert.Contains("call answered. Media mode Record", log);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");
    }

    [Fact]
    public async Task TheAnsweredLineNamesCollectMode()
    {
        var logDirectory = Path.Combine(_folder.Path, "logs");
        using var server = CreateCollectServer(logDirectory);
        using var caller = new TestSipCaller(server.LocalEndPoint);

        var response = await caller.InviteAsync();
        Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
        Assert.True(await WaitUntilAsync(() => caller.ReceivedPackets.Count >= 5), "The call sent no audio.");

        var log = ReadLog(logDirectory);
        Assert.DoesNotContain("Media mode TestTone", log);
        Assert.Contains("call answered. Media mode Collect", log);

        await caller.HangUpAsync();
        Assert.True(await WaitUntilAsync(() => server.Calls.Count == 1), "The call did not finish.");
    }
}
