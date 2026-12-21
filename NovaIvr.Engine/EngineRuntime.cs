using Microsoft.Data.SqlClient;
using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>
/// Owns one running engine instance: configuration, SIP server, workflow holder and reload task.
/// Shared by the console path and the Windows service path so both use the same startup and
/// graceful-stop logic.
/// </summary>
public sealed class EngineRuntime
{
    public EngineConfiguration Configuration { get; }
    public SipTestServer Server { get; }
    public Task? ReloadTask { get; private set; }
    public CancellationTokenSource ShutdownCts { get; }
    public bool IsService { get; }
    public string Version { get; }

    public static RecordingActivityTracker SharedTracker { get; } = new();

    public int CallsRunningAtStop { get; private set; }
    public int CallsEndedByStop { get; private set; }

    private EngineRuntime(
        EngineConfiguration configuration,
        SipTestServer server,
        CancellationTokenSource shutdownCts,
        bool isService,
        string version)
    {
        Configuration = configuration;
        Server = server;
        ShutdownCts = shutdownCts;
        IsService = isService;
        Version = version;
    }

    /// <summary>
    /// Builds the suite.json warnings for one start: ignored secret-like key names, and a broken
    /// suite.json that was not needed because another source supplied the connection.
    /// Never includes a secret value.
    /// </summary>
    internal static IReadOnlyList<string> CollectSuiteWarnings(ConnectionResolution resolution)
    {
        var warnings = new List<string>();
        if (resolution.SecretKeysIgnored.Count > 0)
        {
            warnings.Add($"suite.json must not contain secrets; the key was ignored: {string.Join(", ", resolution.SecretKeysIgnored)}");
        }

        if (!resolution.SuiteValid
            && !string.IsNullOrWhiteSpace(resolution.SuiteError)
            && !string.IsNullOrWhiteSpace(resolution.ConnectionString))
        {
            warnings.Add($"The suite settings file '{resolution.SuitePath}' is invalid: {resolution.SuiteError}");
        }

        return warnings;
    }

    /// <summary>Writes each suite warning once to the engine log, and to the Event Log in service mode.</summary>
    internal static void WriteSuiteWarnings(IReadOnlyList<string> warnings, SipLog log, bool isService)
    {
        foreach (var warning in warnings)
        {
            log.Warn(warning);
            if (isService)
            {
                EngineEventLog.WriteWarning(warning);
            }
        }
    }

    public static Task<EngineRuntime> StartAsync(string settingsPath, bool isService, CancellationToken cancellationToken)
        => StartAsync(settingsPath, isService, cancellationToken, new EngineStartHooks());

    internal static async Task<EngineRuntime> StartAsync(string settingsPath, bool isService, CancellationToken cancellationToken, EngineStartHooks hooks)
    {
        EngineConfiguration configuration;
        try
        {
            configuration = EngineConfiguration.Load(settingsPath);
            configuration.Sip.Validate();
        }
        catch (SipTestConfigurationException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }

        IWorkflowStore? workflowStore = null;
        ICallStore? callStore = null;
        string? connectionString = null;
        string connectionSource = "none";
        var isDatabase = string.Equals(configuration.WorkflowSource, "Database", StringComparison.OrdinalIgnoreCase);

        var suiteWarnings = new List<string>();
        EngineStartupResult startup;
        if (isDatabase)
        {
            var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory);
            connectionSource = resolution.Source;
            suiteWarnings.AddRange(CollectSuiteWarnings(resolution));
            if (!resolution.SuiteValid && !string.IsNullOrWhiteSpace(resolution.SuiteError)
                && string.IsNullOrWhiteSpace(resolution.ConnectionString))
            {
                throw new InvalidOperationException(
                    $"The suite settings file '{resolution.SuitePath}' is invalid: {resolution.SuiteError}");
            }
            connectionString = resolution.ConnectionString;
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable, create appsettings.local.json next to the program, or configure suite.json.");
            }

            SqlConnectionStringBuilder connectionBuilder;
            try
            {
                connectionBuilder = new SqlConnectionStringBuilder(connectionString!);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("The database connection string is not valid.");
            }

            var databaseOutcome = await RunDatabaseStartupAsync(
                configuration,
                connectionString!,
                connectionBuilder.DataSource,
                connectionBuilder.InitialCatalog,
                connectionBuilder.Password,
                isService,
                cancellationToken,
                hooks).ConfigureAwait(false);
            startup = databaseOutcome.Result;
            workflowStore = databaseOutcome.Store;
            callStore = databaseOutcome.Store as ICallStore;

            if (!startup.IsValid || startup.Workflow == null)
            {
                var message = string.Join(Environment.NewLine, startup.Errors);
                if (databaseOutcome.WaitedSuffix != null)
                {
                    message = EngineDatabaseStartWait.Redact(
                        message + " " + databaseOutcome.WaitedSuffix, connectionString, connectionBuilder.Password);
                }

                if (databaseOutcome.WaitReported)
                {
                    throw new EngineDatabaseStartWaitException(message);
                }

                throw new InvalidOperationException(message);
            }
        }
        else
        {
            startup = await EngineStartup.CheckAsync(configuration, null, AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
        }

        foreach (var warning in startup.Warnings)
        {
            if (isService)
            {
                // Keep warnings out of the console in service mode; they are already in the engine log.
            }
            else
            {
                Console.WriteLine($"Warning: {warning}");
            }
        }

        if (!startup.IsValid || startup.Workflow == null)
        {
            var message = string.Join(Environment.NewLine, startup.Errors);
            throw new InvalidOperationException(message);
        }

        var version = Program.GetVersion();
        var settings = configuration.Sip;
        var logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");

        var displayOptions = new SipLogOptions
        {
            FilePrefix = "nova-ivr-engine-",
            StopMessage = "Stopping the engine.",
            LogDemoPrompt = false,
        };

        SipTestServer server;
        try
        {
            server = new SipTestServer(settings, logDirectory, displayOptions);
        }
        catch (SipTestConfigurationException ex)
        {
            throw new InvalidOperationException(ex.Message);
        }

        WriteSuiteWarnings(suiteWarnings, server.Log, isService);

        var initialSnapshot = new EngineWorkflowSnapshot(startup.Workflow!, startup.Published);
        var workflowHolder = new EngineWorkflowHolder(initialSnapshot);
        var callSettings = EngineCallSettings.FromSipSettings(settings) with
        {
            UnknownNumberBehavior = configuration.UnknownNumberBehavior,
        };

        EngineWorkflowReloader? reloader = null;
        if (isDatabase && workflowStore != null)
        {
            reloader = new EngineWorkflowReloader(
                configuration.WorkflowName,
                configuration,
                workflowStore,
                workflowHolder,
                server.Log,
                TimeProvider.System,
                configuration.WorkflowReloadSeconds);

            try
            {
                var loaded = await reloader.LoadAsync(CancellationToken.None).ConfigureAwait(false);
                if (loaded != null)
                {
                    workflowHolder.Swap(loaded);
                }
            }
            catch (Exception ex)
            {
                server.Log.Error($"workflow '{configuration.WorkflowName}' initial load failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        server.CallHandler = new EngineCallHandler(
            workflowHolder,
            callSettings,
            workflowStore,
            callStore,
            SharedTracker);

        if (!isService)
        {
            Program.PrintStartup(version, settingsPath, startup, settings, server, configuration, connectionString, connectionSource);
        }
        else
        {
            var workflowName = isDatabase ? configuration.WorkflowName : startup.WorkflowPath;
            var versionNumber = startup.Published?.VersionNumber;
            var reload = configuration.WorkflowReloadSeconds == 0
                ? "off"
                : $"every {configuration.WorkflowReloadSeconds} s";
            EngineEventLog.WriteInformation(
                $"NovaIvr.Engine {version} started. Workflow: {workflowName}, version {versionNumber}. Reload: {reload}.");
        }

        try
        {
            server.Start();
        }
        catch (SipTestConfigurationException ex)
        {
            server.Log.Error(ex.Message);
            server.Dispose();
            throw new InvalidOperationException(ex.Message);
        }

        var runtime = new EngineRuntime(configuration, server, new CancellationTokenSource(), isService, version);

        Task? reloadTask = null;
        var shutdownCts = runtime.ShutdownCts;
        if (isDatabase && configuration.WorkflowReloadSeconds != 0 && workflowStore != null && reloader != null)
        {
            reloadTask = Task.Run(() => reloader.RunAsync(shutdownCts.Token), shutdownCts.Token);
        }

        runtime.ReloadTask = reloadTask;

        if (!isService)
        {
            Console.WriteLine("Press Ctrl+C to stop.");
            Console.WriteLine("This program never places a call and never transfers. It waits for CUCM to call it.");
            Console.WriteLine("The SIP test program and this engine both listen on UDP 5060 by default. Run only one at a time.");
        }

        return runtime;
    }

    private sealed record DatabaseStartupOutcome(
        EngineStartupResult Result,
        IWorkflowStore? Store,
        string? WaitedSuffix,
        bool WaitReported);

    private static void WriteEventWarning(Action<string>? hook, string message)
    {
        if (hook != null)
        {
            hook(message);
        }
        else
        {
            EngineEventLog.WriteWarning(message);
        }
    }

    private static void WriteEventInformation(Action<string>? hook, string message)
    {
        if (hook != null)
        {
            hook(message);
        }
        else
        {
            EngineEventLog.WriteInformation(message);
        }
    }

    private static void WriteEventError(Action<string>? hook, string message)
    {
        if (hook != null)
        {
            hook(message);
        }
        else
        {
            EngineEventLog.WriteError(message);
        }
    }

    /// <summary>
    /// Runs the database startup check. In service mode a transient connection failure is retried
    /// with backoff until databaseStartWaitSeconds has passed. Console mode and permanent errors
    /// fail at once. Nothing here runs after startup.
    /// </summary>
    private static async Task<DatabaseStartupOutcome> RunDatabaseStartupAsync(
        EngineConfiguration configuration,
        string connectionString,
        string server,
        string database,
        string? password,
        bool isService,
        CancellationToken cancellationToken,
        EngineStartHooks hooks)
    {
        var factory = hooks.StoreFactory ?? (cs => new IvrStore(cs));
        var time = hooks.TimeProvider;
        var delay = hooks.Delay ?? ((span, token) => Task.Delay(span, time, token));
        var waitSeconds = isService ? configuration.DatabaseStartWaitSeconds : 0;
        var logger = isService
            ? new EngineStartupLog(
                hooks.LogDirectory ?? Path.Combine(AppContext.BaseDirectory, "logs"),
                configuration.Sip.LogLevel,
                hooks.LogLine)
            : null;

        try
        {
            DateTimeOffset? waitStart = null;
            var warningWritten = false;
            var coveredUntilSeconds = 0.0;
            var attempt = 0;
            const double sliceSafetySeconds = 5;

            void EnsureTimeCovered(double nowElapsedSeconds, double neededSeconds)
            {
                if (nowElapsedSeconds + neededSeconds <= coveredUntilSeconds - sliceSafetySeconds)
                {
                    return;
                }

                hooks.RequestAdditionalTime?.Invoke(EngineDatabaseStartWait.Slice);
                coveredUntilSeconds = nowElapsedSeconds + EngineDatabaseStartWait.Slice.TotalSeconds;
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempt++;

                IWorkflowStore store;
                try
                {
                    store = factory(connectionString);
                }
                catch (ArgumentException)
                {
                    throw new InvalidOperationException("The database connection string is not valid.");
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"The database is not reachable: {ex.Message}");
                }

                if (warningWritten && waitStart.HasValue)
                {
                    var elapsedBeforeAttempt = (time.GetUtcNow() - waitStart.Value).TotalSeconds;
                    EnsureTimeCovered(elapsedBeforeAttempt, 20);
                }

                var result = await EngineStartup.CheckAsync(configuration, store, AppContext.BaseDirectory, cancellationToken)
                    .ConfigureAwait(false);
                var failed = !result.IsValid || result.Workflow == null;

                if (!failed)
                {
                    if (warningWritten && waitStart.HasValue)
                    {
                        var elapsed = time.GetUtcNow() - waitStart.Value;
                        var line = $"Database reachable after {EngineDatabaseStartWait.FormatSeconds(elapsed)} s";
                        logger?.Info(line);
                        WriteEventInformation(hooks.EventInformation, line);
                    }

                    return new DatabaseStartupOutcome(result, store, null, false);
                }

                var error = result.DatabaseError;
                var transient = error != null && EngineDatabaseStartWait.IsTransient(error);

                if (!isService || waitSeconds <= 0 || !transient)
                {
                    if (warningWritten)
                    {
                        var message = EngineDatabaseStartWait.Redact(
                            string.Join(Environment.NewLine, result.Errors), connectionString, password);
                        logger?.Error(message);
                        WriteEventError(hooks.EventError, message);
                        return new DatabaseStartupOutcome(result, store, null, true);
                    }

                    return new DatabaseStartupOutcome(result, store, null, false);
                }

                waitStart ??= time.GetUtcNow();
                var elapsedSpan = time.GetUtcNow() - waitStart.Value;
                var detail = EngineDatabaseStartWait.FormatDetail(error!, server, database, connectionString, password);
                var attemptLine =
                    $"Waiting for the database (attempt {attempt}, elapsed {EngineDatabaseStartWait.FormatSeconds(elapsedSpan)} s of {waitSeconds} s): {detail}";
                logger?.Warn(attemptLine);
                if (!warningWritten)
                {
                    warningWritten = true;
                    WriteEventWarning(hooks.EventWarning, attemptLine);
                }

                var budget = TimeSpan.FromSeconds(waitSeconds);
                var remaining = budget - elapsedSpan;
                if (remaining <= TimeSpan.Zero)
                {
                    var baseMessage = string.Join(Environment.NewLine, result.Errors);
                    var suffix = $"Waited {EngineDatabaseStartWait.FormatSeconds(elapsedSpan)} s for the database before giving up.";
                    var full = EngineDatabaseStartWait.Redact(baseMessage + " " + suffix, connectionString, password);
                    logger?.Error(full);
                    WriteEventError(hooks.EventError, full);
                    return new DatabaseStartupOutcome(result, store, suffix, true);
                }

                var planned = EngineDatabaseStartWait.NextDelay(attempt);
                var wait = planned < remaining ? planned : remaining;
                EnsureTimeCovered(elapsedSpan.TotalSeconds, wait.TotalSeconds + 1);

                await delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            logger?.Dispose();
        }
    }

    public async Task StopAsync(Func<TimeSpan, Task>? requestAdditionalTime = null)
    {
        var server = Server;
        var reloadTask = ReloadTask;
        var shutdownCts = ShutdownCts;

        CallsRunningAtStop = server.ActiveCallCount;

        shutdownCts.Cancel();
        if (reloadTask != null)
        {
            try
            {
                await reloadTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                server.Log.Error($"workflow reload stopped with an error: {ex.GetType().Name}: {ex.Message}");
            }
        }

        server.BeginStop();

        await GracefulStop.WaitAsync(
            () => server.ActiveCallCount,
            Configuration.ServiceStopWaitSeconds,
            TimeProvider.System,
            CancellationToken.None,
            requestAdditionalTime).ConfigureAwait(false);

        CallsEndedByStop = server.ActiveCallCount;

        await server.StopAsync().ConfigureAwait(false);

        if (IsService)
        {
            EngineEventLog.WriteInformation(
                $"NovaIvr.Engine stopped. {CallsRunningAtStop} calls were still running; {CallsEndedByStop} ended by stop.");
        }
    }
}