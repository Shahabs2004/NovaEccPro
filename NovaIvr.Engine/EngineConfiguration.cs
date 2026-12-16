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
    };

    public SipTestSettings Sip { get; init; } = new() { AudioFolder = DefaultAudioFolder };

    public string WorkflowFile { get; init; } = DefaultWorkflowFile;

    public string SettingsPath { get; init; } = "";

    public IReadOnlyList<string> UnusedSettingKeys { get; init; } = Array.Empty<string>();

    public static EngineConfiguration Load(string path)
    {
        var sip = SipTestSettings.Load(path);

        string? workflowFile = null;
        var hasAudioFolder = false;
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

        return new EngineConfiguration
        {
            Sip = sip,
            WorkflowFile = workflowFile,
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
}
