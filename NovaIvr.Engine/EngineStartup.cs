using NovaIvr.Data;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine;

/// <summary>The result of the startup checks. A workflow with errors is never used.</summary>
public sealed class EngineStartupResult
{
    public EngineStartupResult(
        IReadOnlyList<string> errors,
        IReadOnlyList<string> warnings,
        WorkflowDefinition? workflow,
        string workflowPath)
    {
        Errors = errors;
        Warnings = warnings;
        Workflow = workflow;
        WorkflowPath = workflowPath;
    }

    public IReadOnlyList<string> Errors { get; }

    public IReadOnlyList<string> Warnings { get; }

    public WorkflowDefinition? Workflow { get; }

    public string WorkflowPath { get; }

    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Checks the settings, the workflow and the prompt files before the SIP port is bound.
/// The engine has no database connection, so database steps are refused here.
/// </summary>
public static class EngineStartup
{
    public static EngineStartupResult Check(EngineConfiguration configuration, string? baseDirectory = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var workflowPath = configuration.ResolveWorkflowPath(baseDirectory);
        WorkflowDefinition? workflow = null;

        if (!File.Exists(workflowPath))
        {
            errors.Add(
                $"The workflow file '{workflowPath}' does not exist. Put the workflow JSON there, or set workflowFile in appsettings.json.");
        }
        else
        {
            string? json = null;
            try
            {
                json = File.ReadAllText(workflowPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"The workflow file '{workflowPath}' cannot be read: {ex.Message}");
            }

            if (json != null)
            {
                try
                {
                    workflow = WorkflowParser.Parse(json);
                }
                catch (WorkflowParseException ex)
                {
                    errors.Add($"The workflow file '{workflowPath}' is not valid: {ex.Message}");
                }
            }
        }

        foreach (var unusedKey in configuration.UnusedSettingKeys)
        {
            warnings.Add($"setting '{unusedKey}' is not used by the engine (the workflow decides this)");
        }

        if (workflow != null)
        {
            var validation = WorkflowValidator.Validate(workflow);
            foreach (var issue in validation.Errors)
            {
                errors.Add($"Workflow validation error: {issue}");
            }

            foreach (var issue in validation.Warnings)
            {
                if (string.Equals(issue.Message, "The workflow has no CheckBlacklist step.", StringComparison.Ordinal))
                {
                    continue;
                }

                warnings.Add($"Workflow validation warning: {issue}");
            }

            var databaseSteps = workflow.Steps
                .Where(step => string.Equals(step.Type, WorkflowStepTypes.SaveCallData, StringComparison.Ordinal)
                               || string.Equals(step.Type, WorkflowStepTypes.CheckBlacklist, StringComparison.Ordinal))
                .ToList();
            if (databaseSteps.Count > 0)
            {
                var detail = string.Join("; ", databaseSteps.Select(step => $"{step.Type} step '{step.Id}'"));
                errors.Add(
                    $"The engine cannot run the workflow because it has database steps: {detail}. " +
                    "This version of the engine has no database connection. Remove the SaveCallData and CheckBlacklist steps from the workflow.");
            }

            var audioFolder = new PromptLibrary(configuration.Sip.AudioFolder, configuration.Sip.MaxPromptSeconds).Folder;
            if (!Directory.Exists(audioFolder))
            {
                errors.Add(
                    $"The audio folder '{audioFolder}' does not exist. Create the folder with the prompt files, or set audioFolder in appsettings.json.");
            }
            else
            {
                var missing = CollectPromptNames(workflow)
                    .Where(name => !IsPlainFileName(name) || !File.Exists(Path.Combine(audioFolder, name)))
                    .ToList();
                if (missing.Count > 0)
                {
                    errors.Add(
                        $"These prompt files are missing from the audio folder '{audioFolder}': {string.Join(", ", missing)}.");
                }
            }
        }

        return new EngineStartupResult(errors, warnings, workflow, workflowPath);
    }

    public static Task<EngineStartupResult> CheckAsync(
        EngineConfiguration configuration,
        IWorkflowStore? store,
        string? baseDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var source = configuration.WorkflowSource ?? EngineConfiguration.DefaultWorkflowSource;
        if (!string.Equals(source, "Database", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(Check(configuration, baseDirectory));
        }

        return CheckDatabaseAsync(configuration, store, baseDirectory, cancellationToken);
    }

    private static async Task<EngineStartupResult> CheckDatabaseAsync(
        EngineConfiguration configuration,
        IWorkflowStore? store,
        string? baseDirectory,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var workflowName = configuration.WorkflowName?.Trim() ?? "";
        var workflowPath = $"database:{workflowName}";

        if (workflowName.Length == 0)
        {
            errors.Add("workflowName is required when workflowSource is Database.");
            return new EngineStartupResult(errors, warnings, null, workflowPath);
        }

        if (store == null)
        {
            errors.Add("The database connection string is missing. Set the NOVAIVR_CONNECTION_STRING environment variable or create appsettings.local.json next to the program.");
            return new EngineStartupResult(errors, warnings, null, workflowPath);
        }

        bool schemaOk;
        bool exists;
        PublishedWorkflow? published;
        try
        {
            schemaOk = await store.HasExpectedSchemaAsync(cancellationToken).ConfigureAwait(false);
            if (schemaOk)
            {
                exists = await store.WorkflowExistsByNameAsync(workflowName, cancellationToken).ConfigureAwait(false);
                published = exists ? await store.GetPublishedByNameAsync(workflowName, cancellationToken).ConfigureAwait(false) : null;
            }
            else
            {
                exists = false;
                published = null;
            }
        }
        catch (Exception ex)
        {
            errors.Add($"The database is not reachable: {ex.Message}");
            return new EngineStartupResult(errors, warnings, null, workflowPath);
        }

        if (!schemaOk)
        {
            errors.Add("The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\\ivr-schema.sql and check the permissions script.");
        }

        if (schemaOk)
        {
            if (!exists)
            {
                errors.Add($"Workflow '{workflowName}' was not found in the database.");
            }
            else if (published == null)
            {
                errors.Add($"Workflow '{workflowName}' has no published version.");
            }
        }

        WorkflowDefinition? workflow = null;
        if (published != null && errors.Count == 0)
        {
            try
            {
                workflow = WorkflowParser.Parse(published.DefinitionJson);
            }
            catch (WorkflowParseException ex)
            {
                errors.Add($"The workflow '{workflowName}' is not valid: {ex.Message}");
            }

            if (workflow != null)
            {
                var validation = WorkflowValidator.Validate(workflow);
                foreach (var issue in validation.Errors)
                {
                    errors.Add($"Workflow validation error: {issue}");
                }

                foreach (var issue in validation.Warnings)
                {
                    if (string.Equals(issue.Message, "The workflow has no CheckBlacklist step.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    warnings.Add($"Workflow validation warning: {issue}");
                }

                var databaseSteps = workflow.Steps
                    .Where(step => string.Equals(step.Type, WorkflowStepTypes.SaveCallData, StringComparison.Ordinal)
                                   || string.Equals(step.Type, WorkflowStepTypes.CheckBlacklist, StringComparison.Ordinal))
                    .ToList();
                if (databaseSteps.Count > 0)
                {
                    var detail = string.Join("; ", databaseSteps.Select(step => $"{step.Type} step '{step.Id}'"));
                    errors.Add(
                        $"The engine cannot run the workflow because it has database steps: {detail}. " +
                        "This version of the engine has no database connection. Remove the SaveCallData and CheckBlacklist steps from the workflow.");
                }

                var audioFolder = new PromptLibrary(configuration.Sip.AudioFolder, configuration.Sip.MaxPromptSeconds).Folder;
                if (!Directory.Exists(audioFolder))
                {
                    errors.Add(
                        $"The audio folder '{audioFolder}' does not exist. Create the folder with the prompt files, or set audioFolder in appsettings.json.");
                }
                else
                {
                    var missing = CollectPromptNames(workflow)
                        .Where(name => !IsPlainFileName(name) || !File.Exists(Path.Combine(audioFolder, name)))
                        .ToList();
                    if (missing.Count > 0)
                    {
                        errors.Add(
                            $"These prompt files are missing from the audio folder '{audioFolder}': {string.Join(", ", missing)}.");
                    }
                }
            }
        }

        foreach (var unusedKey in configuration.UnusedSettingKeys)
        {
            warnings.Add($"setting '{unusedKey}' is not used by the engine (the workflow decides this)");
        }

        if (errors.Count > 0)
        {
            workflow = null;
        }

        return new EngineStartupResult(errors, warnings, workflow, workflowPath);
    }

    /// <summary>Every literal prompt file name that the steps of the workflow use.</summary>
    internal static IReadOnlyList<string> CollectPromptNames(WorkflowDefinition workflow)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name!))
            {
                names.Add(name!);
            }
        }

        foreach (var step in workflow.Steps)
        {
            switch (step.Type)
            {
                case WorkflowStepTypes.PlayAudio:
                    Add(step.GetText("audio"));
                    break;

                case WorkflowStepTypes.CollectDigits:
                case WorkflowStepTypes.RecordVoice:
                case WorkflowStepTypes.Menu:
                    Add(step.GetText("prompt"));
                    Add(step.GetText("retryPrompt"));
                    break;
            }
        }

        return names;
    }

    private static bool IsPlainFileName(string name)
        => name.IndexOfAny(new[] { '/', '\\', ':' }) < 0
           && !name.Contains("..")
           && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
           && name.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) < 0;
}
