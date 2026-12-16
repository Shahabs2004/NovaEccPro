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
    private readonly WorkflowInterpreter _interpreter = new();

    public EngineCallHandler(WorkflowDefinition workflow, EngineCallSettings settings)
    {
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public async Task HandleAsync(ICallContext call, CancellationToken cancellationToken)
    {
        var channel = new EngineCallChannel(call, _settings);

        WorkflowRunResult result;
        try
        {
            result = await _interpreter.RunAsync(_workflow, channel, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (result.Status == WorkflowRunStatus.Failed)
        {
            call.Log.Error($"[{call.CallId}] workflow failed: {result.Reason}");
        }
        else
        {
            call.Log.Info($"[{call.CallId}] workflow finished: status {result.Status}, steps {result.Steps.Count}.");
        }
    }
}
