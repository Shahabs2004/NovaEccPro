namespace NovaIvr.Workflow;

/// <summary>How a run ended.</summary>
public enum WorkflowRunStatus
{
    Completed,
    CallerHungUp,
    Failed,
}

/// <summary>One step that ran, with its times and the outcome it gave.</summary>
public sealed class StepExecution
{
    public StepExecution(string stepId, string stepType, DateTimeOffset startedAt, DateTimeOffset endedAt, string? outcome)
    {
        StepId = stepId;
        StepType = stepType;
        StartedAt = startedAt;
        EndedAt = endedAt;
        Outcome = outcome;
    }

    public string StepId { get; }

    public string StepType { get; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset EndedAt { get; }

    public string? Outcome { get; }
}

/// <summary>The result of one run: the status, the steps that ran and the saved call data.</summary>
public sealed class WorkflowRunResult
{
    public WorkflowRunResult(
        WorkflowRunStatus status,
        IReadOnlyList<StepExecution> steps,
        IReadOnlyDictionary<string, WorkflowValue> callData,
        string? reason)
    {
        Status = status;
        Steps = steps;
        CallData = callData;
        Reason = reason;
    }

    public WorkflowRunStatus Status { get; }

    public IReadOnlyList<StepExecution> Steps { get; }

    public IReadOnlyDictionary<string, WorkflowValue> CallData { get; }

    public string? Reason { get; }
}

/// <summary>
/// Runs a workflow against a call channel. All state is local to one run,
/// so two runs at the same time never share variables.
/// </summary>
public sealed class WorkflowInterpreter
{
    public const int DefaultStepLimit = 1000;

    public int StepLimit { get; init; } = DefaultStepLimit;

    public async Task<WorkflowRunResult> RunAsync(
        WorkflowDefinition workflow,
        ICallChannel channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(channel);

        var steps = new List<StepExecution>();
        var callData = new Dictionary<string, WorkflowValue>(StringComparer.OrdinalIgnoreCase);

        var variables = new Dictionary<string, WorkflowValue>(StringComparer.OrdinalIgnoreCase)
        {
            ["CallId"] = WorkflowValue.FromText(channel.CallId ?? ""),
            ["CallerID"] = WorkflowValue.FromText(channel.CallerId ?? ""),
            ["CalledNumber"] = WorkflowValue.FromText(channel.CalledNumber ?? ""),
        };

        var stepsById = new Dictionary<string, WorkflowStep>(StringComparer.Ordinal);
        foreach (var step in workflow.Steps)
        {
            stepsById.TryAdd(step.Id, step);
        }

        var currentId = workflow.StartStepId;
        var executed = 0;

        try
        {
            while (!string.IsNullOrEmpty(currentId))
            {
                if (!stepsById.TryGetValue(currentId, out var step))
                {
                    return Result(WorkflowRunStatus.Failed, $"The step '{currentId}' does not exist.");
                }

                executed++;
                if (executed > StepLimit)
                {
                    return Result(WorkflowRunStatus.Failed, $"The run stopped after {StepLimit} steps (step limit).");
                }

                cancellationToken.ThrowIfCancellationRequested();

                var startedAt = DateTimeOffset.Now;
                StepOutcome outcome;
                try
                {
                    outcome = await ExecuteStepAsync(step, channel, variables, callData, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The step that was running is still part of what ran before the caller hung up.
                    steps.Add(new StepExecution(step.Id, step.Type, startedAt, DateTimeOffset.Now, "hungUp"));
                    return Result(WorkflowRunStatus.CallerHungUp, "The caller hung up.");
                }

                var endedAt = DateTimeOffset.Now;

                steps.Add(new StepExecution(step.Id, step.Type, startedAt, endedAt, outcome.Name));

                if (outcome.CallerHungUp)
                {
                    return Result(WorkflowRunStatus.CallerHungUp, "The caller hung up.");
                }

                currentId = outcome.Name != null && step.Next.TryGetValue(outcome.Name, out var nextId)
                    ? nextId
                    : null;
            }

            return Result(WorkflowRunStatus.Completed, null);
        }
        catch (OperationCanceledException)
        {
            return Result(WorkflowRunStatus.CallerHungUp, "The caller hung up.");
        }
        catch (Exception ex)
        {
            return Result(WorkflowRunStatus.Failed, $"{ex.GetType().Name}: {ex.Message}");
        }

        WorkflowRunResult Result(WorkflowRunStatus status, string? reason)
            => new(status, steps, new Dictionary<string, WorkflowValue>(callData, StringComparer.OrdinalIgnoreCase), reason);
    }

    private static async Task<StepOutcome> ExecuteStepAsync(
        WorkflowStep step,
        ICallChannel channel,
        Dictionary<string, WorkflowValue> variables,
        Dictionary<string, WorkflowValue> callData,
        CancellationToken cancellationToken)
    {
        switch (step.Type)
        {
            case WorkflowStepTypes.PlayAudio:
                await channel.PlayAsync(step.GetText("audio") ?? "", cancellationToken).ConfigureAwait(false);
                return StepOutcome.Of("success");

            case WorkflowStepTypes.CollectDigits:
                return await CollectDigitsAsync(step, channel, variables, cancellationToken).ConfigureAwait(false);

            case WorkflowStepTypes.RecordVoice:
                return await RecordVoiceAsync(step, channel, variables, cancellationToken).ConfigureAwait(false);

            case WorkflowStepTypes.Menu:
                return await MenuAsync(step, channel, variables, cancellationToken).ConfigureAwait(false);

            case WorkflowStepTypes.CheckBlacklist:
                var blocked = await channel.IsBlacklistedAsync(channel.CallerId, cancellationToken).ConfigureAwait(false);
                variables["IsBlacklisted"] = WorkflowValue.FromBoolean(blocked);
                return StepOutcome.Of(blocked ? "blocked" : "allowed");

            case WorkflowStepTypes.SetVariable:
                SetVariable(step, variables);
                return StepOutcome.Of("success");

            case WorkflowStepTypes.Compare:
                return StepOutcome.Of(Compare(step, variables) ? "true" : "false");

            case WorkflowStepTypes.SaveCallData:
                var names = step.GetTextList("variables") ?? Array.Empty<string>();
                foreach (var name in names)
                {
                    if (variables.TryGetValue(name, out var value))
                    {
                        callData[name] = value;
                    }
                }

                return StepOutcome.Of("success");

            case WorkflowStepTypes.HangUp:
                return StepOutcome.Of(null);

            default:
                throw new InvalidOperationException($"The step type '{step.Type}' is not known.");
        }
    }

    private static async Task<StepOutcome> CollectDigitsAsync(
        WorkflowStep step,
        ICallChannel channel,
        Dictionary<string, WorkflowValue> variables,
        CancellationToken cancellationToken)
    {
        var output = step.GetText("output");
        var prompt = step.GetText("prompt") ?? "";
        var retryPrompt = step.GetText("retryPrompt");
        var minDigits = step.GetInt("minDigits") ?? 1;
        var maxDigits = step.GetInt("maxDigits") ?? 20;
        var endKey = step.GetText("endKey") ?? "#";
        var timeoutSeconds = step.GetInt("timeoutSeconds") ?? 5;
        var maxAttempts = step.GetInt("maxAttempts") ?? 1;
        var lastOutcome = DigitsOutcome.TimedOut;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var attemptPrompt = (attempt > 1 && !string.IsNullOrWhiteSpace(retryPrompt)) ? retryPrompt! : prompt;
            var request = new DigitsRequest(
                Prompt: attemptPrompt,
                MinDigits: minDigits,
                MaxDigits: maxDigits,
                EndKey: endKey,
                TimeoutSeconds: timeoutSeconds)
            {
                AllowedDigits = "0123456789",
            };

            var result = await channel.CollectDigitsAsync(request, cancellationToken).ConfigureAwait(false);

            if (result.Outcome == DigitsOutcome.CallerHungUp)
            {
                return StepOutcome.HungUp();
            }

            lastOutcome = result.Outcome;

            if (result.Outcome == DigitsOutcome.Received)
            {
                var digits = result.Digits ?? "";
                if (digits.Length >= minDigits && digits.Length <= maxDigits)
                {
                    if (!string.IsNullOrWhiteSpace(output))
                    {
                        variables[output] = WorkflowValue.FromText(digits);
                    }

                    return StepOutcome.Of("success");
                }
            }
        }

        return StepOutcome.Of(lastOutcome == DigitsOutcome.TimedOut ? "timeout" : "invalid");
    }

    private static async Task<StepOutcome> RecordVoiceAsync(
        WorkflowStep step,
        ICallChannel channel,
        Dictionary<string, WorkflowValue> variables,
        CancellationToken cancellationToken)
    {
        var prompt = step.GetText("prompt") ?? "";
        var retryPrompt = step.GetText("retryPrompt");
        var maxSeconds = step.GetInt("maxSeconds") ?? 60;
        var minSeconds = step.GetInt("minSeconds") ?? 1;
        var silenceTimeoutSeconds = step.GetInt("silenceTimeoutSeconds") ?? 3;
        var endKey = step.GetText("endKey") ?? "#";
        var maxAttempts = step.GetInt("maxAttempts") ?? 1;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var attemptPrompt = (attempt > 1 && !string.IsNullOrWhiteSpace(retryPrompt)) ? retryPrompt! : prompt;
            var request = new RecordRequest(
                Prompt: attemptPrompt,
                MaxSeconds: maxSeconds,
                MinSeconds: minSeconds,
                SilenceTimeoutSeconds: silenceTimeoutSeconds,
                EndKey: endKey);

            var result = await channel.RecordAsync(request, cancellationToken).ConfigureAwait(false);

            if (result.Outcome == RecordOutcome.CallerHungUp)
            {
                return StepOutcome.HungUp();
            }

            if (result.Outcome == RecordOutcome.Recorded)
            {
                variables["RecordingPath"] = WorkflowValue.FromText(result.RecordingPath ?? "");
                variables["RecordingDuration"] = WorkflowValue.FromNumber(result.DurationSeconds);
                variables["RecordingAttempt"] = WorkflowValue.FromNumber(attempt);
                return StepOutcome.Of("success");
            }

            if (result.Outcome == RecordOutcome.Failed)
            {
                return StepOutcome.Of("error");
            }

            // Silent: try next attempt.
        }

        return StepOutcome.Of("silent");
    }

    private static async Task<StepOutcome> MenuAsync(
        WorkflowStep step,
        ICallChannel channel,
        Dictionary<string, WorkflowValue> variables,
        CancellationToken cancellationToken)
    {
        var prompt = step.GetText("prompt") ?? "";
        var retryPrompt = step.GetText("retryPrompt");
        var keys = step.GetTextList("keys") ?? new List<string>();
        var timeoutSeconds = step.GetInt("timeoutSeconds") ?? 5;
        var maxAttempts = step.GetInt("maxAttempts") ?? 1;
        var output = step.GetText("output");
        if (string.IsNullOrWhiteSpace(output))
        {
            output = "MenuSelection";
        }

        var allowed = new HashSet<string>(keys, StringComparer.Ordinal);
        var lastTimedOut = false;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var attemptPrompt = (attempt > 1 && !string.IsNullOrWhiteSpace(retryPrompt)) ? retryPrompt! : prompt;
            var request = new DigitsRequest(
                Prompt: attemptPrompt,
                MinDigits: 1,
                MaxDigits: 1,
                EndKey: "",
                TimeoutSeconds: timeoutSeconds)
            {
                AllowedDigits = "0123456789#*",
            };

            var result = await channel.CollectDigitsAsync(request, cancellationToken).ConfigureAwait(false);

            if (result.Outcome == DigitsOutcome.CallerHungUp)
            {
                return StepOutcome.HungUp();
            }

            if (result.Outcome == DigitsOutcome.TimedOut)
            {
                lastTimedOut = true;
                continue;
            }

            lastTimedOut = false;
            var key = result.Digits ?? "";
            if (allowed.Contains(key))
            {
                variables[output!] = WorkflowValue.FromText(key);
                return StepOutcome.Of(key);
            }

            // invalid key: try next attempt.
        }

        return StepOutcome.Of(lastTimedOut ? "timeout" : "invalid");
    }

    private static void SetVariable(WorkflowStep step, Dictionary<string, WorkflowValue> variables)
    {
        var name = step.GetText("name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (!step.TryGetSetting("value", out var rawValue))
        {
            return;
        }

        var type = step.GetText("type");
        variables[name] = type switch
        {
            "number" => WorkflowValue.FromNumber(ReadNumber(rawValue)),
            "bool" => WorkflowValue.FromBoolean(ReadBoolean(rawValue)),
            _ => WorkflowValue.FromText(rawValue.ValueKind == System.Text.Json.JsonValueKind.String
                ? rawValue.GetString() ?? ""
                : rawValue.ToString()),
        };
    }

    private static double ReadNumber(System.Text.Json.JsonElement value)
    {
        if (value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return number;
        }

        return double.TryParse(
            value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString(),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed)
            ? parsed
            : 0;
    }

    private static bool ReadBoolean(System.Text.Json.JsonElement value)
    {
        if (value.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        if (value.ValueKind == System.Text.Json.JsonValueKind.String
            && bool.TryParse(value.GetString(), out var parsed))
        {
            return parsed;
        }

        return false;
    }

    private static bool Compare(WorkflowStep step, Dictionary<string, WorkflowValue> variables)
    {
        variables.TryGetValue(step.GetText("variable") ?? "", out var left);

        var op = step.GetText("operator") ?? "equals";
        WorkflowValue? right = null;
        if (step.TryGetSetting("value", out var rawValue))
        {
            right = WorkflowValue.FromJson(rawValue);
        }

        return op switch
        {
            "isEmpty" => WorkflowValueMath.IsEmpty(left),
            "notEmpty" => !WorkflowValueMath.IsEmpty(left),
            "equals" => WorkflowValueMath.AreEqual(left, right),
            "notEquals" => !WorkflowValueMath.AreEqual(left, right),
            "greater" => WorkflowValueMath.Compare(left, right) > 0,
            "less" => WorkflowValueMath.Compare(left, right) < 0,
            _ => throw new InvalidOperationException($"The compare operator '{op}' is not known."),
        };
    }

    private readonly record struct StepOutcome(string? Name, bool CallerHungUp)
    {
        public static StepOutcome Of(string? name) => new(name, false);

        public static StepOutcome HungUp() => new(null, true);
    }
}
