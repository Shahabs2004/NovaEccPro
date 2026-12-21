using System.Text.Json;
using Microsoft.Data.SqlClient;
using NovaIvr.Telephony;
using NovaSuite;

namespace NovaIvr.Engine;

/// <summary>
/// The engine settings: the SIP and media settings of the telephony layer plus the workflow file.
/// The settings file is flat JSON, with the same key names as the SIP test program.
/// </summary>
public sealed class EngineConfiguration
{
    public const string DefaultAudioFolder = @"C:\NovaIvr.Sip\Audio";
    public const string DefaultWorkflowFile = "sample-workflow.json";

    /// <summary>
    /// Settings keys that the engine reads and uses. Any other key in appsettings.json is ignored
    /// by the engine (the workflow decides those values) and produces a startup warning.
    /// </summary>
    public static readonly HashSet<string> UsedSettingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "listenIp", "sipPort", "transport", "mediaIp", "rtpPortStart", "rtpPortEnd",
        "allowedPeers", "acceptedNumbers", "workflowFile", "audioFolder", "maxPromptSeconds",
        "logKeyValues", "recordingsFolder", "recordStartBeep", "recordInitialSilenceTimeoutSeconds",
        "recordSilenceThresholdDb", "minFreeDiskMegabytes", "hangUpDelayMilliseconds",
        "maxCallSeconds", "maxConcurrentCalls", "logLevel",
        "workflowSource", "workflowName", "workflowReloadSeconds",
        "serviceStopWaitSeconds",
        "recordingRetentionDays", "recordingCleanupIntervalMinutes",
        "unknownNumberBehavior", "databaseStartWaitSeconds",
    };

    public const string DefaultWorkflowSource = "File";

    public const int DefaultDatabaseStartWaitSeconds = 300;

    public SipTestSettings Sip { get; init; } = new() { AudioFolder = DefaultAudioFolder };

    public string WorkflowFile { get; init; } = DefaultWorkflowFile;

    public string WorkflowSource { get; init; } = DefaultWorkflowSource;

    public string WorkflowName { get; init; } = "";

    public int WorkflowReloadSeconds { get; init; } = 30;

    public bool HasWorkflowReloadSeconds { get; init; }

    public int ServiceStopWaitSeconds { get; init; } = 30;

    public bool HasServiceStopWaitSeconds { get; init; }

    public int RecordingRetentionDays { get; init; } = 0;

    public bool HasRecordingRetentionDays { get; init; }

    public int RecordingCleanupIntervalMinutes { get; init; } = 60;

    public bool HasRecordingCleanupIntervalMinutes { get; init; }

    public int DatabaseStartWaitSeconds { get; init; } = DefaultDatabaseStartWaitSeconds;

    public bool HasDatabaseStartWaitSeconds { get; init; }

    public string UnknownNumberBehavior { get; init; } = "Default";

    public bool HasUnknownNumberBehavior { get; init; }

    public string SettingsPath { get; init; } = "";

    public IReadOnlyList<string> UnusedSettingKeys { get; init; } = Array.Empty<string>();

    public static EngineConfiguration Load(string path)
    {
        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(AppContext.BaseDirectory, path);
        }

        path = Path.GetFullPath(path);

        var sip = SipTestSettings.Load(path);

        string? workflowFile = null;
        string? workflowSource = null;
        string? workflowName = null;
        var hasAudioFolder = false;
        int? workflowReloadSeconds = null;
        var hasWorkflowReloadSeconds = false;
        int? serviceStopWaitSeconds = null;
        var hasServiceStopWaitSeconds = false;
        int? recordingRetentionDays = null;
        var hasRecordingRetentionDays = false;
        int? recordingCleanupIntervalMinutes = null;
        var hasRecordingCleanupIntervalMinutes = false;
        int? databaseStartWaitSeconds = null;
        var hasDatabaseStartWaitSeconds = false;
        string? unknownNumberBehavior = null;
        var hasUnknownNumberBehavior = false;
        var unusedSettingKeys = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (string.Equals(property.Name, "workflowFile", StringComparison.OrdinalIgnoreCase))
                    {
                        workflowFile = property.Value.ValueKind == JsonValueKind.String
                            ? property.Value.GetString()
                            : null;
                    }
                    else if (string.Equals(property.Name, "workflowSource", StringComparison.OrdinalIgnoreCase))
                    {
                        workflowSource = property.Value.ValueKind == JsonValueKind.String
                            ? property.Value.GetString()
                            : null;
                    }
                    else if (string.Equals(property.Name, "workflowName", StringComparison.OrdinalIgnoreCase))
                    {
                        workflowName = property.Value.ValueKind == JsonValueKind.String
                            ? property.Value.GetString()
                            : null;
                    }
                    else if (string.Equals(property.Name, "workflowReloadSeconds", StringComparison.OrdinalIgnoreCase))
                    {
                        hasWorkflowReloadSeconds = true;
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var parsed))
                        {
                            workflowReloadSeconds = parsed;
                        }
                        else
                        {
                            workflowReloadSeconds = int.MinValue;
                        }
                    }
                    else if (string.Equals(property.Name, "serviceStopWaitSeconds", StringComparison.OrdinalIgnoreCase))
                    {
                        hasServiceStopWaitSeconds = true;
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var parsed))
                        {
                            serviceStopWaitSeconds = parsed;
                        }
                        else
                        {
                            serviceStopWaitSeconds = int.MinValue;
                        }
                    }
                    else if (string.Equals(property.Name, "recordingRetentionDays", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRecordingRetentionDays = true;
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var parsed))
                        {
                            recordingRetentionDays = parsed;
                        }
                        else
                        {
                            recordingRetentionDays = int.MinValue;
                        }
                    }
                    else if (string.Equals(property.Name, "recordingCleanupIntervalMinutes", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRecordingCleanupIntervalMinutes = true;
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var parsed))
                        {
                            recordingCleanupIntervalMinutes = parsed;
                        }
                        else
                        {
                            recordingCleanupIntervalMinutes = int.MinValue;
                        }
                    }
                    else if (string.Equals(property.Name, "databaseStartWaitSeconds", StringComparison.OrdinalIgnoreCase))
                    {
                        hasDatabaseStartWaitSeconds = true;
                        if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var parsedWait))
                        {
                            databaseStartWaitSeconds = parsedWait;
                        }
                        else
                        {
                            databaseStartWaitSeconds = int.MinValue;
                        }
                    }
                    else if (string.Equals(property.Name, "unknownNumberBehavior", StringComparison.OrdinalIgnoreCase))
                    {
                        hasUnknownNumberBehavior = true;
                        unknownNumberBehavior = property.Value.ValueKind == JsonValueKind.String
                            ? property.Value.GetString()
                            : null;
                    }
                    else if (string.Equals(property.Name, "audioFolder", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAudioFolder = true;
                    }

                    if (!UsedSettingKeys.Contains(property.Name))
                    {
                        unusedSettingKeys.Add(property.Name);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // SipTestSettings.Load already reports invalid JSON with a clear message.
        }

        if (!hasAudioFolder)
        {
            sip.AudioFolder = DefaultAudioFolder;
        }

        if (string.IsNullOrWhiteSpace(workflowFile))
        {
            workflowFile = DefaultWorkflowFile;
        }

        if (string.IsNullOrWhiteSpace(workflowSource))
        {
            workflowSource = DefaultWorkflowSource;
        }

        var resolvedReload = workflowReloadSeconds ?? 30;
        var resolvedStopWait = serviceStopWaitSeconds ?? 30;
        var resolvedRetention = recordingRetentionDays ?? 0;
        var resolvedInterval = recordingCleanupIntervalMinutes ?? 60;
        var resolvedUnknown = string.IsNullOrWhiteSpace(unknownNumberBehavior) ? "Default" : unknownNumberBehavior!;
        var resolvedDatabaseStartWait = databaseStartWaitSeconds ?? DefaultDatabaseStartWaitSeconds;

        return new EngineConfiguration
        {
            Sip = sip,
            WorkflowFile = workflowFile,
            WorkflowSource = workflowSource,
            WorkflowName = workflowName ?? "",
            WorkflowReloadSeconds = resolvedReload,
            HasWorkflowReloadSeconds = hasWorkflowReloadSeconds,
            ServiceStopWaitSeconds = resolvedStopWait,
            HasServiceStopWaitSeconds = hasServiceStopWaitSeconds,
            RecordingRetentionDays = resolvedRetention,
            HasRecordingRetentionDays = hasRecordingRetentionDays,
            RecordingCleanupIntervalMinutes = resolvedInterval,
            HasRecordingCleanupIntervalMinutes = hasRecordingCleanupIntervalMinutes,
            UnknownNumberBehavior = resolvedUnknown,
            HasUnknownNumberBehavior = hasUnknownNumberBehavior,
            DatabaseStartWaitSeconds = resolvedDatabaseStartWait,
            HasDatabaseStartWaitSeconds = hasDatabaseStartWaitSeconds,
            SettingsPath = path,
            UnusedSettingKeys = unusedSettingKeys,
        };
    }

    /// <summary>The workflow path. A relative name is taken from the program folder.</summary>
    public string ResolveWorkflowPath(string? baseDirectory = null)
    {
        if (Path.IsPathRooted(WorkflowFile))
        {
            return Path.GetFullPath(WorkflowFile);
        }

        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        return Path.GetFullPath(Path.Combine(root, WorkflowFile));
    }

    /// <summary>
    /// Resolves the SQL connection string. The environment variable wins; then an optional
    /// appsettings.local.json next to the program (gitignored); then suite.json.
    /// Returns null when none is set.
    /// </summary>
    public static string? ResolveConnectionString(string? baseDirectory = null, string? suiteDirectory = null)
    {
        return ResolveConnection(baseDirectory, suiteDirectory).ConnectionString;
    }

    /// <summary>
    /// Resolves the SQL connection string together with its source and any suite.json problem.
    /// A broken suite.json that is not needed (because (a) or (b) supplied the connection) is
    /// reported in <see cref="ConnectionResolution.SuiteError"/> without failing resolution.
    /// </summary>
    public static ConnectionResolution ResolveConnection(string? baseDirectory = null, string? suiteDirectory = null)
    {
        var suiteResult = SuiteSettingsReader.Load(suiteDirectory);

        string? connectionString = null;
        var source = "none";
        var suiteError = suiteResult.IsValid ? null : suiteResult.Error;

        var fromEnv = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            connectionString = fromEnv!.Trim();
            source = "environment variable";
        }
        else
        {
            var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
            var localPath = Path.Combine(root, "appsettings.local.json");
            var localUsed = false;
            if (File.Exists(localPath))
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(localPath), new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });

                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("connectionString", out var value)
                        && value.ValueKind == JsonValueKind.String)
                    {
                        var text = value.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            connectionString = text!.Trim();
                            source = "appsettings.local.json";
                            localUsed = true;
                        }
                    }
                }
                catch (JsonException)
                {
                    // Ignore a broken local file; the caller reports the missing connection string.
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            if (!localUsed)
            {
                if (!suiteResult.IsValid)
                {
                    // (c) needed but broken: leave connection null, report error.
                }
                else if (suiteResult.Settings?.SqlServer is { Length: > 0 } sqlServer)
                {
                    var s = suiteResult.Settings!;
                    var builder = new SqlConnectionStringBuilder
                    {
                        DataSource = sqlServer,
                        InitialCatalog = s.IvrDatabase,
                        IntegratedSecurity = true,
                        Encrypt = s.Encrypt,
                        TrustServerCertificate = s.TrustServerCertificate,
                    };
                    // Keep the short keyword form used in the docs and tests
                    // ("Server=...;Database=..."). Values cannot contain '=' or ';'.
                    connectionString = builder.ConnectionString
                        .Replace("Data Source=", "Server=", StringComparison.Ordinal)
                        .Replace("Initial Catalog=", "Database=", StringComparison.Ordinal)
                        .Replace("Trust Server Certificate=", "TrustServerCertificate=", StringComparison.Ordinal);
                    source = $"suite.json ({suiteResult.Path})";
                }
            }
        }

        // When the suite file is broken but (a) or (b) supplied the connection, keep the
        // connection and surface the problem as a warning (SuiteError non-null).
        if (!suiteResult.IsValid)
        {
            suiteError = suiteResult.Error;
        }

        return new ConnectionResolution
        {
            ConnectionString = connectionString,
            Source = source,
            SuitePath = suiteResult.Path,
            SuiteError = suiteError,
            SuiteValid = suiteResult.IsValid,
            SecretKeysIgnored = suiteResult.SecretKeysIgnored,
        };
    }
}

/// <summary>Outcome of resolving the SQL connection string, including its source and suite.json status.</summary>
public sealed class ConnectionResolution
    {
        public string? ConnectionString { get; init; }
        public string Source { get; init; } = "none";
        public string SuitePath { get; init; } = string.Empty;
        public string? SuiteError { get; init; }
        public bool SuiteValid { get; init; } = true;
        public IReadOnlyList<string> SecretKeysIgnored { get; init; } = Array.Empty<string>();
    }
