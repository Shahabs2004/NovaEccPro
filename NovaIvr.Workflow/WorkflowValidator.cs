namespace NovaIvr.Workflow;

/// <summary>One problem found in a workflow. The step id is empty when it is about the whole workflow.</summary>
public sealed class ValidationIssue
{
    public ValidationIssue(string stepId, string message)
    {
        StepId = stepId;
        Message = message;
    }

    public string StepId { get; }

    public string Message { get; }

    public override string ToString()
        => StepId.Length == 0 ? Message : $"{StepId}: {Message}";
}

/// <summary>The errors and warnings of one validation. A workflow with errors cannot be run.</summary>
public sealed class WorkflowValidationResult
{
    public WorkflowValidationResult(IReadOnlyList<ValidationIssue> errors, IReadOnlyList<ValidationIssue> warnings)
    {
        Errors = errors;
        Warnings = warnings;
    }

    public IReadOnlyList<ValidationIssue> Errors { get; }

    public IReadOnlyList<ValidationIssue> Warnings { get; }

    public bool IsValid => Errors.Count == 0;
}

/// <summary>Checks a workflow before it is run: settings, graph, variables and endings.</summary>
public static class WorkflowValidator
{
    public static readonly IReadOnlyList<string> KnownOperators = new[]
    {
        "equals", "notEquals", "isEmpty", "notEmpty", "greater", "less",
    };

    private static readonly string[] AutomaticVariables = { "CallId", "CallerID", "CalledNumber", "IsBlacklisted", "CallerCode", "MenuSelection", "RecordingPath", "RecordingDuration", "RecordingAttempt" };

    public static WorkflowValidationResult Validate(WorkflowDefinition? workflow)
    {
        var errors = new List<ValidationIssue>();
        var warnings = new List<ValidationIssue>();

        if (workflow == null)
        {
            errors.Add(new ValidationIssue("", "The workflow is null."));
            return new WorkflowValidationResult(errors, warnings);
        }

        CheckIds(workflow, errors);
        CheckStepTypesAndSettings(workflow, errors);

        var startStep = CheckStart(workflow, errors);
        CheckOutcomes(workflow, errors);
        CheckReachability(workflow, startStep, errors);
        CheckCycles(workflow, errors);
        CheckEveryPathEndsInHangUp(workflow, startStep, errors);
        CheckComparedVariables(workflow, errors);

        if (!workflow.Steps.Any(s => string.Equals(s.Type, WorkflowStepTypes.CheckBlacklist, StringComparison.Ordinal)))
        {
            warnings.Add(new ValidationIssue("", "The workflow has no CheckBlacklist step."));
        }

        return new WorkflowValidationResult(errors, warnings);
    }

    private static void CheckIds(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in workflow.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id))
            {
                errors.Add(new ValidationIssue("", "A step has no id."));
                continue;
            }

            if (!seen.Add(step.Id))
            {
                errors.Add(new ValidationIssue(step.Id, $"The step id '{step.Id}' is used more than once."));
            }
        }
    }

    private static void CheckStepTypesAndSettings(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        foreach (var step in workflow.Steps)
        {
            if (!WorkflowStepTypes.IsKnown(step.Type))
            {
                errors.Add(new ValidationIssue(step.Id,
                    $"The step has the unknown type '{step.Type}'. Known types: {string.Join(", ", WorkflowStepTypes.Known)}."));
                continue;
            }

            switch (step.Type)
            {
                case WorkflowStepTypes.PlayAudio:
                    RequireText(step, "audio", errors);
                    break;

                case WorkflowStepTypes.CollectDigits:
                    RequireText(step, "prompt", errors);
                    ValidateOptionalText(step, "retryPrompt", errors);
                    RequireText(step, "endKey", errors);
                    if (step.TryGetSetting("endKey", out _))
                    {
                        var collectEndKey = step.GetText("endKey");
                        if (collectEndKey == null || !IsValidEndKey(collectEndKey))
                        {
                            errors.Add(new ValidationIssue(step.Id,
                                $"The setting 'endKey' is '{collectEndKey}'. It must be one of 0-9, #, * or empty."));
                        }
                    }

                    RequireText(step, "output", errors);
                    var min = RequireInt(step, "minDigits", 1, errors);
                    var max = RequireInt(step, "maxDigits", 1, errors);
                    RequireInt(step, "timeoutSeconds", 1, errors);
                    RequireInt(step, "maxAttempts", 1, errors);
                    if (min.HasValue && max.HasValue && min.Value > max.Value)
                    {
                        errors.Add(new ValidationIssue(step.Id,
                            $"minDigits ({min.Value}) is greater than maxDigits ({max.Value})."));
                    }

                    break;

                case WorkflowStepTypes.RecordVoice:
                    RequireText(step, "prompt", errors);
                    ValidateOptionalText(step, "retryPrompt", errors);

                    ValidateOptionalInt(step, "maxSeconds", 1, errors);
                    ValidateOptionalInt(step, "minSeconds", 0, errors);
                    ValidateOptionalInt(step, "silenceTimeoutSeconds", 1, errors);
                    ValidateOptionalInt(step, "maxAttempts", 1, errors);

                    // minSeconds <= maxSeconds using effective values (defaults included).
                    var rvMax = step.GetInt("maxSeconds") ?? 60;
                    var rvMin = step.GetInt("minSeconds") ?? 1;
                    if (step.GetInt("maxSeconds").HasValue || step.GetInt("minSeconds").HasValue)
                    {
                        if (rvMin > rvMax)
                        {
                            errors.Add(new ValidationIssue(step.Id,
                                $"minSeconds ({rvMin}) is greater than maxSeconds ({rvMax})."));
                        }
                    }

                    // endKey validation.
                    if (step.TryGetSetting("endKey", out _))
                    {
                        var ek = step.GetText("endKey");
                        if (ek == null || !IsValidEndKey(ek))
                        {
                            errors.Add(new ValidationIssue(step.Id,
                                $"The setting 'endKey' is '{ek}'. It must be one of 0-9, #, * or empty."));
                        }
                    }

                    break;

                case WorkflowStepTypes.Menu:
                    RequireText(step, "prompt", errors);
                    ValidateOptionalText(step, "retryPrompt", errors);

                    // keys
                    if (!step.TryGetSetting("keys", out _))
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'keys' is missing."));
                    }
                    else if (step.GetTextList("keys") == null)
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'keys' must be a list of keys."));
                    }
                    else
                    {
                        var keyList = step.GetTextList("keys")!;
                        if (keyList.Count == 0)
                        {
                            errors.Add(new ValidationIssue(step.Id, "The setting 'keys' must not be empty."));
                        }

                        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var k in keyList)
                        {
                            if (k.Length != 1 || !IsValidMenuKey(k))
                            {
                                errors.Add(new ValidationIssue(step.Id,
                                    $"The key '{k}' is not allowed. Each key must be a single character 0-9, # or *."));
                            }

                            if (!seenKeys.Add(k))
                            {
                                errors.Add(new ValidationIssue(step.Id,
                                    $"The setting 'keys' contains a duplicate key '{k}'."));
                            }
                        }

                        // every key outcome needs a next step
                        foreach (var k in keyList.Distinct(StringComparer.Ordinal))
                        {
                            if (!step.Next.ContainsKey(k))
                            {
                                errors.Add(new ValidationIssue(step.Id,
                                    $"The outcome '{k}' has no next step."));
                            }
                        }
                    }

                    ValidateOptionalInt(step, "timeoutSeconds", 1, errors);
                    ValidateOptionalInt(step, "maxAttempts", 1, errors);

                    if (step.TryGetSetting("output", out _))
                    {
                        var outName = step.GetText("output");
                        if (string.IsNullOrWhiteSpace(outName) || !IsValidVariableName(outName!))
                        {
                            errors.Add(new ValidationIssue(step.Id,
                                $"The setting 'output' is '{outName}'. It must be a valid variable name."));
                        }
                    }

                    break;

                case WorkflowStepTypes.SetVariable:
                    RequireText(step, "name", errors);
                    var type = step.GetText("type");
                    if (type == null)
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'type' is missing. Use text, number or bool."));
                    }
                    else if (type is not ("text" or "number" or "bool"))
                    {
                        errors.Add(new ValidationIssue(step.Id, $"The setting 'type' is '{type}'. Use text, number or bool."));
                    }

                    if (!step.TryGetSetting("value", out _))
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'value' is missing."));
                    }

                    break;

                case WorkflowStepTypes.Compare:
                    RequireText(step, "variable", errors);
                    var op = step.GetText("operator");
                    if (op == null)
                    {
                        errors.Add(new ValidationIssue(step.Id,
                            $"The setting 'operator' is missing. Use one of: {string.Join(", ", KnownOperators)}."));
                    }
                    else if (!KnownOperators.Contains(op, StringComparer.Ordinal))
                    {
                        errors.Add(new ValidationIssue(step.Id,
                            $"The operator '{op}' is not known. Use one of: {string.Join(", ", KnownOperators)}."));
                    }
                    else if (op is not ("isEmpty" or "notEmpty") && !step.TryGetSetting("value", out _))
                    {
                        errors.Add(new ValidationIssue(step.Id, $"The operator '{op}' needs a 'value'."));
                    }

                    break;

                case WorkflowStepTypes.SaveCallData:
                    if (!step.TryGetSetting("variables", out _))
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'variables' is missing."));
                    }
                    else if (step.GetTextList("variables") == null)
                    {
                        errors.Add(new ValidationIssue(step.Id, "The setting 'variables' must be a list of variable names."));
                    }

                    break;

                case WorkflowStepTypes.HangUp:
                    if (step.Next.Count > 0)
                    {
                        errors.Add(new ValidationIssue(step.Id, "A HangUp step must not have any outcomes."));
                    }

                    break;
            }
        }
    }

    private static WorkflowStep? CheckStart(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        if (string.IsNullOrWhiteSpace(workflow.StartStepId))
        {
            errors.Add(new ValidationIssue("", "The workflow has no start step."));
            return null;
        }

        var start = workflow.FindStep(workflow.StartStepId);
        if (start == null)
        {
            errors.Add(new ValidationIssue(workflow.StartStepId,
                $"The start step '{workflow.StartStepId}' does not exist."));
        }

        return start;
    }

    private static void CheckOutcomes(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        var ids = new HashSet<string>(workflow.Steps.Select(s => s.Id), StringComparer.Ordinal);
        foreach (var step in workflow.Steps)
        {
            foreach (var outcome in step.Next)
            {
                if (!ids.Contains(outcome.Value))
                {
                    errors.Add(new ValidationIssue(step.Id,
                        $"The outcome '{outcome.Key}' points to the step '{outcome.Value}', which does not exist."));
                }
            }
        }
    }

    private static void CheckReachability(WorkflowDefinition workflow, WorkflowStep? start, List<ValidationIssue> errors)
    {
        if (start == null)
        {
            return;
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<WorkflowStep>();
        queue.Enqueue(start);
        reachable.Add(start.Id);

        while (queue.Count > 0)
        {
            var step = queue.Dequeue();
            foreach (var nextId in step.Next.Values)
            {
                var next = workflow.FindStep(nextId);
                if (next != null && reachable.Add(next.Id))
                {
                    queue.Enqueue(next);
                }
            }
        }

        foreach (var step in workflow.Steps)
        {
            if (!reachable.Contains(step.Id))
            {
                errors.Add(new ValidationIssue(step.Id, $"The step '{step.Id}' cannot be reached from the start step."));
            }
        }
    }

    private static void CheckCycles(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);

        foreach (var step in workflow.Steps)
        {
            if (step.Id.Length > 0 && !state.ContainsKey(step.Id))
            {
                Visit(step);
            }
        }

        void Visit(WorkflowStep step)
        {
            state[step.Id] = 1;
            foreach (var nextId in step.Next.Values)
            {
                var next = workflow.FindStep(nextId);
                if (next == null)
                {
                    continue;
                }

                state.TryGetValue(next.Id, out var nextState);
                if (nextState == 1)
                {
                    if (reported.Add(next.Id))
                    {
                        errors.Add(new ValidationIssue(next.Id, $"The step '{next.Id}' is part of a cycle."));
                    }
                }
                else if (nextState == 0)
                {
                    Visit(next);
                }
            }

            state[step.Id] = 2;
        }
    }

    private static void CheckEveryPathEndsInHangUp(WorkflowDefinition workflow, WorkflowStep? start, List<ValidationIssue> errors)
    {
        if (start == null)
        {
            return;
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<WorkflowStep>();
        queue.Enqueue(start);
        reachable.Add(start.Id);

        while (queue.Count > 0)
        {
            var step = queue.Dequeue();
            foreach (var nextId in step.Next.Values)
            {
                var next = workflow.FindStep(nextId);
                if (next != null && reachable.Add(next.Id))
                {
                    queue.Enqueue(next);
                }
            }
        }

        foreach (var step in workflow.Steps)
        {
            if (!reachable.Contains(step.Id) || string.Equals(step.Type, WorkflowStepTypes.HangUp, StringComparison.Ordinal))
            {
                continue;
            }

            if (step.Next.Count == 0)
            {
                errors.Add(new ValidationIssue(step.Id,
                    $"The step '{step.Id}' is not HangUp and has no outcome, so the path does not end in HangUp."));
            }
        }
    }

    private static void CheckComparedVariables(WorkflowDefinition workflow, List<ValidationIssue> errors)
    {
        var setVariables = new HashSet<string>(AutomaticVariables, StringComparer.OrdinalIgnoreCase);

        foreach (var step in workflow.Steps)
        {
            switch (step.Type)
            {
                case WorkflowStepTypes.CollectDigits:
                    var output = step.GetText("output");
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        setVariables.Add(output);
                    }

                    break;

                case WorkflowStepTypes.SetVariable:
                    var name = step.GetText("name");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        setVariables.Add(name);
                    }

                    break;

                case WorkflowStepTypes.RecordVoice:
                    setVariables.Add("RecordingPath");
                    setVariables.Add("RecordingDuration");
                    setVariables.Add("RecordingAttempt");
                    break;

                case WorkflowStepTypes.Menu:
                    var menuOutput = step.GetText("output");
                    if (string.IsNullOrWhiteSpace(menuOutput))
                    {
                        menuOutput = "MenuSelection";
                    }

                    if (!string.IsNullOrWhiteSpace(menuOutput))
                    {
                        setVariables.Add(menuOutput);
                    }

                    break;
            }
        }

        foreach (var step in workflow.Steps)
        {
            if (!string.Equals(step.Type, WorkflowStepTypes.Compare, StringComparison.Ordinal))
            {
                continue;
            }

            var variable = step.GetText("variable");
            if (string.IsNullOrWhiteSpace(variable))
            {
                continue;
            }

            if (!setVariables.Contains(variable))
            {
                errors.Add(new ValidationIssue(step.Id,
                    $"The step compares the variable '{variable}', but no step sets it."));
            }
        }
    }

    private static void RequireText(WorkflowStep step, string name, List<ValidationIssue> errors)
    {
        if (string.IsNullOrWhiteSpace(step.GetText(name)))
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' is missing."));
        }
    }

    private static void ValidateOptionalText(WorkflowStep step, string name, List<ValidationIssue> errors)
    {
        if (!step.TryGetSetting(name, out _))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(step.GetText(name)))
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' must be a non-empty text."));
        }
    }

    private static void ValidateOptionalInt(WorkflowStep step, string name, int minimum, List<ValidationIssue> errors)
    {
        if (!step.TryGetSetting(name, out _))
        {
            return;
        }

        var value = step.GetInt(name);
        if (value == null)
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' is missing or not a whole number."));
            return;
        }

        if (value.Value < minimum)
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' is {value.Value}. It must be at least {minimum}."));
        }
    }

    private static bool IsValidEndKey(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        return value.Length == 1 && ((value[0] >= '0' && value[0] <= '9') || value[0] == '#' || value[0] == '*');
    }

    private static bool IsValidMenuKey(string value)
        => value.Length == 1 && ((value[0] >= '0' && value[0] <= '9') || value[0] == '#' || value[0] == '*');

    private static bool IsValidVariableName(string value)
        => !string.IsNullOrWhiteSpace(value)
            && System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z_][A-Za-z0-9_]*$");

    private static int? RequireInt(WorkflowStep step, string name, int minimum, List<ValidationIssue> errors)
    {
        var value = step.GetInt(name);
        if (value == null)
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' is missing or not a whole number."));
            return null;
        }

        if (value.Value < minimum)
        {
            errors.Add(new ValidationIssue(step.Id, $"The setting '{name}' is {value.Value}. It must be at least {minimum}."));
            return null;
        }

        return value;
    }
}
