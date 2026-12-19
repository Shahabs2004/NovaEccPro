namespace NovaIvr.Data;

/// <summary>
/// The small part of the IVR store that the engine needs for call data: write the call row at
/// call start, then the end of the call with its variables and events. The SQL store and the
/// in-memory test fake share this contract.
/// </summary>
public interface ICallStore
{
    /// <summary>Writes the call row at call start. Variables and events come with the finish.</summary>
    Task<Guid> StartCallAsync(CallData call, CancellationToken cancellationToken = default);

    /// <summary>Writes the end of the call and its variables and events in one transaction.</summary>
    Task FinishCallAsync(CallData call, CancellationToken cancellationToken = default);

    /// <summary>Writes a whole call with its variables and events in one transaction.</summary>
    Task<Guid> SaveCallAsync(CallData call, CancellationToken cancellationToken = default);
}
