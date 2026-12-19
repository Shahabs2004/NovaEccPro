using NovaIvr.Data;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

internal sealed class FakeWorkflowStore : IWorkflowStore
{
    public PublishedWorkflow? Published { get; set; }
    public bool Exists { get; set; } = true;
    public bool SchemaOk { get; set; } = true;
    public Exception? ThrowOnAccess { get; set; }

    public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(Published);
    }

    public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(Exists);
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
}