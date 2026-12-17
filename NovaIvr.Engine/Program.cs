using System.Reflection;
using Microsoft.Data.SqlClient;
using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var arguments = new List<string>(args);

        if (arguments.Contains("--import-workflow"))
        {
            return await RunImportAsync(arguments).ConfigureAwait(false);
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

        EngineConfiguration configuration;
        try
        {
            configuration = EngineConfiguration.Load(settingsPath);
            configuration.Sip.Validate();
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        IWorkflowStore? store = null;
        string? connectionString = null;
        var isDatabase = string.Equals(configuration.WorkflowSource, "Database", StringComparison.OrdinalIgnoreCase);

        if (isDatabase)
        {
            connectionString = EngineConfiguration.ResolveConnectionString(AppContext.BaseDirectory);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                Console.Error.WriteLine("Error: The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable or create appsettings.local.json next to the program.");
                return 1;
            }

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
        }

        var startup = await EngineStartup.CheckAsync(configuration, store, AppContext.BaseDirectory).ConfigureAwait(false);
        foreach (var warning in startup.Warnings)
        {
            Console.WriteLine($"Warning: {warning}");
        }

        if (!startup.IsValid || startup.Workflow == null)
        {
            foreach (var error in startup.Errors)
            {
                Console.Error.WriteLine($"Error: {error}");
            }

            return 1;
        }

        var version = GetVersion();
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
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }

        server.CallHandler = new EngineCallHandler(startup.Workflow, EngineCallSettings.FromSipSettings(settings));

        PrintStartup(version, settingsPath, startup, settings, server, configuration, connectionString);

        try
        {
            server.Start();
        }
        catch (SipTestConfigurationException ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            server.Log.Error(ex.Message);
            server.Dispose();
            return 1;
        }

        Console.WriteLine("Press Ctrl+C to stop.");
        Console.WriteLine("This program never places a call and never transfers. It waits for CUCM to call it.");
        Console.WriteLine("The SIP test program and this engine both listen on UDP 5060 by default. Run only one at a time.");

        using var serverToDispose = server;
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.TrySetResult(true);
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.TrySetResult(true);

        await stop.Task;
        await server.StopAsync();
        return 0;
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

        var connectionString = EngineConfiguration.ResolveConnectionString(AppContext.BaseDirectory);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Error: The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable or create appsettings.local.json next to the program.");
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

    private static void PrintStartup(
        string version,
        string settingsPath,
        EngineStartupResult startup,
        SipTestSettings settings,
        SipTestServer server,
        EngineConfiguration configuration,
        string? connectionString)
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
        }
        else
        {
            Console.WriteLine($"Workflow file: {startup.WorkflowPath}");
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
        Console.WriteLine($"  key values in the log: {settings.LogKeyValues}");
        Console.WriteLine($"  hang up delay: {settings.HangUpDelayMilliseconds} ms");
        Console.WriteLine($"  max call length: {settings.MaxCallSeconds} s");
        Console.WriteLine($"  max concurrent calls: {settings.MaxConcurrentCalls}");
        Console.WriteLine($"  log level: {settings.LogLevel}");
        Console.WriteLine($"Log file: {server.Log.FilePath ?? "(console only)"}");
    }
}
