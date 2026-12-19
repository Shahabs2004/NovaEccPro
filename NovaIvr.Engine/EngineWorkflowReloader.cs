using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Polls the database for a new published version of the configured workflow and activates it
/// without restarting the engine. Runs in a background task that stops when the token is cancelled.
/// Entry points are reloaded in the same poll, so each call uses one immutable snapshot.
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

    /// <summary>Performs one poll: cheap version/entry-point check, then full load and validation when changed.</summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken = default)
    {
        // Load the entry points first (also detects DB failures).
        IReadOnlyList<EntryPoint> entryPoints;
        try
        {
            entryPoints = await _store.ListEntryPointsAsync(cancellationToken).ConfigureAwait(false);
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

        var enabledEntryPoints = entryPoints.Where(e => e.Enabled).ToList();

        // Unique workflow names that need a published version.
        var names = new HashSet<string>(StringComparer.Ordinal) { _name };
        foreach (var ep in enabledEntryPoints)
        {
            if (!string.IsNullOrWhiteSpace(ep.WorkflowName))
            {
                names.Add(ep.WorkflowName.Trim());
            }
        }

        // Cheap version check for every referenced workflow.
        var versions = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var n in names)
        {
            int? latest;
            try
            {
                latest = await _store.GetPublishedVersionNumberAsync(n, cancellationToken).ConfigureAwait(false);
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

            versions[n] = latest;
        }

        var current = _holder.Current;

        // Detect changes in the entry-point map.
        bool changed = enabledEntryPoints.Count != current.Routes.Count;
        if (!changed)
        {
            foreach (var ep in enabledEntryPoints)
            {
                if (!current.Routes.TryGetValue(ep.CalledNumber.Trim(), out var currentName)
                    || !string.Equals(currentName, ep.WorkflowName.Trim(), StringComparison.Ordinal))
                {
                    changed = true;
                    break;
                }
            }
        }

        // Detect version changes.
        if (!changed)
        {
            if (versions.TryGetValue(_name, out var defaultVersion)
                && defaultVersion != current.Published?.VersionNumber)
            {
                changed = true;
            }
        }

        if (!changed)
        {
            foreach (var (workflowName, version) in versions)
            {
                if (string.Equals(workflowName, _name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (current.PublishedByName.TryGetValue(workflowName, out var currentPublished))
                {
                    if (currentPublished.VersionNumber != version)
                    {
                        changed = true;
                        break;
                    }
                }
                else if (version.HasValue)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
        {
            return;
        }

        var loaded = await LoadAsync(enabledEntryPoints, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return;
        }

        var oldVersion = _holder.Current.Published?.VersionNumber;
        _holder.Swap(loaded);
        _log?.Info($"workflow '{_name}' switched from version {oldVersion} to version {loaded.Published?.VersionNumber}.");
    }

    /// <summary>Loads one full snapshot (default workflow + enabled entry points) or returns null when it cannot be activated.</summary>
    public async Task<EngineWorkflowSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EntryPoint> entryPoints;
        try
        {
            entryPoints = await _store.ListEntryPointsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            HandleDbFailure(ex);
            return null;
        }

        if (_dbFailing)
        {
            _dbFailing = false;
            _log?.Info($"workflow '{_name}' database recovered.");
        }

        return await LoadAsync(entryPoints.Where(e => e.Enabled), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads one full snapshot (default workflow + enabled entry points) or returns null when it cannot be activated.</summary>
    public async Task<EngineWorkflowSnapshot?> LoadAsync(IEnumerable<EntryPoint> enabledEntryPoints, CancellationToken cancellationToken = default)
    {
        PublishedWorkflow? defaultPublished;
        try
        {
            defaultPublished = await _store.GetPublishedByNameAsync(_name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsDatabaseException(ex))
        {
            HandleDbFailure(ex);
            return null;
        }

        if (_dbFailing)
        {
            _dbFailing = false;
            _log?.Info($"workflow '{_name}' database recovered.");
        }

        if (defaultPublished is null)
        {
            if (!_missingLogged)
            {
                _log?.Warn($"Workflow '{_name}' has no published version.");
                _missingLogged = true;
            }

            return null;
        }

        _missingLogged = false;

        var defaultResult = EngineStartup.CheckPublishedWorkflow(_configuration, defaultPublished);
        if (!defaultResult.IsValid || defaultResult.Workflow is null)
        {
            if (_lastInvalidVersion != defaultPublished.VersionNumber)
            {
                var problems = string.Join("; ", defaultResult.Errors);
                _log?.Error($"workflow '{_name}' version {defaultPublished.VersionNumber} is invalid: {problems}");
                _lastInvalidVersion = defaultPublished.VersionNumber;
            }

            return null;
        }

        _lastInvalidVersion = null;

        var routeMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var workflows = new Dictionary<string, WorkflowDefinition>(StringComparer.Ordinal);
        var publishedMap = new Dictionary<string, EnginePublishedWorkflow>(StringComparer.Ordinal);

        workflows[_name] = defaultResult.Workflow!;
        publishedMap[_name] = defaultResult.Published!;

        foreach (var ep in enabledEntryPoints)
        {
            var number = ep.CalledNumber.Trim();
            var workflowName = ep.WorkflowName.Trim();
            if (number.Length == 0 || workflowName.Length == 0)
            {
                continue;
            }

            if (routeMap.ContainsKey(number))
            {
                continue;
            }

            routeMap[number] = workflowName;

            if (workflows.ContainsKey(workflowName))
            {
                continue;
            }

            PublishedWorkflow? published;
            try
            {
                published = await _store.GetPublishedByNameAsync(workflowName, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsDatabaseException(ex))
            {
                HandleDbFailure(ex);
                return null;
            }

            if (_dbFailing)
            {
                _dbFailing = false;
                _log?.Info($"workflow '{_name}' database recovered.");
            }

            if (published is null)
            {
                continue;
            }

            var result = EngineStartup.CheckPublishedWorkflow(_configuration, published);
            if (!result.IsValid || result.Workflow is null)
            {
                continue;
            }

            workflows[workflowName] = result.Workflow!;
            publishedMap[workflowName] = result.Published!;
        }

        return new EngineWorkflowSnapshot(
            defaultResult.Workflow!,
            defaultResult.Published,
            routeMap,
            workflows,
            publishedMap);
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
