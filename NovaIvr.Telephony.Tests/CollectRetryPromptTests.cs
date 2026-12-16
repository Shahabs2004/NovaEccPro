using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class CollectRetryPromptTests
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
    public async Task R1RetryAttemptPlaysOnlyRetryFile()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt == 1) { k.Push('#'); }
                else { k.Push('5'); k.Push('#'); }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("5", result.Digits);
            Assert.Equal(new[] { "code.wav", "problem.wav" }, player.Plays.Select(p => p.File).ToArray());
            Assert.True(player.Plays[1].Interrupt);
        }
    }

    [Fact]
    public async Task R2KeyDuringRetryPromptInterruptsAndCountsAsFirstDigit()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt == 1) { k.Push('#'); return new PromptPlaybackResult { Outcome = PromptOutcome.Completed }; }
                if (file == "problem.wav")
                {
                    k.Push('1'); k.Push('#');
                    return new PromptPlaybackResult { Outcome = PromptOutcome.InterruptedByKey, Key = '1' };
                }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("1", result.Digits);
            Assert.Equal(new[] { "code.wav", "problem.wav" }, player.Plays.Select(p => p.File).ToArray());
        }
    }

    [Fact]
    public async Task R3NoRetryPromptPlaysNormalPromptOnRetry()
    {
        var (collector, player, keys, time, folder) = Create();
        using (folder)
        {
            var attempt = 0;
            player.OnPlay = (file, intr, k) =>
            {
                attempt++;
                if (attempt == 1) { k.Push('#'); }
                else { k.Push('7'); k.Push('#'); }
                return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
            };

            var result = await collector.CollectAsync(Opts(o => o.RetryPromptFile = null), CancellationToken.None);

            Assert.Equal(DigitCollectorOutcome.Success, result.Outcome);
            Assert.Equal("7", result.Digits);
            Assert.Equal(new[] { "code.wav", "code.wav" }, player.Plays.Select(p => p.File).ToArray());
        }
    }
}