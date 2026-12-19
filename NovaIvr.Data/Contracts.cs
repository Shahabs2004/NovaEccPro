using NovaIvr.Workflow;

namespace NovaIvr.Data;

/// <summary>How a call ended.</summary>
public enum CallStatus
{
    Completed,
    CallerHungUp,
    Failed,
    Rejected,
}

/// <summary>One blocked caller number.</summary>
public sealed record BlacklistEntry(string Number, string? Note, DateTime CreatedUtc, string? CreatedBy);

/// <summary>One entry point: a called number and the workflow it starts.</summary>
public sealed record EntryPoint(string CalledNumber, int WorkflowId, string WorkflowName, bool Enabled);

/// <summary>One variable of one call. The value is stored exactly as the workflow gave it.</summary>
public sealed record CallVariable(string Name, string Type, string Value);

/// <summary>One executed step of one call.</summary>
public sealed record CallEvent(DateTime TimeUtc, string StepId, string StepType, string? Outcome);

/// <summary>One call with its variables and events. Start, finish and save use the same type.</summary>
public sealed class CallData
{
    public Guid Id { get; set; }

    public string SipCallId { get; set; } = "";

    public string? CallerNumber { get; set; }

    public string? CalledNumber { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime? AnswerUtc { get; set; }

    public DateTime? EndUtc { get; set; }

    public int? DurationSeconds { get; set; }

    /// <summary>Null until the call ends.</summary>
    public CallStatus? Status { get; set; }

    public string? EndReason { get; set; }

    public int? WorkflowId { get; set; }

    public int? WorkflowVersion { get; set; }

    public List<CallVariable> Variables { get; set; } = new();

    public List<CallEvent> Events { get; set; } = new();
}

/// <summary>A workflow in the list: its name, its default marker and its times.</summary>
public sealed record WorkflowSummary(
    int Id,
    string Name,
    string? Description,
    bool IsDefault,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

/// <summary>One published version of a workflow. It is never changed after it is made.</summary>
public sealed record PublishedWorkflow(
    int Id,
    int WorkflowId,
    int VersionNumber,
    string DefinitionJson,
    DateTime PublishedUtc,
    string? PublishedBy,
    string? Note);

/// <summary>The result of a publish: the new version, or the errors that refused it.</summary>
public sealed class PublishResult
{
    private PublishResult(PublishedWorkflow? version, IReadOnlyList<ValidationIssue> errors)
    {
        Version = version;
        Errors = errors;
    }

    public PublishedWorkflow? Version { get; }

    public IReadOnlyList<ValidationIssue> Errors { get; }

    public bool Succeeded => Version != null && Errors.Count == 0;

    public static PublishResult Published(PublishedWorkflow version) => new(version, Array.Empty<ValidationIssue>());

    public static PublishResult Refused(IReadOnlyList<ValidationIssue> errors) => new(null, errors);
}
