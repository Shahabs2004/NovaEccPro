using System.Collections.Concurrent;

namespace NovaIvr.Telephony;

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

    /// <summary>Removes every key that has not been consumed yet and returns them.</summary>
    IReadOnlyList<char> Clear();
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
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, _timeProvider, delayCts.Token);

        var finished = await Task.WhenAny(completion.Task, delay).ConfigureAwait(false);

        lock (_sync)
        {
            // 1. A key won the race: return it and cancel the delay timer.
            if (completion.Task.IsCompletedSuccessfully)
            {
                if (_waiter == completion)
                {
                    _waiter = null;
                }

                delayCts.Cancel();
                return completion.Task.Result;
            }

            // 2. No key, but the caller cancelled: report cancellation, not a timeout.
            if (cancellationToken.IsCancellationRequested)
            {
                if (_waiter == completion)
                {
                    _waiter = null;
                }

                throw new OperationCanceledException(cancellationToken);
            }

            // 3. A real timeout.
            if (_waiter == completion)
            {
                _waiter = null;
            }

            delayCts.Cancel();
            throw new TimeoutException("no key arrived within the timeout");
        }
    }

    public IReadOnlyList<char> Clear()
    {
        lock (_sync)
        {
            var removed = _queue.ToArray();
            _queue.Clear();
            return removed;
        }
    }
}
