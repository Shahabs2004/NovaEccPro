using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Runs the workflow once for each answered call. The handler holds only the immutable workflow
/// and settings; every call gets its own channel and its own variables. A call takes one snapshot
/// of the active workflow when it starts and uses that snapshot until it ends.
/// </summary>
public sealed class EngineCallHandler : ICallHandler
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

    public async Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
    {
        var snapshot = _workflowSource.Current;
        var workflow = snapshot.Workflow;
        var published = snapshot.Published;

        var channel = new EngineCallChannel(call, _settings, _workflowStore, activityTracker: _activityTracker);
        var recorder = _callStore == null
            ? null
            : new EngineCallRecorder(
                _callStore, call.CallId, call.CallerId, call.CalledNumber, call.Log, published);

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
}
