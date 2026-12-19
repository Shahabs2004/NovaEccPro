using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Writes one answered call to the database. The start row is written in the background right
/// after answer, so the first prompt never waits for the database. The finish step first awaits
/// that start task (bounded), then writes FinishCallAsync when the start succeeded, otherwise
/// SaveCallAsync. Every write has its own short timeout and never ends the call. A failure is
/// logged once, without caller or called numbers.
/// </summary>
internal sealed class EngineCallRecorder
{
    internal static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);

    private readonly ICallStore _store;
    private readonly CallData _call;
    private readonly SipLog _log;
    private Task<bool>? _startTask;
    private int _errorLogged;

    public EngineCallRecorder(
        ICallStore store,
        string callId,
        string? callerNumber,
        string? calledNumber,
        SipLog log,
        EnginePublishedWorkflow? published,
        TimeProvider? time = null)
    {
        _store = store;
        _log = log;
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        _call = new CallData
        {
            Id = Guid.NewGuid(),
            SipCallId = callId ?? "",
            CallerNumber = callerNumber,
            CalledNumber = calledNumber,
            StartUtc = now,
            AnswerUtc = now,
            WorkflowId = published?.WorkflowId,
            WorkflowVersion = published?.VersionNumber,
        };
    }

    /// <summary>The id of the call row.</summary>
    public Guid CallId => _call.Id;

    /// <summary>Starts the background start-row write. Call this right after answer.</summary>
    public void Start()
    {
        _startTask = Task.Run(StartCoreAsync);
    }

    private async Task<bool> StartCoreAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(WriteTimeout);
            await _store.StartCallAsync(_call, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            return false;
        }
    }

    /// <summary>Writes the end of the call and its data. Never throws.</summary>
    public async Task FinishAsync(WorkflowRunResult result, DateTime endUtc)
    {
        _call.EndUtc = endUtc;
        var seconds = (endUtc - _call.StartUtc).TotalSeconds;
        _call.DurationSeconds = seconds < 0 ? 0 : (int)seconds;

        switch (result.Status)
        {
            case WorkflowRunStatus.Completed:
                _call.Status = CallStatus.Completed;
                _call.EndReason = "The workflow completed.";
                break;
            case WorkflowRunStatus.CallerHungUp:
                _call.Status = CallStatus.CallerHungUp;
                _call.EndReason = Truncate(result.Reason ?? "The caller hung up.", 500);
                break;
            default:
                _call.Status = CallStatus.Failed;
                _call.EndReason = Truncate(result.Reason ?? "The workflow failed.", 500);
                break;
        }

        _call.Variables = BuildVariables(result.CallData);
        _call.Events = result.Steps
            .Select(step => new CallEvent(step.StartedAt.UtcDateTime, step.StepId, step.StepType, step.Outcome))
            .ToList();

        var started = false;
        if (_startTask != null)
        {
            var completed = await Task.WhenAny(_startTask, Task.Delay(WriteTimeout)).ConfigureAwait(false);
            if (completed == _startTask)
            {
                started = await _startTask.ConfigureAwait(false);
            }
        }

        try
        {
            using var cts = new CancellationTokenSource(WriteTimeout);
            if (started)
            {
                await _store.FinishCallAsync(_call, cts.Token).ConfigureAwait(false);
            }
            else
            {
                await _store.SaveCallAsync(_call, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LogFailure(ex);
        }
    }

    private static List<CallVariable> BuildVariables(IReadOnlyDictionary<string, WorkflowValue> callData)
    {
        var variables = new List<CallVariable>();
        foreach (var pair in callData)
        {
            var value = pair.Value.AsText();

            // A recording link is stored only when it is relative to the recordings folder.
            if (string.Equals(pair.Key, "RecordingPath", StringComparison.OrdinalIgnoreCase)
                && !IsStoredRecordingPath(value))
            {
                continue;
            }

            var type = pair.Value.Type switch
            {
                WorkflowValueType.Number => "number",
                WorkflowValueType.Boolean => "bool",
                _ => "text",
            };
            variables.Add(new CallVariable(pair.Key, type, value));
        }

        return variables;
    }

    /// <summary>True when the value is a relative path without a root or a parent folder step.</summary>
    internal static bool IsStoredRecordingPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value))
        {
            return false;
        }

        if (value.IndexOf(':') >= 0 || value.StartsWith('\\') || value.StartsWith('/'))
        {
            return false;
        }

        return !value.Split('\\', '/').Any(part => part == "..");
    }

    private void LogFailure(Exception ex)
    {
        if (Interlocked.Exchange(ref _errorLogged, 1) != 0)
        {
            return;
        }

        var detail = ex is IvrStoreException storeError
            ? storeError.Message
            : $"{ex.GetType().Name}: {ex.Message}";
        _log.Error($"[{_call.SipCallId}] call data was not saved: {detail}");
    }

    private static string Truncate(string text, int maxLength)
        => text.Length <= maxLength ? text : text[..maxLength];
}
