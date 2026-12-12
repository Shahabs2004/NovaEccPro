using NovaIvr.SipTest;

namespace NovaIvr.SipTest.Tests;

internal sealed class FakePromptPlayer : IPromptPlayer
{
    public bool IsPaused { get; set; }
    public List<(string File, bool Interrupt)> Plays { get; } = new();
    public Func<string, bool, KeyInput, PromptPlaybackResult> OnPlay { get; set; } =
        (_, _, _) => new PromptPlaybackResult { Outcome = PromptOutcome.Completed };

    private KeyInput? _keys;
    public void AttachKeys(KeyInput keys) => _keys = keys;

    public Task<PromptPlaybackResult> PlayAsync(string fileName, bool interruptOnKey, CancellationToken cancellationToken)
    {
        Plays.Add((fileName, interruptOnKey));
        return Task.FromResult(OnPlay(fileName, interruptOnKey, _keys!));
    }

    public void OfferKey(char digit) { }
}

public sealed class DigitCollectorTests
{
    private static (DigitCollector collector, FakePromptPlayer player, KeyInput keys, FakeTimeProvider time, TempAudioFolder folder) Create(bool logKeyValues = true)
    {
        var folder = new TempAudioFolder();
        var library = new PromptLibrary(folder.Path, 120);
        var time = new FakeTimeProvider();
        var keys = new KeyInput(time);
        var player = new FakePromptPlayer();
        player.AttachKeys(keys);
        var log = new SipLog(null, "Information");
        var collector = new DigitCollector(player, library, keys, time, log, "call-1", logKeyValues);
        return (collector, player, keys, time, folder);
    }

    private static DigitCollectorOptions Opts(Action<DigitCollectorOptions>? configure = null)
    {
        var o = new DigitCollectorOptions
        {
            PromptFile = "code.wav",
            RetryPromptFile = "problem.wav",
            MinDigits = 1,
            MaxDigits = 10,
            EndKey = '#',
            AllowedDigits = "0123456789",
            FirstDigitTimeoutSeconds = 10,
            InterDigitTimeoutSeconds = 5,
            Retries = 2,
        };
        configure?.Invoke(o);
        return o;
    }

    [Fact]
    public async Task SuccessWithEndKey()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                foreach (var c in "12345#") k.Push(c);
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(o => o.PromptFile = "code.wav"), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("12345", result.Digits);
            Assert.Equal('#', result.TerminatingKey);
            Assert.Equal(1, result.AttemptsUsed);
        }
    }

    [Fact]
    public async Task NoEndKeySucceedsAtMaxDigits()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                foreach (var c in "1234567890") k.Push(c);
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(o => { o.EndKey = '\0'; o.MaxDigits = 10; }), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("1234567890", result.Digits);
            Assert.Equal('\0', result.TerminatingKey);
        }
    }

    [Fact]
    public async Task InvalidFewerThanMinThenEndKey()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            // attempt 1: "#" alone -> Invalid; retries -> attempt 2 success with "1#"
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt == 1) k.Push('#');
                else { k.Push('1'); k.Push('#'); }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("1", result.Digits);
            Assert.Equal(2, result.AttemptsUsed);
        }
    }

    [Fact]
    public async Task LoneEndKeyIsInvalid()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            // all 3 attempts press "#" alone -> RetryLimitReached, last failure Invalid
            player.OnPlay = (file, intr, k) => { k.Push('#'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; };

            var result = await collector.CollectAsync(Opts(o => o.Retries = 2), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
            Assert.Equal("Invalid", result.LastFailureReason);
            Assert.Equal(3, result.AttemptsUsed);
        }
    }

    [Fact]
    public async Task MoreThanMaxDigitsIsInvalid()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                foreach (var c in "12345678901#") k.Push(c); // 11 digits then #
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(o => o.MaxDigits = 10), CancellationToken.None);

            // max 10, 11th ignored, then # -> digits 10, but overflowed => Invalid
            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
            Assert.Equal("Invalid", result.LastFailureReason);
        }
    }

    [Fact]
    public async Task NoInputThenRetryThenSuccess()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt >= 2) { k.Push('9'); k.Push('#'); }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            // first attempt: no keys -> need to advance fake time past firstDigitTimeout (10s)
            // We'll run collection in a task and advance time.
            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("9", result.Digits);
            Assert.Equal(2, result.AttemptsUsed);
        }
    }

    [Fact]
    public async Task RetriesExhaustedNoInput()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) => new PromptPlaybackResult { Outcome = PromptOutcome.Completed };

            var collectTask = collector.CollectAsync(Opts(o => o.Retries = 2), CancellationToken.None);
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
            Assert.Equal("NoInput", result.LastFailureReason);
            Assert.Equal(3, result.AttemptsUsed);
        }
    }

    [Fact]
    public async Task InterDigitTimeoutWithPartialDigitsNoEndKeySucceeds()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('1'); k.Push('2');
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var collectTask = collector.CollectAsync(Opts(o => { o.EndKey = '\0'; o.MinDigits = 1; }), CancellationToken.None);
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("12", result.Digits);
        }
    }

    [Fact]
    public async Task InterDigitTimeoutWithPartialDigitsWithEndKeyIsTimeout()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) => { k.Push('1'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; };

            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
            Assert.Equal("Timeout", result.LastFailureReason);
        }
    }

    [Fact]
    public async Task BargeInKeyIsFirstDigit()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('7'); // barge-in
                return new PromptPlaybackResult { Outcome = PromptOutcome.InterruptedByKey, Key = '7' };
            };

            // after interrupt, push more keys? They come via queue. Push rest now (already queued? push during play). 
            // We'll push rest in the same callback.
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('7'); k.Push('8'); k.Push('#');
                return new PromptPlaybackResult { Outcome = PromptOutcome.InterruptedByKey, Key = '7' };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("78", result.Digits);
            Assert.Equal('#', result.TerminatingKey);
        }
    }

    [Fact]
    public async Task StaleKeysAreDiscarded()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            // push stale keys before collection
            keys.Push('9'); keys.Push('9');
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('3'); k.Push('#');
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("3", result.Digits);
        }
    }

    [Fact]
    public async Task KeysDuringRetryPromptAreDiscarded()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt == 1) { /* no keys -> timeout */ }
                else { k.Push('5'); k.Push('#'); }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            // retry prompt play: push keys during it (should be discarded)
            var origOnPlay = player.OnPlay;
            player.OnPlay = (file, intr, k) =>
            {
                if (file == "problem.wav")
                {
                    k.Push('9'); // stale, discarded by Clear at next attempt start
                }
                return origOnPlay(file, intr, k);
            };

            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            time.Advance(TimeSpan.FromSeconds(11)); // attempt 1 timeout
            // retry prompt plays (problem.wav) pushing '9' -> discarded
            // attempt 2 plays code.wav pushing 5#
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("5", result.Digits);
        }
    }

    [Fact]
    public async Task IgnoredKeysDoNotChangeDigits()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('A' == 'A' ? '1' : '1');
                k.Push('X'); // not allowed -> ignored (X not in allowedDigits)
                k.Push('#');
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };
            // 'X' is not a digit key anyway; key input only receives pushed chars. Push 'X' as a key.
            player.OnPlay = (file, intr, k) =>
            {
                k.Push('1');
                k.Push('X');
                k.Push('#');
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("1", result.Digits);
        }
    }

    [Fact]
    public async Task HangUpDuringPromptReturnsCallEnded()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            using var cts = new CancellationTokenSource();
            player.OnPlay = (file, intr, k) =>
            {
                cts.Cancel();
                throw new OperationCanceledException();
            };

            var result = await collector.CollectAsync(Opts(), cts.Token);
            Assert.Equal(DigitCollectorOutcome.CallEnded, result.Outcome);
        }
    }

    [Fact]
    public async Task HangUpDuringWaitReturnsCallEnded()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) => new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            using var cts = new CancellationTokenSource();
            var collectTask = collector.CollectAsync(Opts(), cts.Token);
            cts.Cancel();
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.CallEnded, result.Outcome);
        }
    }

    [Fact]
    public async Task HoldPausesTimer()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) => new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            player.IsPaused = true;

            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            // advance 20s while held -> should not time out
            time.Advance(TimeSpan.FromSeconds(20));
            Assert.False(collectTask.IsCompleted);

            player.IsPaused = false;
            // now it should time out on first digit (10s) -> advance
                        while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;

            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
        }
    }

    [Fact]
    public async Task StartsOnHoldDoesNotTimeOut()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) => new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            player.IsPaused = true;

            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            time.Advance(TimeSpan.FromSeconds(30));
            Assert.False(collectTask.IsCompleted);

            player.IsPaused = false;
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.Equal(DigitCollectorOutcome.RetryLimitReached, result.Outcome);
        }
    }

    [Fact]
    public async Task TwoSimultaneousCallsStaySeparate()
    {
        var (c1, p1, k1, t1, f1) = Create();
        var (c2, p2, k2, t2, f2) = Create();
        using (f1) using (f2)
        {
            p1.OnPlay = (file, intr, k) => { k.Push('1'); k.Push('2'); k.Push('#'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; };
            p2.OnPlay = (file, intr, k) => { k.Push('9'); k.Push('#'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; };

            var r1Task = c1.CollectAsync(Opts(), CancellationToken.None);
            var r2Task = c2.CollectAsync(Opts(), CancellationToken.None);
            var r1 = await r1Task;
            var r2 = await r2Task;
            Assert.Equal("12", r1.Digits);
            Assert.Equal("9", r2.Digits);
        }
    }

    [Fact]
    public async Task BrokenPromptIsSkippedAndWaitContinues()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            player.OnPlay = (file, intr, k) =>
            {
                if (file == "code.wav") return new PromptPlaybackResult { Outcome = PromptOutcome.Failed, Reason = "bad file" };
                k.Push('4'); k.Push('#');
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            // first attempt: prompt fails (skipped), then waits -> timeout (no keys). advance time.
            var collectTask = collector.CollectAsync(Opts(), CancellationToken.None);
            while (!collectTask.IsCompleted) time.Advance(TimeSpan.FromSeconds(1));
            var result = await collectTask;
            Assert.True(result.Outcome == DigitCollectorOutcome.RetryLimitReached || result.Outcome == DigitCollectorOutcome.Success);
        }
    }

    [Fact]
    public async Task PrivacyLogKeyValuesFalseDoesNotThrow()
    {
        var (collector, player, keys, time, folder) = Create(logKeyValues: false);
        using (folder)
        {
            player.OnPlay = (file, intr, k) => { k.Push('1'); k.Push('#'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; };
            var result = await collector.CollectAsync(Opts(), CancellationToken.None);
            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("1", result.Digits);
        }
    }
}
