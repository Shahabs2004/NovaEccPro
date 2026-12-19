using NovaIvr.Data.Entities;
using NovaIvr.Workflow;

namespace NovaIvr.Data;

/// <summary>
/// The small part of the IVR store that the engine needs at startup: loading one published
/// workflow by name. The SQL store and the in-memory test fake share this contract.
/// </summary>
public interface IWorkflowStore
{
    /// <summary>Returns the latest published version of the workflow with this name, or null when
    /// the workflow does not exist or has no published version.</summary>
    Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Returns only the latest published version NUMBER of the workflow with this name,
    /// or null when the workflow does not exist or has no published version. Used for cheap polling.</summary>
    Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>True when a workflow with this name exists (published or not).</summary>
    Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>True when the database has the schema this engine build expects.</summary>
    Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default);

    /// <summary>True when the trimmed number is in the blacklist. Null or empty is never blacklisted.</summary>
    Task<bool> IsBlacklistedAsync(string? number, CancellationToken cancellationToken = default);

    /// <summary>The entry points, ordered by called number, with their workflow names and enabled flags.</summary>
    Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default);
}