using NovaIvr.Data;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

using NovaIvr.Data;

internal sealed class FakeWorkflowStore : IWorkflowStore, IRouteStore
{
    public IReadOnlyList<WorkflowSummary> Workflows { get; set; } = Array.Empty<WorkflowSummary>();

    public PublishedWorkflow? Published { get; set; }
    public bool Exists { get; set; } = true;
    public bool SchemaOk { get; set; } = true;
    public Dictionary<string, PublishedWorkflow?> PublishedByNameMap { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, bool> ExistsByNameMap { get; } = new(StringComparer.Ordinal);
    public Exception? ThrowOnAccess { get; set; }
    public int GetPublishedByNameCalls { get; private set; }
    public int GetPublishedVersionNumberCalls { get; private set; }
    public IReadOnlyList<EntryPoint> EntryPoints { get; set; } = Array.Empty<EntryPoint>();

    public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        if (PublishedByNameMap.TryGetValue(name, out var mapped))
        {
            return Task.FromResult(mapped);
        }

        GetPublishedByNameCalls++;
        if (ExistsByNameMap.TryGetValue(name, out var exists) && !exists)
        {
            return Task.FromResult<PublishedWorkflow?>(null);
        }

        return Task.FromResult(Published);
    }

    public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        if (ExistsByNameMap.TryGetValue(name, out var exists))
        {
            return Task.FromResult(exists);
        }

        return Task.FromResult(Exists);
    }

    public Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        GetPublishedVersionNumberCalls++;
        if (PublishedByNameMap.TryGetValue(name, out var mappedVersion))
        {
            return Task.FromResult(mappedVersion?.VersionNumber);
        }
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

    public Task<IReadOnlyList<WorkflowSummary>> ListWorkflowsAsync(CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        return Task.FromResult(Workflows);
    }

    public Task SetEntryPointAsync(string calledNumber, int workflowId, bool enabled = true, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        var number = calledNumber?.Trim() ?? "";
        var workflow = Workflows.FirstOrDefault(w => w.Id == workflowId)
            ?? throw new InvalidOperationException($"Workflow {workflowId} does not exist.");
        var list = EntryPoints.ToList();
        var index = list.FindIndex(e => string.Equals(e.CalledNumber, number, StringComparison.Ordinal));
        var entry = new EntryPoint(number, workflowId, workflow.Name, enabled);
        if (index < 0)
        {
            list.Add(entry);
        }
        else
        {
            list[index] = entry;
        }
        EntryPoints = list;
        return Task.CompletedTask;
    }

    public Task<bool> SetEntryPointEnabledAsync(string calledNumber, bool enabled, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        var number = calledNumber?.Trim() ?? "";
        var list = EntryPoints.ToList();
        var index = list.FindIndex(e => string.Equals(e.CalledNumber, number, StringComparison.Ordinal));
        if (index < 0)
        {
            return Task.FromResult(false);
        }
        list[index] = list[index] with { Enabled = enabled };
        EntryPoints = list;
        return Task.FromResult(true);
    }

    public Task<bool> RemoveEntryPointAsync(string calledNumber, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAccess != null) throw ThrowOnAccess;
        var number = calledNumber?.Trim() ?? "";
        var list = EntryPoints.ToList();
        var index = list.FindIndex(e => string.Equals(e.CalledNumber, number, StringComparison.Ordinal));
        if (index < 0)
        {
            return Task.FromResult(false);
        }
        list.RemoveAt(index);
        EntryPoints = list;
        return Task.FromResult(true);
    }
}