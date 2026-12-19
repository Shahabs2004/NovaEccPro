using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Runs the workflow once for each answered call. The handler holds only the immutable workflow
/// and settings; every call gets its own channel and its own variables.
/// </summary>
public sealed class EngineCallHandler : ICallHandler
{
    private readonly WorkflowDefinition _workflow;
    private readonly EngineCallSettings _settings;
    private readonly IWorkflowStore? _workflowStore;
    private readonly ICallStore? _callStore;
    private readonly EnginePublishedWorkflow? _published;
    private readonly WorkflowInterpreter _interpreter = new();

    public EngineCallHandler(
        WorkflowDefinition workflow,
        EngineCallSettings settings,
        IWorkflowStore? workflowStore = null,
        ICallStore? callStore = null,
        EnginePublishedWorkflow? published = null)
    {
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _workflowStore = workflowStore;
        _callStore = callStore;
        _published = published;
    }

    public async Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
    {
        var channel = new EngineCallChannel(call, _settings, _workflowStore);
        var recorder = _callStore == null
            ? null
            : new EngineCallRecorder(
                _callStore, call.CallId, call.CallerId, call.CalledNumber, call.Log, _published);

        // The start row is written in the background, so the first prompt never waits for SQL Server.
        recorder?.Start();

        WorkflowRunResult? result;
        try
        {
            result = await _interpreter.RunAsync(_workflow, channel, cancellationToken).ConfigureAwait(false);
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
                "The caller hung up.");
            await recorder.FinishAsync(finishResult, DateTime.UtcNow).ConfigureAwait(false);
        }
    }
}
