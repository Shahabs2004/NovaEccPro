using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>One immutable snapshot of the active workflow: definition and published identity together.</summary>
public sealed record EngineWorkflowSnapshot(
    Workflow.WorkflowDefinition Workflow,
    EnginePublishedWorkflow? Published,
    IReadOnlyDictionary<string, string>? RouteMap = null,
    IReadOnlyDictionary<string, Workflow.WorkflowDefinition>? Workflows = null,
    IReadOnlyDictionary<string, EnginePublishedWorkflow>? PublishedWorkflows = null)
{
    /// <summary>Called number -> workflow name.</summary>
    public IReadOnlyDictionary<string, string> Routes => RouteMap ?? EmptyStringMap;

    /// <summary>Alias for <see cref="Routes"/>.</summary>
    public IReadOnlyDictionary<string, string> EntryPoints => Routes;

    /// <summary>Alias for <see cref="Routes"/>.</summary>
    public IReadOnlyDictionary<string, string> EntryPointMap => Routes;

    /// <summary>Workflow name -> definition.</summary>
    public IReadOnlyDictionary<string, Workflow.WorkflowDefinition> WorkflowsByName =>
        Workflows ?? EmptyWorkflowMap;

    /// <summary>Alias for <see cref="WorkflowsByName"/>.</summary>
    public IReadOnlyDictionary<string, Workflow.WorkflowDefinition> WorkflowMap => WorkflowsByName;

    /// <summary>Workflow name -> published identity.</summary>
    public IReadOnlyDictionary<string, EnginePublishedWorkflow> PublishedByName =>
        PublishedWorkflows ?? EmptyPublishedMap;

    /// <summary>Alias for <see cref="PublishedByName"/>.</summary>
    public IReadOnlyDictionary<string, EnginePublishedWorkflow> PublishedWorkflowsByName => PublishedByName;

    private static readonly IReadOnlyDictionary<string, string> EmptyStringMap =
        new Dictionary<string, string>();

    private static readonly IReadOnlyDictionary<string, Workflow.WorkflowDefinition> EmptyWorkflowMap =
        new Dictionary<string, Workflow.WorkflowDefinition>();

    private static readonly IReadOnlyDictionary<string, EnginePublishedWorkflow> EmptyPublishedMap =
        new Dictionary<string, EnginePublishedWorkflow>();
}
