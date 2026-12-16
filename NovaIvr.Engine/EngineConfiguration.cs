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

    public SipTestSettings Sip { get; init; } = new() { AudioFolder = DefaultAudioFolder };

    public string WorkflowFile { get; init; } = DefaultWorkflowFile;

    public string SettingsPath { get; init; } = "";

    public static EngineConfiguration Load(string path)
    {
        var sip = SipTestSettings.Load(path);

        string? workflowFile = null;
        var hasAudioFolder = false;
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
