using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// The real call channel of the engine: maps the workflow actions of one call to the media
/// objects of that call. Every object is local to this call, so concurrent calls never share state.
/// </summary>
internal sealed class EngineCallChannel : ICallChannel
{
    private readonly ICallContext _context;
    private readonly ICallMedia _media;
    private readonly SipLog _log;
    private readonly EngineCallSettings _settings;
    private readonly TimeProvider _time;
    private int _ignoredKeys;
    private int _recordingAttemptNumber = 1;

    public EngineCallChannel(ICallContext context, EngineCallSettings settings, TimeProvider? time = null)
    {
        _context = context;
        _media = context.Media;
        _log = context.Log;
        _settings = settings;
        _time = time ?? TimeProvider.System;
    }

    public string CallId => _context.CallId ?? "";

    public string? CallerId => _context.CallerId;

    public string? CalledNumber => _context.CalledNumber;

    public async Task PlayAsync(string audioName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        PromptPlaybackResult result;
        try
        {
            result = await _media.Player.PlayAsync(audioName, interruptOnKey: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (result.Outcome == PromptOutcome.CallEnded || cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (result.Outcome == PromptOutcome.Failed)
        {
            _log.Warn($"[{CallId}] prompt '{audioName}' could not be played: {result.Reason}. The step continues.");
        }
        else
        {
            _log.Info($"[{CallId}] prompt '{audioName}': outcome {result.Outcome}, frames sent {result.FramesSent}.");
        }

        // Keys pressed during a non-interruptible prompt are discarded but counted and logged,
        // the same way as in the demo flow.
        var discarded = _media.Keys.Clear();
        if (discarded.Count > 0)
        {
            _ignoredKeys += discarded.Count;
            var valuePart = _settings.LogKeyValues ? $" Keys: {string.Concat(discarded)}." : "";
            _log.Info(
                $"[{CallId}] {discarded.Count} key(s) pressed during the prompt '{audioName}' were discarded. " +
                $"Total ignored keys so far: {_ignoredKeys}.{valuePart}");
        }
    }

    public async Task<DigitsResult> CollectDigitsAsync(DigitsRequest request, CancellationToken cancellationToken)
    {
        var collector = new DigitCollector(
            _media.Player,
            _media.Prompts,
            _media.Keys,
            _time,
            _log,
            CallId,
            _settings.LogKeyValues);

        var options = new DigitCollectorOptions
        {
            PromptFile = request.Prompt,
            RetryPromptFile = null, // the interpreter chooses the retry prompt per attempt
            MinDigits = request.MinDigits,
            MaxDigits = request.MaxDigits,
            EndKey = string.IsNullOrEmpty(request.EndKey) ? '\0' : request.EndKey[0],
            AllowedDigits = string.IsNullOrEmpty(request.AllowedDigits) ? "0123456789" : request.AllowedDigits,
            InitialIgnoredKeyCount = _ignoredKeys,
            FirstDigitTimeoutSeconds = request.TimeoutSeconds,
            InterDigitTimeoutSeconds = request.TimeoutSeconds,
            Retries = 0,
            CompleteAtMaxDigits = true,
        };

        var result = await collector.CollectAsync(options, cancellationToken).ConfigureAwait(false);
        _ignoredKeys = Math.Max(_ignoredKeys, result.IgnoredKeyCount);

        return MapDigits(result, request.MinDigits, request.MaxDigits);
    }

    public async Task<RecordResult> RecordAsync(RecordRequest request, CancellationToken cancellationToken)
    {
        var recorder = new VoiceRecorder(
            _media.Player,
            _media.Audio,
            _media.Sink,
            _time,
            _log,
            CallId,
            _settings.RecordingsFolder,
            _settings.MinFreeDiskMegabytes,
            _media.Keys);

        var options = new VoiceRecordingOptions
        {
            FirstAttemptNumber = _recordingAttemptNumber,
            InstructionPromptFile = request.Prompt,
            RetryPromptFile = null, // the interpreter chooses the retry prompt per attempt
            StartBeep = _settings.RecordStartBeep,
            MaxSeconds = request.MaxSeconds,
            MinSeconds = request.MinSeconds,
            SilenceTimeoutSeconds = request.SilenceTimeoutSeconds,
            InitialSilenceTimeoutSeconds = _settings.RecordInitialSilenceTimeoutSeconds,
            SilenceThresholdDb = _settings.RecordSilenceThresholdDb,
            EndKey = request.EndKey,
            Retries = 0,
            RecordingsFolder = _settings.RecordingsFolder,
            MinFreeDiskMegabytes = _settings.MinFreeDiskMegabytes,
        };

        _media.SetRecordingActive(true);
        try
        {
            try
            {
                _media.Audio.DrainPending();
            }
            catch
            {
            }

            var result = await recorder.RecordAsync(options, cancellationToken).ConfigureAwait(false);
            _recordingAttemptNumber += Math.Max(1, result.AttemptsUsed);
            return MapRecord(result);
        }
        finally
        {
            _media.SetRecordingActive(false);
        }
    }

    public Task<bool> IsBlacklistedAsync(string? callerId, CancellationToken cancellationToken)
        => throw new InvalidOperationException(
            "The engine has no database connection. The CheckBlacklist step is not available.");

    /// <summary>
    /// Maps a collection result to the interpreter contract:
    /// Received(digits) for a valid code, Received("") for an invalid result,
    /// TimedOut when no digit arrived at all, CallerHungUp when the call ended.
    /// </summary>
    internal static DigitsResult MapDigits(DigitCollectorResult result, int minDigits, int maxDigits)
    {
        switch (result.Outcome)
        {
            case DigitCollectorOutcome.Success:
                var digits = result.Digits ?? "";
                return digits.Length >= minDigits && digits.Length <= maxDigits
                    ? DigitsResult.Received(digits)
                    : DigitsResult.Received("");
            case DigitCollectorOutcome.CallEnded:
                return DigitsResult.CallerHungUp();
            case DigitCollectorOutcome.RetryLimitReached:
                return string.Equals(result.LastFailureReason, "NoInput", StringComparison.Ordinal)
                    ? DigitsResult.TimedOut()
                    : DigitsResult.Received("");
            default:
                return DigitsResult.Received("");
        }
    }

    /// <summary>
    /// Maps a recording result: Recorded only with a real file path, Silent for silence or a
    /// too-short attempt, Failed for a write, disk or folder problem, CallerHungUp for a hang-up.
    /// </summary>
    internal static RecordResult MapRecord(VoiceRecordingResult result)
    {
        switch (result.Outcome)
        {
            case VoiceRecordingOutcome.Success:
                var last = result.Attempts.LastOrDefault();
                var path = last?.FilePath ?? "";
                if (string.IsNullOrWhiteSpace(path))
                {
                    return RecordResult.Failed();
                }

                return RecordResult.Recorded(path, last!.Duration.TotalSeconds);
            case VoiceRecordingOutcome.CallEnded:
                return RecordResult.CallerHungUp();
            case VoiceRecordingOutcome.Failed:
                return RecordResult.Failed();
            default:
                var verdict = result.Attempts.LastOrDefault()?.Verdict ?? "";
                return string.Equals(verdict, "Failed", StringComparison.Ordinal)
                    ? RecordResult.Failed()
                    : RecordResult.Silent();
        }
    }
}
