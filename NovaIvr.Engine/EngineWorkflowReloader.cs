using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Polls the database for a new published version of the configured workflow and activates it
/// without restarting the engine. Runs in a background task that stops when the token is cancelled.
/// </summary>
public sealed class EngineWorkflowReloader
{
    private readonly string _name;
    private readonly EngineConfiguration _configuration;
    private readonly IWorkflowStore _store;
    private readonly EngineWorkflowHolder _holder;
    private readonly SipLog? _log;
    private readonly TimeProvider _time;
    private readonly int _intervalSeconds;

    private bool _dbFailing;
    private bool _missingLogged;
    private int? _lastInvalidVersion;
    private bool _unexpectedFailing;
    private string? _lastUnexpectedMessage;

    public EngineWorkflowReloader(
        string workflowName,
        EngineConfiguration configuration,
        IWorkflowStore store,
        EngineWorkflowHolder holder,
        SipLog? log,
        TimeProvider time,
        int intervalSeconds)
    {
        _name = workflowName?.Trim() ?? "";
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _holder = holder ?? throw new ArgumentNullException(nameof(holder));
        _log = log;
        _time = time ?? TimeProvider.System;
        _intervalSeconds = intervalSeconds;
    }

    /// <summary>Runs the poll loop until the token is cancelled.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        if (_intervalSeconds <= 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_intervalSeconds), _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                throw;
            }

            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await PollOnceAsync(stoppingToken).ConfigureAwait(false);

                if (_unexpectedFailing)
                {
                    _unexpectedFailing = false;
                    _lastUnexpectedMessage = null;
                    _log?.Info($"workflow '{_name}' reload recovered.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var message = $"{ex.GetType().Name}: {ex.Message}";
                if (!_unexpectedFailing || !string.Equals(_lastUnexpectedMessage, message, StringComparison.Ordinal))
                {
                    _log?.Error($"workflow '{_name}' reload poll failed: {message}");
                }

                _unexpectedFailing = true;
                _lastUnexpectedMessage = message;
            }
        }
    }

    /// <summary>Performs one poll: cheap version check, then full load and validation when changed.</summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken = default)
    {
        int? latest;
        try
        {
            latest = await _store.GetPublishedVersionNumberAsync(_name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            HandleDbFailure(ex);
            return;
        }

        if (_dbFailing)
        {
            _dbFailing = false;
            _log?.Info($"workflow '{_name}' database recovered.");
        }

        if (latest is null)
        {
            if (!_missingLogged)
            {
                _log?.Warn($"Workflow '{_name}' has no published version.");
                _missingLogged = true;
            }

            return;
        }

        _missingLogged = false;

        var active = _holder.Current.Published?.VersionNumber;
        if (latest == active)
        {
            return;
        }

        PublishedWorkflow? published;
        try
        {
            published = await _store.GetPublishedByNameAsync(_name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            HandleDbFailure(ex);
            return;
        }

        if (_dbFailing)
        {
            _dbFailing = false;
            _log?.Info($"workflow '{_name}' database recovered.");
        }

        if (published is null)
        {
            if (!_missingLogged)
            {
                _log?.Warn($"Workflow '{_name}' has no published version.");
                _missingLogged = true;
            }

            return;
        }

        var result = EngineStartup.CheckPublishedWorkflow(_configuration, published);
        if (!result.IsValid || result.Workflow is null)
        {
            if (_lastInvalidVersion != published.VersionNumber)
            {
                var problems = string.Join("; ", result.Errors);
                _log?.Error($"workflow '{_name}' version {published.VersionNumber} is invalid: {problems}");
                _lastInvalidVersion = published.VersionNumber;
            }

            return;
        }

        _lastInvalidVersion = null;

        var oldVersion = _holder.Current.Published?.VersionNumber;
        var newSnapshot = new EngineWorkflowSnapshot(result.Workflow, result.Published);
        _holder.Swap(newSnapshot);
        _log?.Info($"workflow '{_name}' switched from version {oldVersion} to version {published.VersionNumber}.");
    }

    private void HandleDbFailure(Exception ex)
    {
        if (_dbFailing)
        {
            return;
        }

        _dbFailing = true;
        _log?.Error($"workflow '{_name}' database failed: {ex.Message}");
    }

    private static bool IsDatabaseException(Exception ex) =>
        ex is IvrStoreException or System.Data.Common.DbException;
}
