using System.Text.Json;
using NovaIvr.Telephony;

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
    };

    public const string DefaultWorkflowSource = "File";

    public SipTestSettings Sip { get; init; } = new() { AudioFolder = DefaultAudioFolder };

    public string WorkflowFile { get; init; } = DefaultWorkflowFile;

    public string WorkflowSource { get; init; } = DefaultWorkflowSource;

    public string WorkflowName { get; init; } = "";

    public int WorkflowReloadSeconds { get; init; } = 30;

    public bool HasWorkflowReloadSeconds { get; init; }

    public int ServiceStopWaitSeconds { get; init; } = 30;

    public bool HasServiceStopWaitSeconds { get; init; }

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
    /// Resolves the SQL connection string. The environment variable wins; otherwise an optional
    /// appsettings.local.json next to the program (gitignored) is read. Returns null when none is set.
    /// </summary>
    public static string? ResolveConnectionString(string? baseDirectory = null)
    {
        var fromEnv = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv.Trim();
        }

        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        var localPath = Path.Combine(root, "appsettings.local.json");
        if (!File.Exists(localPath))
        {
            return null;
        }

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
                    return text!.Trim();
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

        return null;
    }
}
