using System.Text;

namespace NovaIvr.Telephony;

/// <summary>How the whole collection ended.</summary>
public enum DigitCollectorOutcome
{
    /// <summary>The caller entered a valid code.</summary>
    Success,

    /// <summary>All attempts were used without a valid code.</summary>
    RetryLimitReached,

    /// <summary>The caller hung up, or the call was cancelled or reached maxCallSeconds.</summary>
    CallEnded,

    /// <summary>A prompt file problem or an unexpected error. The call keeps going.</summary>
    Failed,
}

/// <summary>Settings for one collection.</summary>
public sealed class DigitCollectorOptions
{
    /// <summary>Prompt played at the start of every attempt. Played with barge-in: the first key stops it and counts.</summary>
    public string? PromptFile { get; set; }

    /// <summary>Prompt played at the start of each repeat attempt, instead of the normal prompt. Interruptible: a key stops it and counts as the first digit.</summary>
    public string? RetryPromptFile { get; set; }

    /// <summary>Minimum number of digits for a valid code. Default 1.</summary>
    public int MinDigits { get; set; } = 1;

    /// <summary>Maximum number of digits. Default 10, at most 32.</summary>
    public int MaxDigits { get; set; } = 10;

    /// <summary>The key that ends the entry: '#' or '*' or '\0' for none. Default '#'.</summary>
    public char EndKey { get; set; } = '#';

    /// <summary>Digit characters that count. Any other key is ignored and counted. Default "0123456789".</summary>
    public string AllowedDigits { get; set; } = "0123456789";

    /// <summary>Seconds to wait for the first digit. Default 10.</summary>
    public double FirstDigitTimeoutSeconds { get; set; } = 10;

    /// <summary>Seconds to wait between digits. Default 5.</summary>
    public double InterDigitTimeoutSeconds { get; set; } = 5;

    /// <summary>Repeat attempts after a failed one. Default 2, so 3 attempts in total.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>Keys already discarded before this collection started (for example during a greeting). Default 0.</summary>
    public int InitialIgnoredKeyCount { get; set; }

    /// <summary>
    /// When true and an end key is configured, a fixed-length code completes as soon as maxDigits
    /// digits are entered, then waits a short grace period for a trailing end key. Default false
    /// (SipTest behavior unchanged).
    /// </summary>
    public bool CompleteAtMaxDigits { get; set; }

    /// <summary>Grace period in milliseconds waited for a trailing end key after fixed-length completion. Default 1000.</summary>
    public int EndKeyGraceMilliseconds { get; set; } = 1000;

    public bool HasEndKey => EndKey == '#' || EndKey == '*';
}

/// <summary>What one attempt did.</summary>
public sealed class DigitAttemptResult
{
    public int Attempt { get; set; }
    public string Outcome { get; set; } = "";
    public int DigitCount { get; set; }
    public TimeSpan Elapsed { get; set; }
}

/// <summary>What the collection did.</summary>
public sealed class DigitCollectorResult
{
    public DigitCollectorOutcome Outcome { get; set; } = DigitCollectorOutcome.Failed;
    public string Digits { get; set; } = "";
    public char TerminatingKey { get; set; }
    public string LastFailureReason { get; set; } = "";
    public string? FailureReason { get; set; }
    public int AttemptsUsed { get; set; }
    public int IgnoredKeyCount { get; set; }
    public List<DigitAttemptResult> Attempts { get; set; } = new();
    public TimeSpan TotalElapsed { get; set; }
}

/// <summary>Collects digits from one call.</summary>
public interface IDigitCollector
{
    Task<DigitCollectorResult> CollectAsync(DigitCollectorOptions options, CancellationToken cancellationToken);
}

/// <summary>
/// Collects digits using a prompt player, a key input, and an injected time provider.
/// A broken prompt is logged and skipped; the call never ends because of a prompt.
/// </summary>
public sealed class DigitCollector : IDigitCollector
{
    private readonly IPromptPlayer _player;
    private readonly PromptLibrary _prompts;
    private readonly IKeyInput _keys;
    private readonly TimeProvider _time;
    private readonly SipLog _log;
    private readonly string _callId;
    private readonly bool _logKeyValues;
    private DateTimeOffset _waitDeadline;
    private int _ignoredKeysTotal;

    public DigitCollector(
        IPromptPlayer player,
        PromptLibrary prompts,
        IKeyInput keys,
        TimeProvider time,
        SipLog log,
        string callId,
        bool logKeyValues)
    {
        _player = player;
        _prompts = prompts;
        _keys = keys;
        _time = time;
        _log = log;
        _callId = callId;
        _logKeyValues = logKeyValues;
    }

    public async Task<DigitCollectorResult> CollectAsync(DigitCollectorOptions options, CancellationToken cancellationToken)
    {
        var totalStart = _time.GetUtcNow();
        var result = new DigitCollectorResult();
        _ignoredKeysTotal = options.InitialIgnoredKeyCount;
        result.IgnoredKeyCount = _ignoredKeysTotal;
        var attemptsTotal = Math.Clamp(options.Retries, 0, 10) + 1;

        _log.Info(
            $"[{_callId}] collection start: minDigits={options.MinDigits}, maxDigits={options.MaxDigits}, " +
            $"endKey={(options.HasEndKey ? options.EndKey.ToString() : "none")}, " +
            $"firstDigitTimeout={options.FirstDigitTimeoutSeconds}s, interDigitTimeout={options.InterDigitTimeoutSeconds}s, " +
            $"retries={options.Retries}, prompt='{options.PromptFile ?? ""}', retryPrompt='{options.RetryPromptFile ?? ""}'.");

        string? lastFailure = null;

        for (var attempt = 1; attempt <= attemptsTotal; attempt++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                result.Outcome = DigitCollectorOutcome.CallEnded;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            var attemptStart = _time.GetUtcNow();

            var discardedBeforeAttempt = _keys.Clear();
            if (discardedBeforeAttempt.Count > 0)
            {
                _ignoredKeysTotal += discardedBeforeAttempt.Count;
                result.IgnoredKeyCount = _ignoredKeysTotal;
                var valuePart = _logKeyValues ? $" Keys: {string.Concat(discardedBeforeAttempt)}." : "";
                _log.Info($"[{_callId}] attempt {attempt}: {discardedBeforeAttempt.Count} stale key(s) discarded. Total ignored keys so far: {_ignoredKeysTotal}.{valuePart}");
            }

            // On a retry attempt the retry prompt is played instead of the normal prompt.
            // If no retry prompt is configured, the normal prompt is played as on the first attempt.
            var promptForThisAttempt = attempt > 1 && !string.IsNullOrWhiteSpace(options.RetryPromptFile)
                ? options.RetryPromptFile
                : options.PromptFile;

            // Play the prompt with barge-in. A broken or missing prompt is skipped.
            if (!string.IsNullOrWhiteSpace(promptForThisAttempt))
            {
                try
                {
                    var playResult = await _player.PlayAsync(promptForThisAttempt!, interruptOnKey: true, cancellationToken);
                    if (playResult.Outcome == PromptOutcome.CallEnded)
                    {
                        result.Outcome = DigitCollectorOutcome.CallEnded;
                        result.AttemptsUsed = attempt - 1;
                        result.TotalElapsed = _time.GetUtcNow() - totalStart;
                        return result;
                    }
                    else if (playResult.Outcome == PromptOutcome.Failed)
                    {
                        _log.Warn($"[{_callId}] attempt {attempt}: prompt '{promptForThisAttempt}' could not be played: {playResult.Reason}. The wait continues.");
                    }
                }
                catch (OperationCanceledException)
                {
                    result.Outcome = DigitCollectorOutcome.CallEnded;
                    result.AttemptsUsed = attempt - 1;
                    result.TotalElapsed = _time.GetUtcNow() - totalStart;
                    return result;
                }
                catch (Exception ex)
                {
                    _log.Warn($"[{_callId}] attempt {attempt}: prompt '{promptForThisAttempt}' failed: {ex.GetType().Name}: {ex.Message}. The wait continues.");
                }
            }

            _log.Info($"[{_callId}] attempt {attempt} started.");

            // Collect the digits of this attempt.
            var digits = new StringBuilder();
            var haveAnyDigit = false;
            var overflowed = false;
            var noInput = false;
            var timedOut = false;
            var invalid = false;
            var callEnded = false;
            char terminatingKey = '\0';
            // Deadline for the current wait. Ignored keys do not move it.
            _waitDeadline = _time.GetUtcNow() + TimeSpan.FromSeconds(options.FirstDigitTimeoutSeconds);

            // If a key interrupted the prompt, consume it now (it is in the key input).
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    callEnded = true;
                    break;
                }

                char key;
                try
                {
                    key = await WaitForKeyAsync(cancellationToken, _player);
                }
                catch (TimeoutException)
                {
                    if (!haveAnyDigit && digits.Length == 0)
                    {
                        noInput = true;
                    }
                    else
                    {
                        timedOut = true;
                    }

                    break;
                }
                catch (OperationCanceledException)
                {
                    callEnded = true;
                    break;
                }

                if (options.HasEndKey && key == options.EndKey)
                {
                    terminatingKey = key;
                    if (digits.Length < options.MinDigits)
                    {
                        invalid = true;
                    }

                    if (overflowed)
                    {
                        invalid = true;
                    }

                    break;
                }

                if (!options.AllowedDigits.Contains(key))
                {
                    _ignoredKeysTotal++;
                    result.IgnoredKeyCount = _ignoredKeysTotal;
                    _log.Info($"[{_callId}] key ignored (not in allowedDigits). Total ignored keys so far: {_ignoredKeysTotal}.");
                    continue;
                }

                if (digits.Length >= options.MaxDigits)
                {
                    // More than max: invalid at once. Further digits are ignored until end key or timeout.
                    overflowed = true;
                    invalid = true;
                    continue;
                }

                digits.Append(key);
                haveAnyDigit = true;
                // Reset the deadline only for an accepted digit.
                _waitDeadline = _time.GetUtcNow() + TimeSpan.FromSeconds(options.InterDigitTimeoutSeconds);

                if (options.CompleteAtMaxDigits && options.HasEndKey && digits.Length >= options.MaxDigits)
                {
                    // Fixed-length code: complete now, then wait a short grace period for a
                    // trailing end key and consume it so it does not leak into the next step.
                    terminatingKey = '\0';
                    var graceMs = options.EndKeyGraceMilliseconds > 0 ? options.EndKeyGraceMilliseconds : 1000;
                    var graceDeadline = _time.GetUtcNow().AddMilliseconds(graceMs);
                    while (_time.GetUtcNow() < graceDeadline)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            callEnded = true;
                            break;
                        }

                        var remaining = graceDeadline - _time.GetUtcNow();
                        if (remaining <= TimeSpan.Zero)
                        {
                            break;
                        }

                        var slice = remaining < TimeSpan.FromMilliseconds(50)
                            ? remaining
                            : TimeSpan.FromMilliseconds(50);

                        try
                        {
                            var graceKey = await _keys.WaitAsync(slice, cancellationToken).ConfigureAwait(false);
                            if (graceKey == options.EndKey)
                            {
                                terminatingKey = graceKey;
                                break;
                            }

                            _ignoredKeysTotal++;
                            result.IgnoredKeyCount = _ignoredKeysTotal;
                            var valuePart = _logKeyValues ? $" Key: {graceKey}." : "";
                            _log.Info($"[{_callId}] key ignored during end-key grace period. Total ignored keys so far: {_ignoredKeysTotal}.{valuePart}");
                        }
                        catch (TimeoutException)
                        {
                            // Slice expired: loop and recompute the remaining time.
                        }
                        catch (OperationCanceledException)
                        {
                            callEnded = true;
                            break;
                        }
                    }

                    break;
                }

                if (!options.HasEndKey && digits.Length >= options.MaxDigits)
                {
                    // No end key: success as soon as maxDigits digits are in.
                    break;
                }
            }

            var attemptElapsed = _time.GetUtcNow() - attemptStart;
            string attemptOutcome;

            if (callEnded)
            {
                attemptOutcome = "CallEnded";
            }
            else if (noInput)
            {
                attemptOutcome = "NoInput";
            }
            else if (overflowed || invalid)
            {
                attemptOutcome = "Invalid";
            }
            else if (timedOut)
            {
                if (!options.HasEndKey && digits.Length >= options.MinDigits)
                {
                    attemptOutcome = "Success";
                }
                else
                {
                    attemptOutcome = "Timeout";
                }
            }
            else
            {
                attemptOutcome = "Success";
            }

            // Success with no end key on timeout: terminating key stays '\0'.
            if (attemptOutcome == "Success" && options.HasEndKey && terminatingKey == '\0' && digits.Length > 0 && !timedOut)
            {
                // reached maxDigits with an end key? no: with end key success only on end key.
            }

            // If timed out with success (no end key, enough digits), mark terminating key none.
            if (attemptOutcome == "Success" && timedOut)
            {
                terminatingKey = '\0';
            }

            result.Attempts.Add(new DigitAttemptResult
            {
                Attempt = attempt,
                Outcome = attemptOutcome,
                DigitCount = digits.Length,
                Elapsed = attemptElapsed,
            });

            _log.Info(
                $"[{_callId}] attempt {attempt} ended: outcome {attemptOutcome}, digits {digits.Length}, elapsed {attemptElapsed.TotalSeconds:F2}s.");

            if (attemptOutcome == "CallEnded")
            {
                result.Outcome = DigitCollectorOutcome.CallEnded;
                result.AttemptsUsed = attempt;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                return result;
            }

            if (attemptOutcome == "Success")
            {
                result.Outcome = DigitCollectorOutcome.Success;
                result.Digits = digits.ToString();
                result.TerminatingKey = terminatingKey;
                result.AttemptsUsed = attempt;
                result.TotalElapsed = _time.GetUtcNow() - totalStart;
                if (_logKeyValues)
                {
                    _log.Info($"[{_callId}] collection result: Success, digits '{result.Digits}', terminating key '{(terminatingKey == '\0' ? "none" : terminatingKey)}'.");
                }
                else
                {
                    _log.Info($"[{_callId}] collection result: Success, {result.Digits.Length} digits, terminating key '{(terminatingKey == '\0' ? "none" : terminatingKey)}'.");
                }

                return result;
            }

            // Failed attempt.
            lastFailure = attemptOutcome;
            result.LastFailureReason = lastFailure;

            // The retry prompt is now played at the start of the next attempt (see above),
            // so there is nothing to do here between attempts.
        }

        // Retries exhausted.
        result.Outcome = DigitCollectorOutcome.RetryLimitReached;
        result.LastFailureReason = lastFailure ?? "NoInput";
        result.AttemptsUsed = attemptsTotal;
        result.TotalElapsed = _time.GetUtcNow() - totalStart;
        _log.Info($"[{_callId}] collection result: RetryLimitReached, last failure {result.LastFailureReason}, attempts {result.AttemptsUsed}.");
        return result;
    }

    private async Task<char> WaitForKeyAsync(CancellationToken cancellationToken, IPromptPlayer player)
    {
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            if (player.IsPaused)
            {
                // Paused: wait in short slices and extend the deadline, so the timer does not run.
                var pauseStart = _time.GetUtcNow();
                await Task.Delay(TimeSpan.FromMilliseconds(50), _time, cancellationToken).ConfigureAwait(false);
                _waitDeadline += _time.GetUtcNow() - pauseStart;
                continue;
            }

            var remaining = _waitDeadline - _time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("no key arrived within the timeout");
            }

            var slice = remaining < TimeSpan.FromMilliseconds(50)
                ? remaining
                : TimeSpan.FromMilliseconds(50);

            try
            {
                return await _keys.WaitAsync(slice, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Slice expired: loop and recompute the remaining time.
            }
        }
    }
}
