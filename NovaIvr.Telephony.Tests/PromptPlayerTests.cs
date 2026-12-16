using NovaIvr.Telephony;
using Xunit.Abstractions;

namespace NovaIvr.Telephony.Tests;

/// <summary>
/// The player against a fake call. No network: the sink records every frame it is given.
/// </summary>
public sealed class PromptPlayerTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly TempAudioFolder _folder = new();

    public PromptPlayerTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _folder.Dispose();

    private PromptPlayer CreatePlayer(FakePromptSink sink) => new(new PromptLibrary(_folder.Path, 120), sink);

    [Fact]
    public async Task ATwoSecondPromptSendsAbout100FramesWithoutGaps()
    {
        _folder.WriteWave("two-seconds.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 2.0, 440), 8000, 1));
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);

        var result = await player.PlayAsync("two-seconds.wav", interruptOnKey: false, CancellationToken.None);

        _output.WriteLine(
            $"frames={result.FramesSent}, elapsed={result.Elapsed.TotalMilliseconds:F0} ms, " +
            $"max timing error={result.MaxTimingErrorMilliseconds:F1} ms, " +
            $"average timing error={result.AverageTimingErrorMilliseconds:F1} ms");

        Assert.Equal(PromptOutcome.Completed, result.Outcome);
        Assert.InRange(result.FramesSent, 97, 103);

        var frames = sink.Frames;
        Assert.InRange(frames.Count, 97, 103);
        Assert.True(frames[0].Marker, "The first frame of a prompt has no marker bit.");
        Assert.All(frames.Skip(1), frame => Assert.False(frame.Marker));

        for (var i = 1; i < frames.Count; i++)
        {
            Assert.Equal(frames[i - 1].Offset + PromptPlayer.SamplesPerFrame, frames[i].Offset);
            Assert.Equal(PromptPlayer.SamplesPerFrame, frames[i].Count);
        }
    }

    [Fact]
    public async Task AKeyStopsThePlaybackWithinTwoFramesWhenInterruptOnKeyIsTrue()
    {
        _folder.WriteWave("three-seconds.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 3.0, 440), 8000, 1));
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);

        var playback = player.PlayAsync("three-seconds.wav", interruptOnKey: true, CancellationToken.None);
        await Task.Delay(400);
        var framesBeforeKey = sink.Count;
        player.OfferKey('5');

        var result = await playback;

        _output.WriteLine($"frames before the key={framesBeforeKey}, frames sent={result.FramesSent}");

        Assert.Equal(PromptOutcome.InterruptedByKey, result.Outcome);
        Assert.Equal('5', result.Key);
        Assert.InRange(result.FramesSent, framesBeforeKey, framesBeforeKey + 2);
    }

    [Fact]
    public async Task AKeyDoesNotStopThePlaybackWhenInterruptOnKeyIsFalse()
    {
        _folder.WriteWave("one-second.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 1.0, 440), 8000, 1));
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);

        var playback = player.PlayAsync("one-second.wav", interruptOnKey: false, CancellationToken.None);
        await Task.Delay(250);
        player.OfferKey('7');

        var result = await playback;

        Assert.Equal(PromptOutcome.Completed, result.Outcome);
        Assert.Equal(50, result.FramesSent);
    }

    [Fact]
    public async Task CancellationDuringThePlaybackEndsItAsCallEnded()
    {
        _folder.WriteWave("three-seconds.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 3.0, 440), 8000, 1));
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);
        using var cts = new CancellationTokenSource();

        var playback = player.PlayAsync("three-seconds.wav", interruptOnKey: false, cts.Token);
        await Task.Delay(300);
        cts.Cancel();

        var result = await playback;

        Assert.Equal(PromptOutcome.CallEnded, result.Outcome);
        Assert.InRange(result.FramesSent, 1, 149);
    }

    [Fact]
    public async Task APauseSendsNoFramesAndResumeContinuesFromTheSamePosition()
    {
        _folder.WriteWave("one-second.wav", TestWav.Build16Bit(TestWav.Sine(8000, 1, 1.0, 440), 8000, 1));
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);

        var playback = player.PlayAsync("one-second.wav", interruptOnKey: false, CancellationToken.None);
        await Task.Delay(200);
        player.IsPaused = true;
        await Task.Delay(150);
        var framesWhilePaused = sink.Count;
        await Task.Delay(300);

        Assert.Equal(framesWhilePaused, sink.Count);

        player.IsPaused = false;
        var result = await playback;

        _output.WriteLine(
            $"frames while paused={framesWhilePaused}, frames sent={result.FramesSent}, " +
            $"elapsed={result.Elapsed.TotalMilliseconds:F0} ms");

        Assert.Equal(PromptOutcome.Completed, result.Outcome);
        Assert.Equal(50, result.FramesSent);
        Assert.True(result.Elapsed.TotalMilliseconds >= 900, "The paused time was not counted, so the frames were sent in a burst.");
        Assert.Equal(0, sink.Frames[0].Offset);
        Assert.Equal(49 * PromptPlayer.SamplesPerFrame, sink.Frames[^1].Offset);
    }

    [Fact]
    public async Task AMissingFileFailsWithTheReason()
    {
        var sink = new FakePromptSink();
        var player = CreatePlayer(sink);

        var result = await player.PlayAsync("missing.wav", interruptOnKey: false, CancellationToken.None);

        Assert.Equal(PromptOutcome.Failed, result.Outcome);
        Assert.Contains("missing.wav", result.Reason);
        Assert.Equal(0, result.FramesSent);
        Assert.Empty(sink.Frames);
    }

    [Fact]
    public async Task TwoPlayersPlayDifferentFilesWithoutMixingThem()
    {
        var first = new short[8000];
        Array.Fill(first, (short)1000);
        var second = new short[8000];
        Array.Fill(second, (short)-1000);
        _folder.WriteWave("first.wav", TestWav.Build16Bit(first, 8000, 1));
        _folder.WriteWave("second.wav", TestWav.Build16Bit(second, 8000, 1));

        var sinkA = new FakePromptSink();
        var sinkB = new FakePromptSink();
        var playerA = CreatePlayer(sinkA);
        var playerB = CreatePlayer(sinkB);

        var results = await Task.WhenAll(
            playerA.PlayAsync("first.wav", interruptOnKey: false, CancellationToken.None),
            playerB.PlayAsync("second.wav", interruptOnKey: false, CancellationToken.None));

        Assert.All(results, result => Assert.Equal(PromptOutcome.Completed, result.Outcome));
        Assert.Equal(50, results[0].FramesSent);
        Assert.Equal(50, results[1].FramesSent);
        Assert.All(sinkA.Frames, frame => Assert.Equal(1000, frame.FirstSample));
        Assert.All(sinkB.Frames, frame => Assert.Equal(-1000, frame.FirstSample));
    }
}

/// <summary>A fake call: it records every frame the player sends.</summary>
internal sealed class FakePromptSink : IPromptMediaSink
{
    private readonly object _sync = new();
    private readonly List<Frame> _frames = new();

    public byte PayloadType => 0;

    public IReadOnlyList<Frame> Frames
    {
        get { lock (_sync) { return _frames.ToArray(); } }
    }

    public int Count
    {
        get { lock (_sync) { return _frames.Count; } }
    }

    public void SendPromptFrame(short[] samples, int offset, int count, bool marker)
    {
        lock (_sync)
        {
            _frames.Add(new Frame(offset, count, marker, samples[offset]));
        }
    }

    public readonly record struct Frame(int Offset, int Count, bool Marker, short FirstSample);
}
