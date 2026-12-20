using NovaIvr.Data;

namespace NovaIvr.Engine;

/// <summary>
/// The small part of <see cref="IvrStore"/> that the route CLI commands need.
/// Internal so tests can replace the SQL store with an in-memory fake without
/// changing the public NovaIvr.Data interfaces.
/// </summary>
internal interface IRouteStore
{
    Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkflowSummary>> ListWorkflowsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default);

    Task SetEntryPointAsync(string calledNumber, int workflowId, bool enabled = true, CancellationToken cancellationToken = default);

    Task<bool> SetEntryPointEnabledAsync(string calledNumber, bool enabled, CancellationToken cancellationToken = default);

    Task<bool> RemoveEntryPointAsync(string calledNumber, CancellationToken cancellationToken = default);
}

/// <summary>Adapter from <see cref="IRouteStore"/> to the SQL <see cref="IvrStore"/>.</summary>
internal sealed class IvrStoreRouteStore : IRouteStore
{
    private readonly IvrStore _store;

    public IvrStoreRouteStore(IvrStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default)
        => _store.HasExpectedSchemaAsync(cancellationToken);

    public Task<IReadOnlyList<WorkflowSummary>> ListWorkflowsAsync(CancellationToken cancellationToken = default)
        => _store.ListWorkflowsAsync(cancellationToken);

    public Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default)
        => _store.ListEntryPointsAsync(cancellationToken);

    public Task SetEntryPointAsync(string calledNumber, int workflowId, bool enabled = true, CancellationToken cancellationToken = default)
        => _store.SetEntryPointAsync(calledNumber, workflowId, enabled, cancellationToken);

    public Task<bool> SetEntryPointEnabledAsync(string calledNumber, bool enabled, CancellationToken cancellationToken = default)
        => _store.SetEntryPointEnabledAsync(calledNumber, enabled, cancellationToken);

    public Task<bool> RemoveEntryPointAsync(string calledNumber, CancellationToken cancellationToken = default)
        => _store.RemoveEntryPointAsync(calledNumber, cancellationToken);
}
