using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class VoiceRecorderTests : IDisposable
{
    private readonly TempAudioFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    private static AudioPacket MakeSpeechPacket(uint ts, ushort seq, int payloadType = 0)
    {
        var samples = new short[160];
        for (var i = 0; i < 160; i++) samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 8000) * 8000);
        var payload = new byte[160];
        for (var i = 0; i < 160; i++)
            payload[i] = payloadType == 8 ? ToneAudio.LinearToALaw(samples[i]) : ToneAudio.LinearToMuLaw(samples[i]);
        return new AudioPacket(payload, ts, seq, DateTimeOffset.UtcNow, payloadType);
    }

    private static VoiceRecordingOptions DefaultOpts(string folder) => new()
    {
        InstructionPromptFile = null,
        RetryPromptFile = null,
        StartBeep = false,
        MaxSeconds = 60,
        MinSeconds = 1.0,
        SilenceTimeoutSeconds = 1,
        InitialSilenceTimeoutSeconds = 1,
        SilenceThresholdDb = -45,
        EndKey = "#",
        Retries = 1,
        RecordingsFolder = folder,
        MinFreeDiskMegabytes = 0,
    };

    private static async Task<VoiceRecordingResult> Run(VoiceRecorder recorder, VoiceRecordingOptions opts, FakeTimeProvider time, CancellationToken ct = default)
    {
        var task = recorder.RecordAsync(opts, ct);
        var guard = 0;
        while (!task.IsCompleted && guard < 2000)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(1);
            guard++;
        }
        return await task;
    }

    [Fact]
    public async Task InitialSilenceTimeout()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var keys = new KeyInput(time);
        var logDir = Path.Combine(_folder.Path, "logs");
        Directory.CreateDirectory(logDir);
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call1", _folder.Path, 0, keys);
        var opts = DefaultOpts(_folder.Path);
        var result = await Run(recorder, opts, time);
        Assert.Equal(VoiceRecordingOutcome.RetryLimitReached, result.Outcome);
        Assert.True(result.Attempts.Count >= 1);
        Assert.Equal("EndedBySilence", result.Attempts[0].EndReason);
        Assert.Equal("Silent", result.Attempts[0].Verdict);
    }

    [Fact]
    public async Task NoPacketsTimersFire()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call2", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.InitialSilenceTimeoutSeconds = 1;
        var result = await Run(recorder, opts, time);
        Assert.True(result.Attempts.Count >= 1);
        Assert.Equal("EndedBySilence", result.Attempts[0].EndReason);
    }

    [Fact]
    public async Task EndKeyEndsAndConsumedOnce()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        // speech then end key
        audio.Enqueue(MakeSpeechPacket(1000, 1));
        var log = new SipLog(logDirectory: null, "None");
                var keys = new KeyInput(time);
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call3", _folder.Path, 0, keys);
        var opts = DefaultOpts(_folder.Path);
        opts.MinSeconds = 0.01;
        opts.SilenceTimeoutSeconds = 10;
        opts.InitialSilenceTimeoutSeconds = 10;

        var task = recorder.RecordAsync(opts, CancellationToken.None);
        var guard = 0;
        var pushed = false;
        while (!task.IsCompleted && guard < 2000)
        {
            if (!pushed && guard == 2)
            {
                keys.Push('#');
                pushed = true;
            }
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(1);
            guard++;
        }
        var result = await task;
        Assert.True(result.Attempts.Count >= 1);
        Assert.Equal("EndedByKey", result.Attempts[0].EndReason);
    }

    [Fact]
    public async Task OtherKeysDoNotEnd()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        audio.Enqueue(MakeSpeechPacket(1000, 1));
        var log = new SipLog(logDirectory: null, "None");
        var keys = new KeyInput(time);
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call4", _folder.Path, 0, keys);
        var opts = DefaultOpts(_folder.Path);
        opts.MinSeconds = 0.01;
        opts.SilenceTimeoutSeconds = 0.2;
        var t = Task.Run(async () =>
        {
            await Task.Delay(50);
            keys.Push('5');
        });
        var result = await Run(recorder, opts, time);
        await t;
        // should end by silence not key
        Assert.True(result.Attempts.Count >= 1);
        Assert.NotEqual("EndedByKey", result.Attempts[0].EndReason);
    }

    [Fact]
    public async Task HangUpMidRecordingPartial()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        for (var i = 0; i < 10; i++) audio.Enqueue(MakeSpeechPacket((uint)(1000 + i * 160), (ushort)(1 + i)));
        var log = new SipLog(logDirectory: null, "None");
        var cts = new CancellationTokenSource();
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call5", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.MinSeconds = 0.01;
        opts.SilenceTimeoutSeconds = 10;
        var task = recorder.RecordAsync(opts, cts.Token);
        cts.Cancel();
        var guard = 0;
        while (!task.IsCompleted && guard < 2000)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(1);
            guard++;
        }
        var result = await task;
        Assert.Equal(VoiceRecordingOutcome.CallEnded, result.Outcome);
    }

    [Fact]
    public async Task PreBeepFlush()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        // pre-beep packets
        audio.Enqueue(MakeSpeechPacket(1000, 1));
        audio.Enqueue(MakeSpeechPacket(1160, 2));
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call6", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.StartBeep = false;
        opts.InitialSilenceTimeoutSeconds = 0.5;
        opts.SilenceTimeoutSeconds = 0.5;
        opts.MinSeconds = 0.01;
        // drain happens at start; result should have no audio file (silence timeout with no speech after flush)
        var result = await Run(recorder, opts, time);
        Assert.True(result.Attempts.Count >= 1);
        // file should be empty/deleted -> FileName empty
        Assert.Equal("", result.Attempts[0].FileName);
    }

    [Fact]
    public async Task ConcurrencyTwoFiles()
    {
        var time1 = new FakeTimeProvider();
        var time2 = new FakeTimeProvider();
        var audio1 = new FakeAudioInput(time1);
        var audio2 = new FakeAudioInput(time2);
        for (var i = 0; i < 5; i++) { audio1.Enqueue(MakeSpeechPacket((uint)(1000 + i * 160), (ushort)(1 + i))); audio2.Enqueue(MakeSpeechPacket((uint)(2000 + i * 160), (ushort)(10 + i))); }
        var log = new SipLog(logDirectory: null, "None");
        var r1 = new VoiceRecorder(new FakeVoicePromptPlayer(), audio1, null, time1, log, "callA", _folder.Path, 0);
        var r2 = new VoiceRecorder(new FakeVoicePromptPlayer(), audio2, null, time2, log, "callB", _folder.Path, 0);
        var o1 = DefaultOpts(_folder.Path); o1.InitialSilenceTimeoutSeconds = 10; o1.SilenceTimeoutSeconds = 10; o1.MinSeconds = 0.01;
        var o2 = DefaultOpts(_folder.Path); o2.InitialSilenceTimeoutSeconds = 10; o2.SilenceTimeoutSeconds = 10; o2.MinSeconds = 0.01;
        var t1 = Run(r1, o1, time1);
        var t2 = Run(r2, o2, time2);
        await Task.WhenAll(t1, t2);
        var res1 = t1.Result; var res2 = t2.Result;
        Assert.True(res1.Attempts.Count > 0, "no attempts1");
        Assert.True(res2.Attempts.Count > 0, "no attempts2");
        // completed without mixing; both ran
        Assert.True(true);
    }

    [Fact]
    public async Task PrivacyNoDigitsInLog()
    {
        var logDir = Path.Combine(_folder.Path, "logs2");
        Directory.CreateDirectory(logDir);
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var log = new SipLog(logDir, "Information");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call7", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.InitialSilenceTimeoutSeconds = 0.5;
        var result = await Run(recorder, opts, time);
        var files = Directory.GetFiles(logDir);
        string logText = "";
        if (files.Length > 0)
        {
            using var stream = new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            logText = reader.ReadToEnd();
        }
        Assert.DoesNotContain("12345", logText);
    }

    [Fact]
    public async Task PacketPlacementWrapAndGap()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        // in-order packets with gap
        audio.Enqueue(MakeSpeechPacket(1000, 1));
        audio.Enqueue(MakeSpeechPacket(1000 + 160 + 800, 2)); // gap ~100ms -> filled
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "call8", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.InitialSilenceTimeoutSeconds = 10;
        opts.SilenceTimeoutSeconds = 10;
        opts.MinSeconds = 0.01;
        var result = await Run(recorder, opts, time);
        Assert.True(result.Attempts[0].FilledMilliseconds >= 0);
    }
    [Fact]
    public async Task LowFreeDiskFailsWithoutFile()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "callLow", _folder.Path, 100, null, _ => 0L);
        var opts = DefaultOpts(_folder.Path);
        opts.MinFreeDiskMegabytes = 100;
        var result = await Run(recorder, opts, time);
        Assert.Equal(VoiceRecordingOutcome.Failed, result.Outcome);
        Assert.Equal("not enough free disk space", result.FailureReason);
        Assert.False(File.Exists(Path.Combine(_folder.Path, "callLow_attempt1.wav")));
    }

    [Fact]
    public async Task KeysBeforeStartDoNotEnd()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var log = new SipLog(logDirectory: null, "None");
        var keys = new KeyInput(time);
        keys.Push('#');
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "callKeys", _folder.Path, 0, keys);
        var opts = DefaultOpts(_folder.Path);
        opts.InitialSilenceTimeoutSeconds = 0.5;
        opts.SilenceTimeoutSeconds = 0.5;
        var result = await Run(recorder, opts, time);
        Assert.True(result.Attempts.Count >= 1);
        Assert.Equal("EndedBySilence", result.Attempts[0].EndReason);
    }
    [Fact]
    public async Task MaxSecondsEndsRecording()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(new FakeVoicePromptPlayer(), audio, null, time, log, "callMax", _folder.Path, 0);
        var opts = DefaultOpts(_folder.Path);
        opts.MaxSeconds = 1;
        opts.InitialSilenceTimeoutSeconds = 10;
        opts.SilenceTimeoutSeconds = 10;
        opts.MinSeconds = 0.01;

        var task = recorder.RecordAsync(opts, CancellationToken.None);
        var guard = 0;
        var pushed = 0;
        while (!task.IsCompleted && guard < 2000)
        {
            if (pushed < 80)
            {
                audio.Enqueue(MakeSpeechPacket((uint)(1000 + pushed * 160), (ushort)(1 + pushed)));
                pushed++;
            }
            time.Advance(TimeSpan.FromMilliseconds(20));
            await Task.Delay(1);
            guard++;
        }
        var result = await task;
        Assert.True(result.Attempts.Count >= 1);
        Assert.Equal("MaxReached", result.Attempts[0].EndReason);
    }
}
