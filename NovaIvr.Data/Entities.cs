namespace NovaIvr.Data.Entities;

/// <summary>A workflow: a name, an optional description and the default marker.</summary>
internal sealed class WorkflowEntity
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    /// <summary>True for the one fallback workflow. Null for every other workflow.</summary>
    public bool? IsDefault { get; set; }
}

/// <summary>The one editable draft of a workflow. Its text is not validated until publishing.</summary>
internal sealed class WorkflowDraftEntity
{
    public int WorkflowId { get; set; }

    public string DefinitionJson { get; set; } = "";

    public DateTime UpdatedUtc { get; set; }

    public string? UpdatedBy { get; set; }

    public WorkflowEntity? Workflow { get; set; }
}

/// <summary>A published, unchangeable version of a workflow.</summary>
internal sealed class WorkflowVersionEntity
{
    public int Id { get; set; }

    public int WorkflowId { get; set; }

    public int VersionNumber { get; set; }

    public string DefinitionJson { get; set; } = "";

    public DateTime PublishedUtc { get; set; }

    public string? PublishedBy { get; set; }

    public string? Note { get; set; }

    public WorkflowEntity? Workflow { get; set; }
}

/// <summary>A called number and the workflow it starts.</summary>
internal sealed class EntryPointEntity
{
    public string CalledNumber { get; set; } = "";

    public int WorkflowId { get; set; }

    /// <summary>True when this entry point is active. Defaults to true for existing rows.</summary>
    public bool Enabled { get; set; } = true;

    public WorkflowEntity? Workflow { get; set; }
}

/// <summary>One blocked caller number. Numbers are stored trimmed, exactly as given.</summary>
internal sealed class BlacklistEntity
{
    public string Number { get; set; } = "";

    public string? Note { get; set; }

    public DateTime CreatedUtc { get; set; }

    public string? CreatedBy { get; set; }
}

/// <summary>One call, from its start to its end.</summary>
internal sealed class CallEntity
{
    public Guid Id { get; set; }

    public string SipCallId { get; set; } = "";

    public string? CallerNumber { get; set; }

    public string? CalledNumber { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime? AnswerUtc { get; set; }

    public DateTime? EndUtc { get; set; }

    public int? DurationSeconds { get; set; }

    public CallStatus? Status { get; set; }

    public string? EndReason { get; set; }

    public int? WorkflowId { get; set; }

    public int? WorkflowVersion { get; set; }

    public List<CallVariableEntity> Variables { get; set; } = new();

    public List<CallEventEntity> Events { get; set; } = new();
}

/// <summary>One saved variable of one call.</summary>
internal sealed class CallVariableEntity
{
    public int Id { get; set; }

    public Guid CallId { get; set; }

    public string Name { get; set; } = "";

    public string Type { get; set; } = "";

    public string Value { get; set; } = "";

    public CallEntity? Call { get; set; }
}

/// <summary>One executed step of one call.</summary>
internal sealed class CallEventEntity
{
    public int Id { get; set; }

    public Guid CallId { get; set; }

    public DateTime TimeUtc { get; set; }

    public string StepId { get; set; } = "";

    public string StepType { get; set; } = "";

    public string? Outcome { get; set; }

    public CallEntity? Call { get; set; }
}
