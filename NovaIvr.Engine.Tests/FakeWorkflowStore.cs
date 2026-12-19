using NovaIvr.Data;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

using NovaIvr.Data;

internal sealed class FakeWorkflowStore : IWorkflowStore
{
    public PublishedWorkflow? Published { get; set; }
    public bool Exists { get; set; } = true;
    public bool SchemaOk { get; set; } = true;
    public Exception? ThrowOnAccess { get; set; }
    public int GetPublishedByNameCalls { get; private set; }
    public int GetPublishedVersionNumberCalls { get; private set; }
    public IReadOnlyList<EntryPoint> EntryPoints { get; set; } = Array.Empty<EntryPoint>();

    public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        GetPublishedByNameCalls++;
        return Task.FromResult(Published);
    }

    public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(Exists);
    }

    public Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        GetPublishedVersionNumberCalls++;
        if (!Exists) return Task.FromResult<int?>(null);
        return Task.FromResult(Published?.VersionNumber);
    }

    public Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(SchemaOk);
    }

    public Task<bool> IsBlacklistedAsync(string? number, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(false);
    }

    public Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(EntryPoints);
    }
}