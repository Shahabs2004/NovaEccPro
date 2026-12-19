using System.IO;

namespace NovaIvr.Telephony;

/// <summary>Records the caller's voice to WAV files with silence detection, retries and an end key.</summary>
public sealed class VoiceRecorder : IVoiceRecorder
{
    private readonly IPromptPlayer _player;
    private readonly IAudioInput _audio;
    private readonly IPromptMediaSink? _sink;
    private readonly IKeyInput? _keys;
    private readonly TimeProvider _time;
    private readonly SipLog _log;
    private readonly string _callId;
    private readonly string _recordingsFolderSetting;
    private readonly int _minFreeDiskMegabytes;
    private readonly Func<string, long> _freeSpace;
    private readonly Func<string, WavFileWriter> _writerFactory;
    private readonly IRecordingActivityTracker? _activityTracker;

    private const int SampleRate = 8000;
    private const int FrameSamples = 160;
    private const int FrameMs = 20;

    public VoiceRecorder(
        IPromptPlayer player,
        IAudioInput audio,
        IPromptMediaSink? sink,
        TimeProvider time,
        SipLog log,
        string callId,
        string recordingsFolder,
        int minFreeDiskMegabytes,
        IKeyInput? keys = null,
        Func<string, long>? freeSpaceProvider = null,
        Func<string, WavFileWriter>? writerFactory = null,
        IRecordingActivityTracker? activityTracker = null)
    {
        _player = player;
        _audio = audio;
        _sink = sink;
        _time = time;
        _log = log;
        _callId = callId;
        _recordingsFolderSetting = recordingsFolder;
        _minFreeDiskMegabytes = minFreeDiskMegabytes;
        _keys = keys;
        _writerFactory = writerFactory ?? (path => new WavFileWriter(path));
        _activityTracker = activityTracker;
        _freeSpace = freeSpaceProvider ?? (path =>
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return long.MaxValue;
                var drive = new DriveInfo(root);
                return drive.AvailableFreeSpace;
            }
            catch
            {
                return long.MaxValue;
            }
        });
    }

    public VoiceRecorder(IPromptPlayer player, IAudioInput audio, TimeProvider time, SipLog log, string callId)
        : this(player, audio, null, time, log, callId, "Recordings", 200, null, null) { }

    public VoiceRecorder(IPromptPlayer player, IAudioInput audio, IPromptMediaSink sink, TimeProvider time, SipLog log, string callId)
        : this(player, audio, sink, time, log, callId, "Recordings", 200, null, null) { }

    public VoiceRecorder(IPromptPlayer player, IAudioInput audio, TimeProvider time, SipLog log, string callId, string recordingsFolder, int minFreeDiskMegabytes = 200)
        : this(player, audio, null, time, log, callId, recordingsFolder, minFreeDiskMegabytes, null, null) { }


    public async Task<VoiceRecordingResult> RecordAsync(VoiceRecordingOptions options, CancellationToken cancellationToken)
    {
        var totalStart = _time.GetUtcNow();
        var result = new VoiceRecordingResult();
        var recordingsRoot = ResolveRecordingsRoot(options.RecordingsFolder);
        var safeFolder = RecordingPaths.SafeCallIdFolder(_callId);
        var now = _time.GetUtcNow();
        var day = now.LocalDateTime;
        var folderPath = Path.Combine(recordingsRoot, day.ToString("yyyy"), day.ToString("MM"), day.ToString("dd"), safeFolder);

        if (!RecordingPaths.IsInside(recordingsRoot, folderPath))
        {
            _log.Error($"[{_callId}] recording folder is outside the recordings folder. Recording refused.");
            result.Outcome = VoiceRecordingOutcome.Failed;
            result.FailureReason = "the recording folder is outside the recordings folder";
            result.TotalElapsed = _time.GetUtcNow() - totalStart;
            return result;
        }

        var attemptsTotal = Math.Clamp(options.Retries, 0, 10) + 1;
        string? lastVerdict = null;

        for (var attempt = 1; attempt <= attemptsTotal; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                result.Outcome = VoiceRecordingOutcome.CallEnded;
                result.AttemptsUsed = attempt - 1;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            if (_freeSpace(recordingsRoot) < (long)options.MinFreeDiskMegabytes * 1024 * 1024)
            {
                _log.Error($"[{_callId}] not enough free disk space for recording (need {options.MinFreeDiskMegabytes} MB). The call continues with silence.");
                result.Outcome = VoiceRecordingOutcome.Failed;
                result.FailureReason = "not enough free disk space";
                result.AttemptsUsed = attempt - 1;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            try
            {
                Directory.CreateDirectory(folderPath);
            }
            catch (Exception ex)
            {
                _log.Error($"[{_callId}] the recording folder cannot be created: {ex.Message}. The call continues with silence.");
                result.Outcome = VoiceRecordingOutcome.Failed;
                result.FailureReason = $"the recording folder cannot be created: {ex.Message}";
                result.AttemptsUsed = attempt - 1;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            var attemptFile = Path.Combine(folderPath, $"attempt-{options.FirstAttemptNumber + attempt - 1}.wav");
            if (!RecordingPaths.IsInside(recordingsRoot, attemptFile))
            {
                _log.Error($"[{_callId}] recording path is outside the recordings folder. Recording refused.");
                result.Outcome = VoiceRecordingOutcome.Failed;
                result.FailureReason = "the recording path is outside the recordings folder";
                result.AttemptsUsed = attempt - 1;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            // Retry prompt before repeat attempts.
            if (attempt > 1 && !string.IsNullOrWhiteSpace(options.RetryPromptFile))
            {
                try
                {
                    var r = await _player.PlayAsync(options.RetryPromptFile!, interruptOnKey: false, cancellationToken);
                    if (r.Outcome == PromptOutcome.CallEnded)
                    {
                        result.Outcome = VoiceRecordingOutcome.CallEnded;
                        result.AttemptsUsed = attempt - 1;
                        result.TotalElapsed = _time.GetUtcNow() - totalStart;
                        return result;
                    }
                    else if (r.Outcome == PromptOutcome.Failed)
                    {
                        _log.Warn($"[{_callId}] retry prompt '{options.RetryPromptFile}' could not be played: {r.Reason}. The attempt starts anyway.");
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Outcome = VoiceRecordingOutcome.CallEnded;
                    result.AttemptsUsed = attempt - 1;
                    result.TotalElapsed = _time.GetUtcNow() - totalStart;
                    return result;
                }
                catch (Exception ex)
                {
                    _log.Warn($"[{_callId}] retry prompt '{options.RetryPromptFile}' failed: {ex.GetType().Name}: {ex.Message}. The attempt starts anyway.");
                }
            }

            // Instruction prompt before each attempt.
            if (!string.IsNullOrWhiteSpace(options.InstructionPromptFile))
            {
                try
                {
                    var r = await _player.PlayAsync(options.InstructionPromptFile!, interruptOnKey: false, cancellationToken);
                    if (r.Outcome == PromptOutcome.CallEnded)
                    {
                        result.Outcome = VoiceRecordingOutcome.CallEnded;
                        result.AttemptsUsed = attempt - 1;
                        result.TotalElapsed = _time.GetUtcNow() - totalStart;
                        return result;
                    }
                    else if (r.Outcome == PromptOutcome.Failed)
                    {
                        _log.Warn($"[{_callId}] prompt '{options.InstructionPromptFile}' could not be played: {r.Reason}. The attempt starts anyway.");
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Outcome = VoiceRecordingOutcome.CallEnded;
                    result.AttemptsUsed = attempt - 1;
                    result.TotalElapsed = _time.GetUtcNow() - totalStart;
                    return result;
                }
                catch (Exception ex)
                {
                    _log.Warn($"[{_callId}] prompt '{options.InstructionPromptFile}' failed: {ex.GetType().Name}: {ex.Message}. The attempt starts anyway.");
                }
            }

            // Beep.
            if (options.StartBeep)
            {
                await PlayBeepAsync(options, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    result.Outcome = VoiceRecordingOutcome.CallEnded;
                    result.AttemptsUsed = attempt - 1;
                    result.TotalElapsed = _time.GetUtcNow() - totalStart;
                    return result;
                }
            }

            _log.Info($"[{_callId}] attempt {attempt} started.");

            _activityTracker?.Register(attemptFile);
            _activityTracker?.Register(attemptFile + ".part");
            VoiceRecordingAttemptResult attemptResult;
            try
            {
                attemptResult = await RecordOneAttemptAsync(attempt, options, folderPath, attemptFile, cancellationToken);
            }
            finally
            {
                _activityTracker?.Unregister(attemptFile);
                _activityTracker?.Unregister(attemptFile + ".part");
            }

            result.Attempts.Add(attemptResult);
            _log.Info(
                $"[{_callId}] attempt {attempt} ended: endReason {attemptResult.EndReason}, verdict {attemptResult.Verdict}, " +
                $"duration {attemptResult.Duration.TotalSeconds:F2}s, peak {attemptResult.PeakDbfs:F1}dBFS, " +
                $"avg {attemptResult.AverageDbfs:F1}dBFS, lost {attemptResult.PacketsLost}, dropped {attemptResult.PacketsDropped}, " +
                $"filled {attemptResult.FilledMilliseconds}ms" +
                (attemptResult.FileName.Length > 0 ? $", file {attemptResult.FileName}" : "") + ".");

            lastVerdict = attemptResult.Verdict;

            if (attemptResult.EndReason == "CallEnded")
            {
                result.Outcome = VoiceRecordingOutcome.CallEnded;
                result.AttemptsUsed = attempt;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            if (attemptResult.Verdict == "Failed")
            {
                result.Outcome = VoiceRecordingOutcome.Failed;
                result.FailureReason = "the recording writer failed";
                result.AttemptsUsed = attempt;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            if (attemptResult.Verdict == "Valid")
            {
                result.Outcome = VoiceRecordingOutcome.Success;
                result.AttemptsUsed = attempt;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }
        }

        result.Outcome = VoiceRecordingOutcome.RetryLimitReached;
        result.AttemptsUsed = attemptsTotal;
        result.TotalElapsed = _time.GetUtcNow() - totalStart;
        _log.Info($"[{_callId}] recording result: RetryLimitReached, last verdict {lastVerdict}, attempts {result.AttemptsUsed}.");
        return result;
    }

    private string ResolveRecordingsRoot(string folder)
    {
        if (Path.IsPathRooted(folder))
        {
            return Path.GetFullPath(folder);
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, folder));
    }

    private async Task PlayBeepAsync(VoiceRecordingOptions options, CancellationToken cancellationToken)
    {
        var samples = ToneAudio.Generate(1000, 200, 0, 0, 10 * FrameSamples);
        var pacer = new FramePacer(TimeSpan.FromMilliseconds(FrameMs));
        for (var i = 0; i < 10; i++)
        {
            if (cancellationToken.IsCancellationRequested) return;
            while (_audio.IsHeld)
            {
                if (cancellationToken.IsCancellationRequested) return;
                try { await Task.Delay(TimeSpan.FromMilliseconds(50), _time, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }

            try
            {
                await pacer.WaitForNextFrameAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_sink != null)
            {
                _sink.SendPromptFrame(samples, i * FrameSamples, FrameSamples, marker: i == 0);
            }
        }
    }

    private async Task<VoiceRecordingAttemptResult> RecordOneAttemptAsync(
        int attempt,
        VoiceRecordingOptions options,
        string folderPath,
        string attemptFile,
        CancellationToken cancellationToken)
    {
        var attemptResult = new VoiceRecordingAttemptResult { Attempt = attempt };
        string verdict = "Silent";
        var recordStart = _time.GetUtcNow();
        var isHeld = _audio.IsHeld;
        DateTimeOffset heldSince = isHeld ? recordStart : default;

        bool speechDetected = false;
        DateTimeOffset lastSpeechWall = recordStart;

        double peakDb = double.NegativeInfinity;
        double sumSquares = 0;
        long sampleCount = 0;
        int totalFrames = 0;
        int framesAbove = 0;

        int packetsLost = 0;
        int packetsDropped = 0;
        int filledMs = 0;

        uint lastEndTimestamp = 0;
        bool haveLast = false;
        var acceptedSeqs = new HashSet<long>();
        long maxAcceptedSeq = 0;
        bool haveMaxAccepted = false;
        long lastReceivedSeqExt = 0;
        bool haveLastReceivedSeq = false;

        var frameBuffer = new short[FrameSamples];
        int frameBufferCount = 0;

        // Flush audio that arrived before this attempt started (pre-beep).
        try
        {
            _audio.DrainPending();
        }
        catch
        {
        }

        // Drain keys pressed before this attempt started.
        try
        {
            if (_keys != null)
            {
                while (true)
                {
                    try
                    {
                        await _keys.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        break;
                    }
                }
            }
        }
        catch
        {
        }

        WavFileWriter? writer = null;
        string? writerError = null;
        string? endReason = null;

        // Frame processor
        void ProcessFrame(short[] frame)
        {
            totalFrames++;
            double sq = 0;
            for (var i = 0; i < FrameSamples; i++) sq += (double)frame[i] * frame[i];
            var rms = Math.Sqrt(sq / FrameSamples);
            var db = rms <= 0 ? -90.0 : 20.0 * Math.Log10(rms / 32768.0);
            if (db < -90) db = -90;
            if (db > peakDb) peakDb = db;
            sumSquares += sq;
            if (db >= options.SilenceThresholdDb) framesAbove++;
            if (db >= options.SilenceThresholdDb)
            {
                speechDetected = true;
                lastSpeechWall = _time.GetUtcNow();
            }
        }

        // Redo writing approach: maintain separate. We'll just call writer.WritePcm and update frameBuffer for stats.
        // Remove the above WriteSamples closure usage; implement inline.

        // Writer task with a bounded queue: the read loop never blocks on disk.
        var pcmChannel = System.Threading.Channels.Channel.CreateBounded<short[]>(new System.Threading.Channels.BoundedChannelOptions(64)
        {
            FullMode = System.Threading.Channels.BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = true,
        });
        int writerOverflowCount = 0;
        bool overflowLogged = false;
        var writerTask = Task.Run(async () =>
        {
            try
            {
                // CancellationToken.None on purpose. After Writer.Complete() this drains what is
                // already queued and then ends normally. A hang-up must not abort the file write.
                await foreach (var chunk in pcmChannel.Reader.ReadAllAsync(CancellationToken.None))
                {
                    if (writer == null) writer = _writerFactory(attemptFile);
                    if (chunk.Length > 0) writer.WritePcm(chunk, chunk.Length);
                }
            }
            catch (Exception ex)
            {
                writerError = $"{ex.GetType().Name}: {ex.Message}";
                _log.Warn($"[{_callId}] recording writer failed: {ex.GetType().Name}: {ex.Message}.");
            }
            finally
            {
                // The file is closed and renamed whatever happened above.
                try
                {
                    writer?.Close();
                }
                catch (Exception ex)
                {
                    writerError ??= $"{ex.GetType().Name}: {ex.Message}";
                    _log.Warn($"[{_callId}] recording writer close failed: {ex.GetType().Name}: {ex.Message}.");
                }
            }
        });

        // Main loop. A cancelled token is a normal hang-up, not an error.
        try
        {
        while (endReason == null)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                endReason = "CallEnded";
                break;
            }

            if (writerError != null)
            {
                endReason = "WriterFailed";
                break;
            }

            // Hold handling.
            var heldNow = _audio.IsHeld;
            if (heldNow)
            {
                if (!isHeld)
                {
                    isHeld = true;
                    heldSince = _time.GetUtcNow();
                }

                // discard audio while held
                await _audio.ReadAsync(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
                continue;
            }
            else if (isHeld)
            {
                var heldDuration = _time.GetUtcNow() - heldSince;
                recordStart += heldDuration;
                if (speechDetected) lastSpeechWall += heldDuration;
                isHeld = false;
            }

            // Max length by samples.
            if (sampleCount >= (long)options.MaxSeconds * SampleRate)
            {
                endReason = "MaxReached";
                break;
            }

            // Silence timers.
            var nowWall = _time.GetUtcNow();
            if (!speechDetected)
            {
                if (nowWall - recordStart >= TimeSpan.FromSeconds(options.InitialSilenceTimeoutSeconds))
                {
                    endReason = "EndedBySilence";
                    break;
                }
            }
            else
            {
                if (nowWall - lastSpeechWall >= TimeSpan.FromSeconds(options.SilenceTimeoutSeconds))
                {
                    endReason = "EndedBySilence";
                    break;
                }
            }

            // End key check.
            if (_keys != null && options.HasEndKey)
            {
                try
                {
                    var key = await _keys.WaitAsync(TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
                    if (key == options.EndKeyChar)
                    {
                        endReason = "EndedByKey";
                        break;
                    }
                    // other keys ignored
                }
                catch (TimeoutException)
                {
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    endReason = "CallEnded";
                    break;
                }
            }

            // Read next audio packet.
            var packet = await _audio.ReadAsync(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                endReason = "CallEnded";
                break;
            }

            if (packet == null)
            {
                continue;
            }

            // Extended sequence (wrap-safe at 65535 -> 0).
            long extSeq;
            if (!haveLastReceivedSeq)
            {
                extSeq = packet.Value.Sequence;
                haveLastReceivedSeq = true;
            }
            else
            {
                int delta = (packet.Value.Sequence - (int)(lastReceivedSeqExt & 0xFFFF)) & 0xFFFF;
                if (delta == 0)
                {
                    // duplicate
                    packetsDropped++;
                    continue;
                }

                if (delta <= 32767)
                {
                    extSeq = lastReceivedSeqExt + delta;
                }
                else
                {
                    extSeq = lastReceivedSeqExt - (65536 - delta);
                }
            }

            lastReceivedSeqExt = extSeq;

            // Duplicate check (bounded window).
            if (acceptedSeqs.Contains(extSeq))
            {
                packetsDropped++;
                continue;
            }

            // Late/reordered check (too old).
            if (haveMaxAccepted && extSeq < maxAcceptedSeq - 512)
            {
                packetsDropped++;
                _log.Info($"[{_callId}] late packet dropped (seq {packet.Value.Sequence}).");
                continue;
            }

            acceptedSeqs.Add(extSeq);
            if (!haveMaxAccepted || extSeq > maxAcceptedSeq)
            {
                maxAcceptedSeq = extSeq;
                haveMaxAccepted = true;
            }

            // Trim the bounded window.
            foreach (var old in acceptedSeqs.Where(x => x < maxAcceptedSeq - 512).ToList())
            {
                acceptedSeqs.Remove(old);
            }

            // Late by timestamp check.
            if (haveLast)
            {
                long startDiff = (long)packet.Value.Timestamp - (long)(lastEndTimestamp);
                if (startDiff < -(1L << 31)) startDiff += 1L << 32;
                if (startDiff < 0)
                {
                    packetsDropped++;
                    _log.Info($"[{_callId}] late packet dropped (ts {packet.Value.Timestamp}).");
                    continue;
                }
            }

            // Gap filling between lastEndTimestamp and packet.Value.Timestamp.
            if (haveLast)
            {
                long gapSamples = (long)packet.Value.Timestamp - (long)lastEndTimestamp;
                if (gapSamples < -(1L << 31)) gapSamples += 1L << 32;
                if (gapSamples > 0)
                {
                    double gapMs = gapSamples / 8.0;
                    int fillMs;
                    if (gapMs <= 500)
                    {
                        fillMs = (int)gapMs;
                    }
                    else
                    {
                        fillMs = Math.Min(3000, (int)gapMs);
                        var restMs = (int)gapMs - fillMs;
                        if (restMs > 0)
                        {
                            _log.Info($"[{_callId}] gap of {gapMs:F0}ms detected; filled {fillMs}ms, rest {restMs}ms not filled.");
                        }
                    }

                    var fillSamples = (int)(fillMs / 1000.0 * SampleRate);
                    // align to whole samples
                    fillSamples = (fillSamples / 1) ; 
                    if (fillSamples > 0)
                    {
                        var silence = new short[fillSamples];
                        // enqueue silence for writing
                        if (!pcmChannel.Writer.TryWrite(silence))
                        {
                            writerOverflowCount++;
                            if (!overflowLogged)
                            {
                                _log.Warn($"[{_callId}] recording write queue overflow; dropping audio.");
                                overflowLogged = true;
                            }
                        }
                        // frame stats for silence frames
                        for (var s = 0; s + FrameSamples <= fillSamples; s += FrameSamples)
                        {
                            var f = new short[FrameSamples];
                            // zeros
                            ProcessFrame(f);
                        }
                        sampleCount += fillSamples;
                        filledMs += fillMs;
                        // lost packets count
                        packetsLost += fillSamples / FrameSamples;
                    }
                }
            }

            // Decode payload.
            int payloadSamples = packet.Value.Payload.Length;
            var decoded = new short[payloadSamples];
            for (var i = 0; i < payloadSamples; i++)
            {
                decoded[i] = packet.Value.PayloadType == 8
                    ? ToneAudio.ALawToLinear(packet.Value.Payload[i])
                    : ToneAudio.MuLawToLinear(packet.Value.Payload[i]);
            }

            // Enqueue decoded samples for writing.
            if (!pcmChannel.Writer.TryWrite(decoded))
            {
                writerOverflowCount++;
                if (!overflowLogged)
                {
                    _log.Warn($"[{_callId}] recording write queue overflow; dropping audio.");
                    overflowLogged = true;
                }
            }

            // Frame stats.
            // Combine with leftover frameBuffer? We process per-packet frames approximately.
            // Simpler: process 20ms frames from decoded.
            var off = 0;
            // handle leftover frameBufferCount first
            while (off < decoded.Length)
            {
                var take = Math.Min(FrameSamples - frameBufferCount, decoded.Length - off);
                Array.Copy(decoded, off, frameBuffer, frameBufferCount, take);
                frameBufferCount += take;
                off += take;
                if (frameBufferCount >= FrameSamples)
                {
                    ProcessFrame(frameBuffer);
                    frameBufferCount = 0;
                }
            }

            sampleCount += decoded.Length;
            lastEndTimestamp = packet.Value.Timestamp + (uint)decoded.Length;
            haveLast = true;
        }
        }
        catch (OperationCanceledException)
        {
            endReason = "CallEnded";
        }

        // Flush leftover frame buffer (partial frame) - pad? For stats, process if any.
        if (frameBufferCount > 0)
        {
            var padded = new short[FrameSamples];
            Array.Copy(frameBuffer, padded, frameBufferCount);
            ProcessFrame(padded);
            // write padded? Already wrote actual samples; padded only for stats. Don't write extra.
        }

        // The writer never uses the call token: it drains what is already queued and then closes
        // the file, so a hang-up cannot leave a locked *.part file behind.
        pcmChannel.Writer.Complete();
        try
        {
            await writerTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"[{_callId}] recording writer failed: {ex.GetType().Name}: {ex.Message}.");
            writerError ??= "the recording writer failed";
        }

        // Close() is idempotent, so this second call costs nothing. It also covers a file that
        // was never created and a writer task that ended before it closed the file.
        try
        {
            writer?.Close();
        }
        catch (Exception ex)
        {
            _log.Warn($"[{_callId}] recording writer close failed: {ex.GetType().Name}: {ex.Message}.");
            writerError ??= "the recording file could not be closed";
        }

        if (writer?.CloseError != null)
        {
            _log.Warn($"[{_callId}] {writer.CloseError}.");
            writerError ??= "the recording file could not be closed";
        }

        if (writerOverflowCount > 0)
        {
            _log.Warn($"[{_callId}] recording write queue overflowed {writerOverflowCount} time(s).");
        }

        // Determine verdict.
        var duration = TimeSpan.FromSeconds(sampleCount / (double)SampleRate);
        var validLength = speechDetected && sampleCount >= (long)(options.MinSeconds * SampleRate);
        if (writerError != null)
        {
            verdict = "Failed";
        }
        else if (endReason == "EndedBySilence" && !speechDetected)
        {
            verdict = "Silent";
        }
        else
        {
            verdict = !speechDetected ? "Silent" : (validLength ? "Valid" : "TooShort");
        }

        // A writer error always deletes the file, so no *.part file stays on disk. After a hang-up
        // only a valid partial is kept; every other hang-up deletes the file.
        var keepFile = writerError == null
            && sampleCount > 0
            && !(endReason == "CallEnded" && verdict != "Valid")
            && File.Exists(attemptFile);
        if (!keepFile)
        {
            DeleteAttemptFiles(attemptFile);
        }

        if (writerError != null)
        {
            _log.Warn($"[{_callId}] the recording of attempt {attempt} failed: {writerError}. The call continues with silence.");
        }

        var avgDb = sampleCount > 0 ? 20.0 * Math.Log10(Math.Sqrt(sumSquares / sampleCount) / 32768.0) : -90.0;
        if (double.IsNaN(avgDb) || double.IsInfinity(avgDb)) avgDb = -90.0;
        if (peakDb == double.NegativeInfinity) peakDb = -90.0;

        attemptResult.EndReason = writerError != null ? "Failed" : (endReason ?? "Failed");
        if (attemptResult.EndReason == "CallEnded")
        {
            _log.Info($"[{_callId}] the call ended during attempt {attempt}. The recording is a partial file ({verdict}).");
        }

        attemptResult.Verdict = verdict;
        attemptResult.Duration = duration;
        attemptResult.PeakDbfs = peakDb;
        attemptResult.AverageDbfs = avgDb;
        attemptResult.PacketsLost = packetsLost;
        attemptResult.PacketsDropped = packetsDropped;
        attemptResult.FilledMilliseconds = filledMs;

        if (sampleCount > 0 && File.Exists(attemptFile))
        {
            attemptResult.FileName = Path.GetFileName(attemptFile);
            attemptResult.FilePath = attemptFile;
        }
        else
        {
            attemptResult.FileName = "";
            attemptResult.FilePath = "";
        }

        return attemptResult;
    }

    /// <summary>Deletes the final and the partial file of one attempt. Never throws.</summary>
    private void DeleteAttemptFiles(string attemptFile)
    {
        try
        {
            if (File.Exists(attemptFile)) File.Delete(attemptFile);
        }
        catch (Exception ex)
        {
            _log.Warn($"[{_callId}] the recording file cannot be deleted: {ex.Message}.");
        }

        var partFile = attemptFile + ".part";
        try
        {
            if (File.Exists(partFile)) File.Delete(partFile);
        }
        catch (Exception ex)
        {
            _log.Warn($"[{_callId}] the partial recording file cannot be deleted: {ex.Message}.");
        }
    }
}

/// <summary>WAV file writer with lazy creation and header patching.</summary>
public class WavFileWriter : IDisposable
{
    private readonly string _finalPath;
    private readonly string _partPath;
    private readonly Action<string>? _log;
    private FileStream? _stream;
    private long _dataBytes;
    private bool _created;
    private bool _closed;

    public WavFileWriter(string finalPath, Action<string>? log = null)
    {
        _finalPath = finalPath;
        _partPath = finalPath + ".part";
        _log = log;
    }

    /// <summary>Why the file could not be finished, or null when it was finished correctly.</summary>
    public string? CloseError { get; private set; }

    public virtual void WritePcm(short[] samples, int count)
    {
        if (_closed) throw new ObjectDisposedException(nameof(WavFileWriter));

        if (!_created)
        {
            // create file lazily
            _stream = new FileStream(_partPath, FileMode.Create, FileAccess.Write, FileShare.None);
            WriteHeaderPlaceholder();
            _created = true;
        }

        // write little-endian 16-bit
        var bytes = new byte[count * 2];
        for (var i = 0; i < count; i++)
        {
            var v = samples[i];
            bytes[i * 2] = (byte)(v & 0xFF);
            bytes[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }

        _stream!.Write(bytes, 0, bytes.Length);
        _dataBytes += bytes.Length;
    }

    private void WriteHeaderPlaceholder()
    {
        // 44-byte header with sizes 0 (patched on close)
        var header = new byte[44];
        // RIFF
        header[0] = (byte)'R'; header[1] = (byte)'I'; header[2] = (byte)'F'; header[3] = (byte)'F';
        // chunk size placeholder
        // WAVE
        header[8] = (byte)'W'; header[9] = (byte)'A'; header[10] = (byte)'V'; header[11] = (byte)'E';
        // fmt
        header[12] = (byte)'f'; header[13] = (byte)'m'; header[14] = (byte)'t'; header[15] = (byte)' ';
        // subchunk size 16
        BitConverter.TryWriteBytes(header.AsSpan(16), 16);
        // audio format 1
        BitConverter.TryWriteBytes(header.AsSpan(20), (short)1);
        // channels 1
        BitConverter.TryWriteBytes(header.AsSpan(22), (short)1);
        // sample rate 8000
        BitConverter.TryWriteBytes(header.AsSpan(24), 8000);
        // byte rate 16000
        BitConverter.TryWriteBytes(header.AsSpan(28), 16000);
        // block align 2
        BitConverter.TryWriteBytes(header.AsSpan(32), (short)2);
        // bits per sample 16
        BitConverter.TryWriteBytes(header.AsSpan(34), (short)16);
        // data
        header[36] = (byte)'d'; header[37] = (byte)'a'; header[38] = (byte)'t'; header[39] = (byte)'a';
        // data size placeholder
        _stream!.Write(header, 0, header.Length);
    }

    /// <summary>
    /// Writes the header sizes, releases the file handle and renames the .part file to the final
    /// name. Call it as often as you like: the second call does nothing. It never throws, so a
    /// caller can always call it from a finally block. A problem is reported in
    /// <see cref="CloseError"/> and through the log action.
    /// </summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;

        var stream = _stream;
        _stream = null;
        if (!_created || stream == null) return;

        // Patch the header sizes. A failure here must not keep the file handle open.
        try
        {
            stream.Flush();
            stream.Position = 4;
            var riffSize = (int)(_dataBytes + 36);
            stream.Write(BitConverter.GetBytes(riffSize), 0, 4);
            stream.Position = 40;
            stream.Write(BitConverter.GetBytes((int)_dataBytes), 0, 4);
            stream.Flush();
        }
        catch (Exception ex)
        {
            CloseError = $"the WAV header cannot be written: {ex.Message}";
            _log?.Invoke(CloseError);
        }
        finally
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception ex)
            {
                CloseError ??= $"the WAV file cannot be closed: {ex.Message}";
                _log?.Invoke(CloseError);
            }
        }

        // Rename .part to the final name.
        try
        {
            if (File.Exists(_finalPath)) File.Delete(_finalPath);
            File.Move(_partPath, _finalPath);
        }
        catch (Exception ex)
        {
            CloseError ??= $"could not rename '{_partPath}' to '{_finalPath}': {ex.Message}";
            _log?.Invoke(CloseError);
        }

        _created = false;
    }

    public void Dispose()
    {
        Close();
    }
}
