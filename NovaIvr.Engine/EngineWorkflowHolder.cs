using System.Threading;

namespace NovaIvr.Engine;

/// <summary>
/// Holds the currently active workflow snapshot. Reads are a single volatile field read; swaps use
/// Interlocked.Exchange so a call that takes one snapshot keeps it for its whole lifetime.
/// </summary>
public sealed class EngineWorkflowHolder
{
    private EngineWorkflowSnapshot _current;

    public EngineWorkflowHolder(EngineWorkflowSnapshot initial)
    {
        _current = initial ?? throw new ArgumentNullException(nameof(initial));
    }

    /// <summary>The active snapshot. A single volatile read, no lock.</summary>
    public EngineWorkflowSnapshot Current => Volatile.Read(ref _current);

    /// <summary>Atomically replaces the active snapshot and returns the previous one.</summary>
    public EngineWorkflowSnapshot Swap(EngineWorkflowSnapshot next)
    {
        if (next is null) throw new ArgumentNullException(nameof(next));
        return Interlocked.Exchange(ref _current, next);
    }
}
