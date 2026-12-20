using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaSuite;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
        {
            return await RunServiceHostAsync(args).ConfigureAwait(false);
        }

        var arguments = new List<string>(args);

        if (arguments.Contains("--cleanup-recordings"))
        {
            return await RunCleanupRecordingsAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--import-workflow"))
        {
            return await RunImportAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--blacklist-add"))
        {
            return await RunBlacklistAddAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--blacklist-remove"))
        {
            return await RunBlacklistRemoveAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--blacklist-list"))
        {
            return await RunBlacklistListAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--route-list"))
        {
            return await RunRouteListAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--route-add"))
        {
            return await RunRouteAddAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--route-remove"))
        {
            return await RunRouteRemoveAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--route-enable"))
        {
            return await RunRouteEnableAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--route-disable"))
        {
            return await RunRouteDisableAsync(arguments).ConfigureAwait(false);
        }

        if (arguments.Contains("--suite-show"))
        {
            return RunSuiteShow(arguments);
        }

        if (arguments.Count > 1)
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe [settings.json]");
            Console.Error.WriteLine("Without a settings file the program reads appsettings.json next to the program.");
            Console.Error.WriteLine("The workflow file is set by workflowFile in the settings file.");
            return 2;
        }

        var settingsPath = arguments.Count == 1
            ? arguments[0]
            : Path.Combine(AppContext.BaseDirectory, "appsettings.json");

        EngineRuntime? runtime = null;
        try
        {
            runtime = await EngineRuntime.StartAsync(settingsPath, false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        using var serverToDispose = runtime!.Server;

        Task? retentionTask = null;
        if (runtime.Configuration.RecordingRetentionDays > 0)
        {
            var retentionService = new RecordingRetentionBackgroundService(
                runtime.Configuration,
                EngineRuntime.SharedTracker,
                runtime.Server.Log);
            retentionTask = Task.Run(() => retentionService.RunAsync(runtime.ShutdownCts.Token), runtime.ShutdownCts.Token);
        }
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdownCts = runtime.ShutdownCts;
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdownCts.Cancel();
            stop.TrySetResult(true);
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            shutdownCts.Cancel();
            stop.TrySetResult(true);
        };

        try
        {
            await stop.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        await runtime.StopAsync().ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> RunServiceHostAsync(string[] args)
    {
        var settingsPath = args.Length == 1 ? args[0] : Path.Combine(AppContext.BaseDirectory, "appsettings.json");

        EngineConfiguration configuration;
        try
        {
            configuration = EngineConfiguration.Load(settingsPath);
            configuration.Sip.Validate();
        }
        catch (Exception ex)
        {
            EngineEventLog.WriteError($"NovaIvr.Engine failed to start: {ex.Message}");
            return 1;
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder(args);
        builder.UseWindowsService(options => options.ServiceName = "NovaIvrEngine");
        builder.ConfigureServices(services =>
        {
            services.Configure<Microsoft.Extensions.Hosting.HostOptions>(o =>
                o.ShutdownTimeout = TimeSpan.FromSeconds(configuration.ServiceStopWaitSeconds + 15));
            services.AddSingleton(new EngineServiceContext(settingsPath));
            services.AddHostedService<EngineHostedService>();
            if (configuration.RecordingRetentionDays > 0)
            {
                services.AddHostedService(sp =>
                    new RecordingRetentionBackgroundService(configuration, EngineRuntime.SharedTracker, null));
            }
        });

        try
        {
            await builder.Build().RunAsync().ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            EngineEventLog.WriteError($"NovaIvr.Engine failed to start: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunImportAsync(List<string> arguments)
    {
        string? file = null;
        string? name = null;
        var publish = arguments.Contains("--publish");

        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--import-workflow" && i + 1 < arguments.Count)
            {
                file = arguments[i + 1];
                i++;
            }
            else if (arguments[i] == "--name" && i + 1 < arguments.Count)
            {
                name = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --import-workflow <file.json> --name <name> [--publish]");
            return 2;
        }

        var importResolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory);
        if (importResolution.SecretKeysIgnored.Count > 0)
        {
            Console.Error.WriteLine($"Warning: suite.json must not contain secrets; the key was ignored: {string.Join(", ", importResolution.SecretKeysIgnored)}");
        }
        if (!importResolution.SuiteValid && !string.IsNullOrWhiteSpace(importResolution.SuiteError))
        {
            if (string.IsNullOrWhiteSpace(importResolution.ConnectionString))
            {
                Console.Error.WriteLine($"Error: The suite settings file '{importResolution.SuitePath}' is invalid: {importResolution.SuiteError}");
                return 1;
            }
            else
            {
                Console.Error.WriteLine($"Warning: The suite settings file '{importResolution.SuitePath}' is invalid: {importResolution.SuiteError}");
            }
        }
        var connectionString = importResolution.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Error: The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable, create appsettings.local.json next to the program, or configure suite.json.");
            return 1;
        }

        string json;
        try
        {
            json = File.ReadAllText(file!);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: The workflow file '{file}' cannot be read: {ex.Message}");
            return 1;
        }

        WorkflowDefinition definition;
        try
        {
            definition = WorkflowParser.Parse(json);
        }
        catch (WorkflowParseException ex)
        {
            Console.Error.WriteLine($"Error: The workflow file '{file}' is not valid: {ex.Message}");
            return 1;
        }

        var validation = WorkflowValidator.Validate(definition);
        if (!validation.IsValid)
        {
            foreach (var issue in validation.Errors)
            {
                Console.Error.WriteLine($"Error: Workflow validation error: {issue}");
            }

            return 1;
        }

        IvrStore store;
        try
        {
            store = new IvrStore(connectionString!);
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine("Error: The database connection string is not valid.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: The database is not reachable: {ex.Message}");
            return 1;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: The database is not reachable: {ex.Message}");
            return 1;
        }

        int workflowId;
        try
        {
            var workflows = await store.ListWorkflowsAsync().ConfigureAwait(false);
            var existing = workflows.FirstOrDefault(w => string.Equals(w.Name, name!.Trim(), StringComparison.Ordinal));
            if (existing == null)
            {
                workflowId = await store.CreateWorkflowAsync(name!.Trim()).ConfigureAwait(false);
            }
            else
            {
                workflowId = existing.Id;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: The database is not reachable: {ex.Message}");
            return 1;
        }

        try
        {
            await store.SaveDraftAsync(workflowId, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        if (!publish)
        {
            Console.WriteLine($"Draft saved for workflow '{name!.Trim()}' (workflow id {workflowId}).");
            return 0;
        }

        PublishResult result;
        try
        {
            result = await store.PublishAsync(workflowId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        if (!result.Succeeded || result.Version == null)
        {
            foreach (var issue in result.Errors)
            {
                Console.Error.WriteLine($"Error: Workflow validation error: {issue}");
            }

            return 1;
        }

        Console.WriteLine($"Published workflow '{name!.Trim()}' version {result.Version.VersionNumber}.");
        return 0;
    }

    private static async Task<int> RunBlacklistAddAsync(List<string> arguments)
    {
        string? number = null;
        string? note = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--blacklist-add" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                i++;
            }
            else if (arguments[i] == "--note" && i + 1 < arguments.Count)
            {
                note = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --blacklist-add <number> [--note <text>]");
            return 2;
        }

        var store = OpenStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            await store.AddBlacklistAsync(number, note, Environment.UserName).ConfigureAwait(false);
            Console.WriteLine($"Added {number.Trim()} to the blacklist.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunBlacklistRemoveAsync(List<string> arguments)
    {
        string? number = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--blacklist-remove" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --blacklist-remove <number>");
            return 2;
        }

        var store = OpenStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            if (await store.RemoveBlacklistAsync(number).ConfigureAwait(false))
            {
                Console.WriteLine($"Removed {number.Trim()} from the blacklist.");
                return 0;
            }

            Console.Error.WriteLine($"Error: The number '{number.Trim()}' is not in the blacklist.");
            return 1;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunBlacklistListAsync(List<string> arguments)
    {
        var store = OpenStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            var entries = await store.ListBlacklistAsync().ConfigureAwait(false);
            if (entries.Count == 0)
            {
                Console.WriteLine("The blacklist is empty.");
                return 0;
            }

            foreach (var entry in entries)
            {
                Console.WriteLine(
                    $"{entry.Number}\t{entry.Note ?? ""}\t{entry.CreatedUtc:O}\t{entry.CreatedBy ?? ""}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunRouteListAsync(List<string> arguments)
    {
        var store = OpenRouteStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            var entries = await store.ListEntryPointsAsync().ConfigureAwait(false);
            if (entries.Count == 0)
            {
                Console.WriteLine("The route table is empty.");
                return 0;
            }

            foreach (var entry in entries)
            {
                Console.WriteLine($"{entry.CalledNumber}\t{entry.WorkflowName}\t{(entry.Enabled ? "enabled" : "disabled")}");
            }

            return 0;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunRouteAddAsync(List<string> arguments)
    {
        string? number = null;
        string? workflowName = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--route-add" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                if (i + 2 < arguments.Count)
                {
                    workflowName = arguments[i + 2];
                }
                i += 2;
            }
        }

        if (string.IsNullOrWhiteSpace(number) || string.IsNullOrWhiteSpace(workflowName))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --route-add <number> <workflowName>");
            return 2;
        }

        var store = OpenRouteStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        int workflowId;
        try
        {
            var workflows = await store.ListWorkflowsAsync().ConfigureAwait(false);
            var existing = workflows.FirstOrDefault(w => string.Equals(w.Name, workflowName!.Trim(), StringComparison.Ordinal));
            if (existing == null)
            {
                Console.Error.WriteLine($"Error: Workflow '{workflowName!.Trim()}' was not found.");
                return 1;
            }

            workflowId = existing.Id;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            await store.SetEntryPointAsync(number!, workflowId).ConfigureAwait(false);
            Console.WriteLine($"Routed {number!.Trim()} to {workflowName!.Trim()}.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunRouteRemoveAsync(List<string> arguments)
    {
        string? number = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--route-remove" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --route-remove <number>");
            return 2;
        }

        var store = OpenRouteStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            if (await store.RemoveEntryPointAsync(number!).ConfigureAwait(false))
            {
                Console.WriteLine($"Removed route for {number!.Trim()}.");
                return 0;
            }

            Console.Error.WriteLine($"Error: The number '{number!.Trim()}' is not routed.");
            return 1;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static async Task<int> RunRouteEnableAsync(List<string> arguments)
    {
        string? number = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--route-enable" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --route-enable <number>");
            return 2;
        }

        return await SetRouteEnabledAsync(number!, true).ConfigureAwait(false);
    }

    private static async Task<int> RunRouteDisableAsync(List<string> arguments)
    {
        string? number = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--route-disable" && i + 1 < arguments.Count)
            {
                number = arguments[i + 1];
                i++;
            }
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            Console.Error.WriteLine("Usage: NovaIvr.Engine.exe --route-disable <number>");
            return 2;
        }

        return await SetRouteEnabledAsync(number!, false).ConfigureAwait(false);
    }

    private static async Task<int> SetRouteEnabledAsync(string number, bool enabled)
    {
        var store = OpenRouteStore(out var exitCode);
        if (store == null)
        {
            return exitCode;
        }

        try
        {
            if (!await store.HasExpectedSchemaAsync().ConfigureAwait(false))
            {
                Console.Error.WriteLine("Error: The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
                return 1;
            }
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }

        try
        {
            if (!await store.SetEntryPointEnabledAsync(number, enabled).ConfigureAwait(false))
            {
                Console.Error.WriteLine($"Error: The number '{number.Trim()}' is not routed.");
                return 1;
            }

            Console.WriteLine($"{(enabled ? "Enabled" : "Disabled")} route for {number.Trim()}.");
            return 0;
        }
        catch (Exception ex)
        {
            WriteStoreError(ex);
            return 1;
        }
    }

    private static int RunSuiteShow(List<string> arguments)
    {
        var suiteResult = SuiteSettingsReader.Load();
        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory);

        Console.WriteLine($"Suite folder: {SuiteSettingsReader.GetSuiteDirectory()}");
        Console.WriteLine($"suite.json: {(suiteResult.FileExists ? "present" : "missing")} (exists={(suiteResult.FileExists ? "true" : "false")})");

        var settings = suiteResult.Settings ?? new SuiteSettings();
        Console.WriteLine($"sqlServer: {settings.SqlServer ?? "(not set)"}");
        Console.WriteLine($"ivrDatabase: {settings.IvrDatabase}");
        Console.WriteLine($"encrypt: {settings.Encrypt}");
        Console.WriteLine($"trustServerCertificate: {settings.TrustServerCertificate}");
        Console.WriteLine($"connection source: {resolution.Source}");

        if (suiteResult.SecretKeysIgnored.Count > 0)
        {
            Console.WriteLine($"Warning: suite.json must not contain secrets; the key was ignored: {string.Join(", ", suiteResult.SecretKeysIgnored)}");
        }

        if (!suiteResult.IsValid)
        {
            Console.Error.WriteLine($"Error: The suite settings file '{suiteResult.Path}' is invalid: {suiteResult.Error}");
            return 1;
        }

        return 0;
    }

    /// <summary>Test hook: when set, the route CLI commands use this store instead of the SQL store.</summary>
    internal static Func<IRouteStore>? RouteStoreOverride { get; set; }

    private static IRouteStore? OpenRouteStore(out int exitCode)
    {
        exitCode = 0;
        if (RouteStoreOverride is not null)
        {
            return RouteStoreOverride();
        }

        var store = OpenStore(out exitCode);
        return store is null ? null : new IvrStoreRouteStore(store);
    }

    private static IvrStore? OpenStore(out int exitCode)
    {
        exitCode = 0;
        var resolution = EngineConfiguration.ResolveConnection(AppContext.BaseDirectory);
        if (resolution.SecretKeysIgnored.Count > 0)
        {
            Console.Error.WriteLine($"Warning: suite.json must not contain secrets; the key was ignored: {string.Join(", ", resolution.SecretKeysIgnored)}");
        }
        if (!resolution.SuiteValid && !string.IsNullOrWhiteSpace(resolution.SuiteError))
        {
            if (string.IsNullOrWhiteSpace(resolution.ConnectionString))
            {
                Console.Error.WriteLine($"Error: The suite settings file '{resolution.SuitePath}' is invalid: {resolution.SuiteError}");
                exitCode = 1;
                return null;
            }
            else
            {
                Console.Error.WriteLine($"Warning: The suite settings file '{resolution.SuitePath}' is invalid: {resolution.SuiteError}");
            }
        }
        var connectionString = resolution.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Error: The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable, create appsettings.local.json next to the program, or configure suite.json.");
            exitCode = 1;
            return null;
        }

        try
        {
            return new IvrStore(connectionString!);
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine("Error: The database connection string is not valid.");
            exitCode = 1;
            return null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: The database is not reachable: {ex.Message}");
            exitCode = 1;
            return null;
        }
    }

    private static void WriteStoreError(Exception ex)
    {
        if (ex is IvrStoreException)
        {
            Console.Error.WriteLine($"Error: The database is not reachable: {ex.Message}");
        }
        else
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
        }
    }

    private static async Task<int> RunCleanupRecordingsAsync(List<string> arguments)
    {
        var dryRun = arguments.Contains("--dry-run");

        string? settingsPath = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] == "--cleanup-recordings" || arguments[i] == "--dry-run")
            {
                continue;
            }

            if (!arguments[i].StartsWith("--", StringComparison.Ordinal))
            {
                settingsPath = arguments[i];
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        }

        EngineConfiguration configuration;
        try
        {
            configuration = EngineConfiguration.Load(settingsPath!);
            configuration.Sip.Validate();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        if (configuration.RecordingRetentionDays != 0
            && (configuration.RecordingRetentionDays < 1 || configuration.RecordingRetentionDays > 3650))
        {
            Console.Error.WriteLine("Error: recordingRetentionDays must be 0 or between 1 and 3650.");
            return 1;
        }

        if (configuration.RecordingCleanupIntervalMinutes < 5 || configuration.RecordingCleanupIntervalMinutes > 1440)
        {
            Console.Error.WriteLine("Error: recordingCleanupIntervalMinutes must be between 5 and 1440.");
            return 1;
        }

        if (configuration.RecordingRetentionDays == 0)
        {
            Console.WriteLine("Retention is off (recordingRetentionDays = 0). Nothing to do.");
            return 0;
        }

        var root = RecordingCleanup.ResolveRecordingsRoot(configuration.Sip.RecordingsFolder);
        Console.WriteLine("Running calls are protected by the 24 hour margin only.");

        try
        {
            var result = await RecordingCleanup.RunPassAsync(
                root,
                EngineRuntime.SharedTracker,
                configuration.RecordingRetentionDays,
                DateTimeOffset.UtcNow,
                dryRun,
                CancellationToken.None).ConfigureAwait(false);

            if (dryRun)
            {
                Console.WriteLine(
                    $"Dry run: {result.FilesDeleted} file(s) would be deleted ({result.TotalSizeBytes} bytes), " +
                    $"{result.FoldersRemoved} folder(s) would be removed; errors {result.Errors}; skipped active {result.SkippedActive}.");
            }
            else
            {
                Console.WriteLine(
                    $"Deleted {result.FilesDeleted} file(s), removed {result.FoldersRemoved} folder(s), " +
                    $"freed {result.BytesFreed} bytes; errors {result.Errors}; skipped active {result.SkippedActive}.");
            }

            return result.Errors > 0 ? 1 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    public static string GetVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            return plus < 0 ? informational : informational[..plus];
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public static void PrintStartup(
        string version,
        string settingsPath,
        EngineStartupResult startup,
        SipTestSettings settings,
        SipTestServer server,
        EngineConfiguration configuration,
        string? connectionString,
        string? connectionSource = null)
    {
        var workflow = startup.Workflow!;
        var audioFolder = server.Prompts.Folder;
        var recordingsFolder = Path.IsPathRooted(settings.RecordingsFolder)
            ? Path.GetFullPath(settings.RecordingsFolder)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, settings.RecordingsFolder));

        Console.WriteLine($"NOVA IVR Engine {version}");
        Console.WriteLine($"Settings file: {Path.GetFullPath(settingsPath)}");
        Console.WriteLine($"Workflow source: {configuration.WorkflowSource}");
        if (string.Equals(configuration.WorkflowSource, "Database", StringComparison.OrdinalIgnoreCase))
        {
                        Console.WriteLine($"Workflow name: {configuration.WorkflowName}");
            Console.WriteLine($"  workflow version: {startup.Published?.VersionNumber}");
            if (configuration.WorkflowReloadSeconds == 0)
            {
                Console.WriteLine("  workflow reload: off");
            }
            else
            {
                Console.WriteLine($"  workflow reload: every {configuration.WorkflowReloadSeconds} s");
            }
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                try
                {
                    var builder = new SqlConnectionStringBuilder(connectionString);
                    Console.WriteLine($"Database server: {builder.DataSource}");
                    Console.WriteLine($"Database name: {builder.InitialCatalog}");
                }
                catch
                {
                }
            }
            if (!string.IsNullOrWhiteSpace(connectionSource))
            {
                Console.WriteLine($"connection: {connectionSource}");
            }
        }
                else
        {
            Console.WriteLine($"Workflow file: {startup.WorkflowPath}");
            Console.WriteLine("  workflow reload: off");
        }

        Console.WriteLine($"  workflow: '{workflow.Name}', {workflow.Steps.Count} steps, start step '{workflow.StartStepId}'");
        Console.WriteLine($"  listen: {settings.ListenIp}:{settings.SipPort} (UDP)");
        if (settings.ListenIp == "0.0.0.0")
        {
            Console.WriteLine("  listen address 0.0.0.0 means every IPv4 address of this computer");
        }

        Console.WriteLine($"  media address in SDP: {settings.MediaIp}");
        Console.WriteLine($"  RTP ports: {settings.RtpPortStart}-{settings.RtpPortEnd}");
        Console.WriteLine($"  allowed peers: {string.Join(", ", settings.AllowedPeers)}");
        Console.WriteLine($"  accepted numbers: {string.Join(", ", settings.AcceptedNumbers)} (other numbers get 404)");
        Console.WriteLine($"  audio folder: {audioFolder} (shared with the SIP test program for now)");
        Console.WriteLine($"  recordings folder: {recordingsFolder}");
        if (configuration.RecordingRetentionDays <= 0)
        {
            Console.WriteLine("  recording retention: keep forever");
        }
        else
        {
            Console.WriteLine($"  recording retention: {configuration.RecordingRetentionDays} days");
        }
        Console.WriteLine($"  key values in the log: {settings.LogKeyValues}");
        Console.WriteLine($"  hang up delay: {settings.HangUpDelayMilliseconds} ms");
        Console.WriteLine($"  max call length: {settings.MaxCallSeconds} s");
        Console.WriteLine($"  max concurrent calls: {settings.MaxConcurrentCalls}");
        Console.WriteLine($"  log level: {settings.LogLevel}");
        Console.WriteLine($"Log file: {server.Log.FilePath ?? "(console only)"}");
    }
}
