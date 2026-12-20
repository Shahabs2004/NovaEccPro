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

    public static async Task<EngineRuntime> StartAsync(string settingsPath, bool isService, CancellationToken cancellationToken)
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

        IvrStore? store = null;
        string? connectionString = null;
        string connectionSource = "none";
        var isDatabase = string.Equals(configuration.WorkflowSource, "Database", StringComparison.OrdinalIgnoreCase);

        var suiteWarnings = new List<string>();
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

            try
            {
                store = new IvrStore(connectionString!);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("The database connection string is not valid.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"The database is not reachable: {ex.Message}");
            }
        }

        var startup = await EngineStartup.CheckAsync(configuration, store, AppContext.BaseDirectory, cancellationToken).ConfigureAwait(false);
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
        if (isDatabase && store != null)
        {
            reloader = new EngineWorkflowReloader(
                configuration.WorkflowName,
                configuration,
                store,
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
            store,
            store,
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
        if (isDatabase && configuration.WorkflowReloadSeconds != 0 && store != null && reloader != null)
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