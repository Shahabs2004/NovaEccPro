using System.Diagnostics;

namespace NovaIvr.Telephony;

/// <summary>
/// Sends frames on a fixed clock. Each frame is due one period after the one before it, so the
/// delay errors of Task.Delay do not add up. <see cref="Reset"/> moves the reference time to now,
/// which a pause needs: the frames of a pause are never sent in a burst.
/// </summary>
internal sealed class FramePacer
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TimeSpan _period;
    private TimeSpan _due;

    public FramePacer(TimeSpan period) => _period = period;

    /// <summary>Waits until the next frame is due. Returns how late it is, in milliseconds.</summary>
    public async Task<double> WaitForNextFrameAsync(CancellationToken cancellationToken)
    {
        _due += _period;
        var late = _clock.Elapsed - _due;
        if (late < TimeSpan.Zero)
        {
            await Task.Delay(_due - _clock.Elapsed, cancellationToken).ConfigureAwait(false);
            late = _clock.Elapsed - _due;
        }

        return Math.Max(0, late.TotalMilliseconds);
    }

    public void Reset() => _due = _clock.Elapsed;
}

/// <summary>
/// Plays one prompt into the media stream of a call. 160 samples per frame, one frame every 20 ms,
/// scheduled against a <see cref="Stopwatch"/>. The player knows nothing about SIP: it needs only
/// <see cref="IPromptMediaSink"/>, so a later step can reuse it with a fake call.
/// </summary>
public sealed class PromptPlayer : IPromptPlayer
{
    public const int SamplesPerFrame = PromptAudio.SamplesPerFrame;
    public const int FrameMilliseconds = 20;

    private static readonly TimeSpan FramePeriod = TimeSpan.FromMilliseconds(FrameMilliseconds);

    private readonly PromptLibrary _library;
    private readonly IPromptMediaSink _sink;
    private readonly object _keySync = new();
    private char _pendingKey;

    public PromptPlayer(PromptLibrary library, IPromptMediaSink sink)
    {
        _library = library;
        _sink = sink;
    }

    public bool IsPaused { get; set; }

    /// <summary>Gives a key that arrived during the playback. Only the first key is kept.</summary>
    public void OfferKey(char digit)
    {
        lock (_keySync)
        {
            if (_pendingKey == '\0')
            {
                _pendingKey = digit;
            }
        }
    }

    public async Task<PromptPlaybackResult> PlayAsync(string fileName, bool interruptOnKey, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        lock (_keySync)
        {
            _pendingKey = '\0';
        }

        PromptAudio audio;
        try
        {
            audio = _library.Load(fileName);
        }
        catch (PromptAudioException ex)
        {
            return new PromptPlaybackResult
            {
                Outcome = PromptOutcome.Failed,
                Reason = ex.Message,
                Elapsed = started.Elapsed,
            };
        }
        catch (Exception ex)
        {
            // A prompt must never end a call.
            return new PromptPlaybackResult
            {
                Outcome = PromptOutcome.Failed,
                Reason = $"the prompt '{fileName}' cannot be played: {ex.GetType().Name}: {ex.Message}",
                Elapsed = started.Elapsed,
            };
        }

        var samples = audio.Samples;
        var frameCount = audio.FrameCount;
        short[]? paddedLastFrame = null;
        if (samples.Length % SamplesPerFrame != 0)
        {
            paddedLastFrame = new short[SamplesPerFrame];
            var lastOffset = (frameCount - 1) * SamplesPerFrame;
            Array.Copy(samples, lastOffset, paddedLastFrame, 0, samples.Length - lastOffset);
        }

        var pacer = new FramePacer(FramePeriod);
        var framesSent = 0;
        var maxError = 0.0;
        var totalError = 0.0;

        try
        {
            for (var index = 0; index < frameCount; index++)
            {
                // Hold: send nothing, keep the position, and do not catch up after the hold.
                while (IsPaused)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pacer.Reset();
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();

                char key;
                lock (_keySync)
                {
                    key = _pendingKey;
                }

                if (interruptOnKey && key != '\0')
                {
                    return new PromptPlaybackResult
                    {
                        Outcome = PromptOutcome.InterruptedByKey,
                        Key = key,
                        Reason = $"the key '{key}' stopped the prompt",
                        FramesSent = framesSent,
                        Elapsed = started.Elapsed,
                        MaxTimingErrorMilliseconds = maxError,
                        AverageTimingErrorMilliseconds = framesSent > 0 ? totalError / framesSent : 0,
                    };
                }

                var lateness = await pacer.WaitForNextFrameAsync(cancellationToken).ConfigureAwait(false);
                maxError = Math.Max(maxError, lateness);
                totalError += lateness;

                var offset = index * SamplesPerFrame;
                if (offset + SamplesPerFrame <= samples.Length)
                {
                    _sink.SendPromptFrame(samples, offset, SamplesPerFrame, marker: index == 0);
                }
                else
                {
                    _sink.SendPromptFrame(paddedLastFrame!, 0, SamplesPerFrame, marker: index == 0);
                }

                framesSent++;
            }
        }
        catch (OperationCanceledException)
        {
            return new PromptPlaybackResult
            {
                Outcome = PromptOutcome.CallEnded,
                Reason = "the call ended while the prompt was playing",
                FramesSent = framesSent,
                Elapsed = started.Elapsed,
                MaxTimingErrorMilliseconds = maxError,
                AverageTimingErrorMilliseconds = framesSent > 0 ? totalError / framesSent : 0,
            };
        }
        catch (ObjectDisposedException)
        {
            return new PromptPlaybackResult
            {
                Outcome = PromptOutcome.CallEnded,
                Reason = "the call ended while the prompt was playing",
                FramesSent = framesSent,
                Elapsed = started.Elapsed,
            };
        }

        return new PromptPlaybackResult
        {
            Outcome = PromptOutcome.Completed,
            FramesSent = framesSent,
            Elapsed = started.Elapsed,
            MaxTimingErrorMilliseconds = maxError,
            AverageTimingErrorMilliseconds = framesSent > 0 ? totalError / framesSent : 0,
        };
    }
}
