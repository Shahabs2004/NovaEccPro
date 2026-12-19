using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>One immutable snapshot of the active workflow: definition and published identity together.</summary>
public sealed record EngineWorkflowSnapshot(
    Workflow.WorkflowDefinition Workflow,
    EnginePublishedWorkflow? Published);
