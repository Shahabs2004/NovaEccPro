using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// Hang-up while a recording attempt is running. After RecordAsync returns no *.part file may
/// stay on disk and the file handle must be released. Real files, real WavFileWriter, real
/// VoiceRecorder, fake clock and fake audio input.
/// </summary>
public sealed class RecordingHangUpTests : IDisposable
{
    private readonly TempAudioFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static AudioPacket SpeechPacket(uint ts, ushort seq)
    {
        var samples = new short[160];
        for (var i = 0; i < 160; i++) samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 8000) * 8000);
        var payload = new byte[160];
        for (var i = 0; i < 160; i++) payload[i] = ToneAudio.LinearToMuLaw(samples[i]);
        return new AudioPacket(payload, ts, seq, DateTimeOffset.UtcNow, 0);
    }

    private static AudioPacket SilencePacket(uint ts, ushort seq)
    {
        var payload = new byte[160];
        Array.Fill(payload, ToneAudio.MuLawSilence);
        return new AudioPacket(payload, ts, seq, DateTimeOffset.UtcNow, 0);
    }

    private VoiceRecordingOptions DefaultOpts() => new()
    {
        InstructionPromptFile = null,
        RetryPromptFile = null,
        StartBeep = false,
        MaxSeconds = 60,
        MinSeconds = 0.5,
        SilenceTimeoutSeconds = 30,
        InitialSilenceTimeoutSeconds = 30,
        SilenceThresholdDb = -45,
        EndKey = "",
        Retries = 0,
        RecordingsFolder = _folder.Path,
        MinFreeDiskMegabytes = 0,
    };

    private VoiceRecorder NewRecorder(FakeTimeProvider time, FakeAudioInput audio, string callId)
        => new(new FakeVoicePromptPlayer(), audio, null, time, new SipLog(logDirectory: null, "None"), callId, _folder.Path, 0);

    /// <summary>
    /// Starts the recording, feeds <paramref name="packets"/> packets one by one while the fake
    /// clock runs, and cancels the call token only after the last packet was read.
    /// </summary>
    private static async Task<VoiceRecordingResult> RunThenHangUp(
        VoiceRecorder recorder,
        VoiceRecordingOptions options,
        FakeTimeProvider time,
        FakeAudioInput audio,
        CancellationTokenSource cts,
        int packets,
        bool speech)
    {
        var task = recorder.RecordAsync(options, cts.Token);
        var pushed = 0;
        var cancelled = false;
        var guard = 0;
        while (!task.IsCompleted && guard < 5000)
        {
            if (pushed < packets)
            {
                var ts = (uint)(1000 + pushed * 160);
                var seq = (ushort)(1 + pushed);
                audio.Enqueue(speech ? SpeechPacket(ts, seq) : SilencePacket(ts, seq));
                pushed++;
            }
            else if (!cancelled && audio.Pending == 0)
            {
                cts.Cancel();
                cancelled = true;
            }

            time.Advance(TimeSpan.FromMilliseconds(20));
            await Task.Delay(1);
            guard++;
        }

        return await task;
    }

    private string[] PartFiles() => Directory.GetFiles(_folder.Path, "*.part", SearchOption.AllDirectories);

    private string[] AttemptFiles() => Directory.GetFiles(_folder.Path, "attempt-*.wav", SearchOption.AllDirectories);

    [Fact]
    public async Task HangUpAfterSpeechKeepsFinalFile()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        using var cts = new CancellationTokenSource();
        var recorder = NewRecorder(time, audio, "hangA");
        var opts = DefaultOpts();
        opts.MinSeconds = 0.5;

        var result = await RunThenHangUp(recorder, opts, time, audio, cts, 40, speech: true);

        Assert.Equal(VoiceRecordingOutcome.CallEnded, result.Outcome);
        Assert.Equal("CallEnded", result.Attempts[0].EndReason);
        Assert.Equal("Valid", result.Attempts[0].Verdict);

        var files = AttemptFiles();
        Assert.Single(files);
        Assert.EndsWith("attempt-1.wav", files[0]);
        Assert.Empty(PartFiles());

        var audio0 = WavPromptLoader.LoadFile(files[0], 120);
        Assert.Equal(40 * 160, audio0.Samples.Length);

        // Throws if the handle is still open.
        File.Delete(files[0]);
        Assert.False(File.Exists(files[0]));
    }

    [Fact]
    public async Task HangUpWithoutSpeechLeavesNoFile()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        using var cts = new CancellationTokenSource();
        var recorder = NewRecorder(time, audio, "hangB");
        var opts = DefaultOpts();

        var result = await RunThenHangUp(recorder, opts, time, audio, cts, 40, speech: false);

        Assert.Equal(VoiceRecordingOutcome.CallEnded, result.Outcome);
        Assert.Equal("Silent", result.Attempts[0].Verdict);
        Assert.Empty(AttemptFiles());
        Assert.Empty(PartFiles());
    }

    [Fact]
    public async Task HangUpBelowMinSecondsLeavesNoFile()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        using var cts = new CancellationTokenSource();
        var recorder = NewRecorder(time, audio, "hangC");
        var opts = DefaultOpts();
        opts.MinSeconds = 2.0;

        var result = await RunThenHangUp(recorder, opts, time, audio, cts, 40, speech: true);

        Assert.Equal(VoiceRecordingOutcome.CallEnded, result.Outcome);
        Assert.Equal("TooShort", result.Attempts[0].Verdict);
        // The existing rule for a hang-up: keep only a valid partial. TooShort is deleted.
        Assert.Empty(AttemptFiles());
        Assert.Empty(PartFiles());
    }

    [Fact]
    public async Task WavFileWriterCloseTwiceAndDisposeAfterClose()
    {
        var path = Path.Combine(_folder.Path, "twice.wav");
        var writer = new WavFileWriter(path);
        writer.WritePcm(new short[320], 320);
        writer.Close();
        writer.Close();
        writer.Dispose();
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Null(writer.CloseError);
        Assert.Equal(320, WavPromptLoader.LoadFile(path, 120).Samples.Length);
    }

    [Fact]
    public async Task WriterFailureLeavesNoFileAndNoPartial()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        using var cts = new CancellationTokenSource();
        var log = new SipLog(logDirectory: null, "None");
        var recorder = new VoiceRecorder(
            new FakeVoicePromptPlayer(), audio, null, time, log, "hangF", _folder.Path, 0, null, null,
            path => new ThrowingWriter(path));
        var opts = DefaultOpts();

        // RecordAsync must not throw, even though the writer throws on the first write.
        var result = await RunThenHangUp(recorder, opts, time, audio, cts, 5, speech: true);

        Assert.Equal(VoiceRecordingOutcome.Failed, result.Outcome);
        Assert.Equal("Failed", result.Attempts[0].Verdict);
        // The file was closed and then deleted: a leaked handle would leave it on disk.
        Assert.Empty(Directory.GetFiles(_folder.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>A writer that fails on the first write, after the file was created.</summary>
    private sealed class ThrowingWriter : WavFileWriter
    {
        public ThrowingWriter(string path) : base(path) { }

        public override void WritePcm(short[] samples, int count)
        {
            base.WritePcm(samples, count);
            throw new IOException("simulated disk error");
        }
    }

    [Fact]
    public async Task NoPartFilesAfterEveryCancellationPath()
    {
        var time = new FakeTimeProvider();
        var audio = new FakeAudioInput(time);
        using var cts = new CancellationTokenSource();
        var recorder = NewRecorder(time, audio, "hangD");
        var opts = DefaultOpts();
        opts.MinSeconds = 0.5;
        await RunThenHangUp(recorder, opts, time, audio, cts, 40, speech: true);

        var time2 = new FakeTimeProvider();
        var audio2 = new FakeAudioInput(time2);
        using var cts2 = new CancellationTokenSource();
        var recorder2 = NewRecorder(time2, audio2, "hangE");
        await RunThenHangUp(recorder2, opts, time2, audio2, cts2, 10, speech: false);

        Assert.Empty(Directory.GetFiles(_folder.Path, "*.part", SearchOption.AllDirectories));
    }
}
