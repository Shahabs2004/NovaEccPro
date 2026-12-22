using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Runs the workflow once for each answered call. The handler holds only the immutable workflow
/// and settings; every call gets its own channel and its own variables. A call takes one snapshot
/// of the active workflow when it starts and uses that snapshot until it ends.
/// </summary>
public sealed class EngineCallHandler : ICallHandler, IRejectsCalledNumbers
{
    private readonly EngineWorkflowHolder _workflowSource;
    private readonly EngineCallSettings _settings;
    private readonly IWorkflowStore? _workflowStore;
    private readonly ICallStore? _callStore;
    private readonly IRecordingActivityTracker? _activityTracker;
    private readonly WorkflowInterpreter _interpreter = new();

    public EngineCallHandler(
        EngineWorkflowHolder workflowSource,
        EngineCallSettings settings,
        IWorkflowStore? workflowStore = null,
        ICallStore? callStore = null,
        IRecordingActivityTracker? activityTracker = null)
    {
        _workflowSource = workflowSource ?? throw new ArgumentNullException(nameof(workflowSource));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workflowStore = workflowStore;
        _callStore = callStore;
        _activityTracker = activityTracker;
    }

    public EngineCallHandler(
        WorkflowDefinition workflow,
        EngineCallSettings settings,
        IWorkflowStore? workflowStore = null,
        ICallStore? callStore = null,
        EnginePublishedWorkflow? published = null)
        : this(new EngineWorkflowHolder(new EngineWorkflowSnapshot(workflow, published)), settings, workflowStore, callStore)
    {
    }

    private readonly HashSet<string> _brokenRouteLogged = new(StringComparer.Ordinal);

    public async Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
    {
        var snapshot = _workflowSource.Current;
        var behavior = _settings.UnknownNumberBehavior ?? "Default";
        var called = call.CalledNumber?.Trim() ?? "";

        // Routing by called number: an enabled entry point wins; otherwise the configured default.
        WorkflowDefinition workflow = snapshot.Workflow;
        EnginePublishedWorkflow? published = snapshot.Published;

        if (snapshot.Routes.Count > 0)
        {
            if (snapshot.Routes.TryGetValue(called, out var routeName))
            {
                if (snapshot.WorkflowsByName.TryGetValue(routeName, out var routedWorkflow)
                    && snapshot.PublishedByName.TryGetValue(routeName, out var routedPublished))
                {
                    workflow = routedWorkflow;
                    published = routedPublished;
                }
                else
                {
                    // Entry point points at a workflow with no usable published version.
                    var problem = $"{called}->{routeName}";
                    if (_brokenRouteLogged.Add(problem))
                    {
                        call.Log.Error($"[{call.CallId}] entry point '{called}' references workflow '{routeName}' which has no published version.");
                    }

                    // Safest choice: fall back to the configured default workflow when it exists.
                    if (snapshot.Published == null)
                    {
                        if (string.Equals(behavior, "Reject", StringComparison.OrdinalIgnoreCase))
                        {
                            await RejectUnknownAsync(call, cancellationToken).ConfigureAwait(false);
                            return;
                        }
                    }
                }
            }
            else
            {
                // Unknown number while entry points exist.
                if (string.Equals(behavior, "Reject", StringComparison.OrdinalIgnoreCase))
                {
                    await RejectUnknownAsync(call, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
        }

        var channel = new EngineCallChannel(call, _settings, _workflowStore, activityTracker: _activityTracker);
        var recorder = _callStore == null
            ? null
            : new EngineCallRecorder(
                _callStore, call.CallId, call.CallerId, called, call.Log, published);

        // The start row is written in the background, so the first prompt never waits for SQL Server.
        recorder?.Start();

        WorkflowRunResult? result;
        try
        {
            result = await _interpreter.RunAsync(workflow, channel, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = null;
        }

        if (result != null)
        {
            if (result.Status == WorkflowRunStatus.Failed)
            {
                call.Log.Error($"[{call.CallId}] workflow failed: {result.Reason}");
            }
            else
            {
                call.Log.Info($"[{call.CallId}] workflow finished: status {result.Status}, steps {result.Steps.Count}.");
            }
        }

        if (recorder != null)
        {
            var finishResult = result ?? new WorkflowRunResult(
                WorkflowRunStatus.CallerHungUp,
                Array.Empty<StepExecution>(),
                new Dictionary<string, WorkflowValue>(),
                "The call was cancelled.");
            await recorder.FinishAsync(finishResult, DateTime.UtcNow).ConfigureAwait(false);
        }
    }

    private async Task RejectUnknownAsync(ICallContext call, CancellationToken cancellationToken)
    {
        call.Log.Info($"[{call.CallId}] called number '{call.CalledNumber}' is not a configured route. Rejected.");

        if (_callStore != null)
        {
            var callData = new CallData
            {
                SipCallId = call.CallId,
                CallerNumber = call.CallerId,
                CalledNumber = call.CalledNumber?.Trim(),
                StartUtc = DateTime.UtcNow,
                AnswerUtc = null,
                EndUtc = DateTime.UtcNow,
                Status = CallStatus.Rejected,
                EndReason = "The called number is not a configured route.",
            };

            try
            {
                await _callStore.SaveCallAsync(callData, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                call.Log.Error($"[{call.CallId}] rejected call data was not saved: {EngineDatabaseError.Describe(ex)}");
            }
        }
    }

    /// <summary>True when this handler would reject the called number at the SIP layer.</summary>
    public bool RejectsCalledNumber(string? calledNumber)
    {
        var snapshot = _workflowSource.Current;
        if (snapshot.Routes.Count == 0)
        {
            return false;
        }

        var behavior = _settings.UnknownNumberBehavior ?? "Default";
        if (!string.Equals(behavior, "Reject", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var called = calledNumber?.Trim() ?? "";
        if (!snapshot.Routes.TryGetValue(called, out var routeName))
        {
            return true;
        }

        // A route whose workflow has no usable published version is broken.
        if (!snapshot.WorkflowsByName.ContainsKey(routeName)
            || !snapshot.PublishedByName.ContainsKey(routeName))
        {
            // Reject only when there is no usable default workflow to fall back to.
            return snapshot.Published == null
                && string.Equals(behavior, "Reject", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
