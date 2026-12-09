using NovaIvr.Workflow;

namespace NovaIvr.Workflow.Tests;

/// <summary>A call channel that plays nothing and gives scripted digits. Invented values only.</summary>
internal sealed class FakeCallChannel : ICallChannel
{
    private readonly object _sync = new();
    private readonly Queue<DigitsResult> _digits = new();
    private readonly List<string> _playedAudio = new();
    private readonly List<DigitsRequest> _collectRequests = new();

    public string CallId { get; set; } = "call-1";

    public string? CallerId { get; set; } = "0101";

    public string? CalledNumber { get; set; } = "2000";

    public bool Blacklisted { get; set; }

    /// <summary>Called for each PlayAsync. Throw OperationCanceledException to act a caller hang-up.</summary>
    public Func<string, Task>? OnPlay { get; set; }

    /// <summary>When set, CollectDigitsAsync waits for it before it answers.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public IReadOnlyList<string> PlayedAudio
    {
        get { lock (_sync) { return _playedAudio.ToArray(); } }
    }

    public IReadOnlyList<DigitsRequest> CollectRequests
    {
        get { lock (_sync) { return _collectRequests.ToArray(); } }
    }

    public FakeCallChannel ReturnDigits(params string[] digitsPerAttempt)
    {
        foreach (var digits in digitsPerAttempt)
        {
            _digits.Enqueue(DigitsResult.Received(digits));
        }

        return this;
    }

    public FakeCallChannel ReturnTimeouts(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _digits.Enqueue(DigitsResult.TimedOut());
        }

        return this;
    }

    public FakeCallChannel ReturnHangUp()
    {
        _digits.Enqueue(DigitsResult.CallerHungUp());
        return this;
    }

    public Task PlayAsync(string audioName, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _playedAudio.Add(audioName);
        }

        return OnPlay != null ? OnPlay(audioName) : Task.CompletedTask;
    }

    public async Task<DigitsResult> CollectDigitsAsync(DigitsRequest request, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _collectRequests.Add(request);
        }

        if (Gate != null)
        {
            await Gate.Task.ConfigureAwait(false);
        }

        lock (_sync)
        {
            return _digits.Count > 0 ? _digits.Dequeue() : DigitsResult.TimedOut();
        }
    }

    public Task<bool> IsBlacklistedAsync(string? callerId, CancellationToken cancellationToken)
        => Task.FromResult(Blacklisted);
}
