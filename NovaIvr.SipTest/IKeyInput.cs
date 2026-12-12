using System.Collections.Concurrent;

namespace NovaIvr.SipTest;

/// <summary>
/// One call's keypad input. The RTP receive path pushes each decoded key into it once.
/// Consumers wait for the next key with a timeout and a cancellation token. It can be cleared
/// of stale keys. Thread-safe: keys arrive on the receive thread, consumers run on async code.
/// </summary>
public interface IKeyInput
{
    /// <summary>Pushes one decoded key. Called from the RTP receive path.</summary>
    void Push(char key);

    /// <summary>Waits for the next key. Throws <see cref="TimeoutException"/> on timeout and
    /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> fires.</summary>
    Task<char> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Removes every key that has not been consumed yet.</summary>
    void Clear();
}

/// <summary>The normal implementation, backed by a queue and a completion source per waiter.</summary>
public sealed class KeyInput : IKeyInput
{
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly Queue<char> _queue = new();
    private TaskCompletionSource<char>? _waiter;

    public KeyInput(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Push(char key)
    {
        lock (_sync)
        {
            if (_waiter is not null)
            {
                var waiter = _waiter;
                _waiter = null;
                waiter.TrySetResult(key);
                return;
            }

            _queue.Enqueue(key);
        }
    }

    public async Task<char> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_queue.Count > 0)
            {
                return _queue.Dequeue();
            }
        }

        var completion = new TaskCompletionSource<char>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _waiter = completion;
        }

        using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        var delay = Task.Delay(timeout, _timeProvider, cancellationToken);

        var finished = await Task.WhenAny(completion.Task, delay).ConfigureAwait(false);
        if (finished == delay)
        {
            lock (_sync)
            {
                if (_waiter == completion)
                {
                    _waiter = null;
                }
            }

            throw new TimeoutException("no key arrived within the timeout");
        }

        lock (_sync)
        {
            if (_waiter == completion)
            {
                _waiter = null;
            }
        }

        return await completion.Task.ConfigureAwait(false);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _queue.Clear();
        }
    }
}
