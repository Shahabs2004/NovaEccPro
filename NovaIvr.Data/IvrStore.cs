using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using NovaIvr.Data.Entities;
using NovaIvr.Workflow;

namespace NovaIvr.Data;

/// <summary>
/// Reads and writes the IVR database. Every method takes the connection string from the caller
/// through the constructor. Drafts are stored as text; only publishing checks them.
/// </summary>
public sealed class IvrStore : IWorkflowStore, ICallStore
{
    public const string ExpectedMigrationId = "20261219185858_AddEntryPointEnabled";
    private const int PublishLockTimeoutMs = 60_000;
    private const int NameLength = 200;
    private const int BlacklistNumberLength = 32;

    private readonly DbContextOptions<IvrDbContext> _options;
    private readonly string _server;
    private readonly string _database;
    private readonly string? _password;
    private readonly string _connectionString;

    public IvrStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is needed.", nameof(connectionString));
        }

        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException("The connection string is not valid.", nameof(connectionString));
        }

        _server = builder.DataSource;
        _database = builder.InitialCatalog;
        _password = builder.Password;
        _connectionString = connectionString;

        _options = new DbContextOptionsBuilder<IvrDbContext>()
            .UseSqlServer(connectionString)
            .Options;
    }

    // ------------------------------------------------------------------ workflows

    /// <summary>Creates a workflow with an empty history and no draft.</summary>
    public Task<int> CreateWorkflowAsync(string name, string? description = null, CancellationToken cancellationToken = default)
    {
        var cleanName = CleanName(name);
        return RunAsync(async db =>
        {
            if (await db.Workflows.AnyAsync(w => w.Name == cleanName, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"A workflow named '{cleanName}' already exists.");
            }

            var now = DateTime.UtcNow;
            var entity = new WorkflowEntity
            {
                Name = cleanName,
                Description = description,
                CreatedUtc = now,
                UpdatedUtc = now,
            };

            db.Workflows.Add(entity);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return entity.Id;
        }, cancellationToken);
    }

    public Task RenameWorkflowAsync(int workflowId, string name, CancellationToken cancellationToken = default)
    {
        var cleanName = CleanName(name);
        return RunAsync(async db =>
        {
            var workflow = await db.Workflows.FirstOrDefaultAsync(w => w.Id == workflowId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Workflow {workflowId} does not exist.");

            if (await db.Workflows.AnyAsync(w => w.Id != workflowId && w.Name == cleanName, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new InvalidOperationException($"A workflow named '{cleanName}' already exists.");
            }

            workflow.Name = cleanName;
            workflow.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<WorkflowSummary>> ListWorkflowsAsync(CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<WorkflowSummary>>(async db =>
        {
            var rows = await db.Workflows
                .OrderBy(w => w.Name)
                .Select(w => new WorkflowSummary(
                    w.Id,
                    w.Name,
                    w.Description,
                    w.IsDefault == true,
                    w.CreatedUtc,
                    w.UpdatedUtc))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows;
        }, cancellationToken);

    /// <summary>Marks one workflow as the fallback. Null removes the marker. Only one can have it.</summary>
    public Task SetDefaultWorkflowAsync(int? workflowId, CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var marked = await db.Workflows.Where(w => w.IsDefault != null).ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var workflow in marked)
            {
                workflow.IsDefault = null;
            }

            if (workflowId.HasValue)
            {
                var target = await db.Workflows.FirstOrDefaultAsync(w => w.Id == workflowId.Value, cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"Workflow {workflowId.Value} does not exist.");
                target.IsDefault = true;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    // ------------------------------------------------------------------ entry points

    public Task SetEntryPointAsync(string calledNumber, int workflowId, bool enabled = true, CancellationToken cancellationToken = default)
    {
        var number = CleanNumber(calledNumber);
        return RunAsync(async db =>
        {
            if (!await db.Workflows.AnyAsync(w => w.Id == workflowId, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Workflow {workflowId} does not exist.");
            }

            var existing = await db.EntryPoints.FirstOrDefaultAsync(e => e.CalledNumber == number, cancellationToken)
                .ConfigureAwait(false);

            if (existing == null)
            {
                db.EntryPoints.Add(new EntryPointEntity { CalledNumber = number, WorkflowId = workflowId, Enabled = enabled });
            }
            else
            {
                existing.WorkflowId = workflowId;
                existing.Enabled = enabled;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    public Task<bool> SetEntryPointEnabledAsync(string calledNumber, bool enabled, CancellationToken cancellationToken = default)
    {
        var number = CleanNumber(calledNumber);
        return RunAsync(async db =>
        {
            var existing = await db.EntryPoints.FirstOrDefaultAsync(e => e.CalledNumber == number, cancellationToken)
                .ConfigureAwait(false);
            if (existing == null)
            {
                return false;
            }

            existing.Enabled = enabled;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>The entry points, ordered by called number, with their workflow names and enabled flags.</summary>
    public Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<EntryPoint>>(async db =>
        {
            var rows = await db.EntryPoints
                .OrderBy(e => e.CalledNumber)
                .Select(e => new { e.CalledNumber, e.WorkflowId, WorkflowName = e.Workflow!.Name, e.Enabled })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows.Select(r => new EntryPoint(r.CalledNumber, r.WorkflowId, r.WorkflowName, r.Enabled)).ToList();
        }, cancellationToken);

    public Task<bool> RemoveEntryPointAsync(string calledNumber, CancellationToken cancellationToken = default)
    {
        var number = CleanNumber(calledNumber);
        return RunAsync(async db =>
        {
            var existing = await db.EntryPoints.FirstOrDefaultAsync(e => e.CalledNumber == number, cancellationToken)
                .ConfigureAwait(false);
            if (existing == null)
            {
                return false;
            }

            db.EntryPoints.Remove(existing);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    // ------------------------------------------------------------------ blacklist

    /// <summary>True when the trimmed number is in the blacklist. Null or empty is never blacklisted.</summary>
    public Task<bool> IsBlacklistedAsync(string? number, CancellationToken cancellationToken = default)
    {
        var clean = number?.Trim() ?? "";
        if (clean.Length == 0)
        {
            return Task.FromResult(false);
        }

        return RunAsync(db => db.Blacklist.AnyAsync(b => b.Number == clean, cancellationToken), cancellationToken);
    }

    /// <summary>Adds one trimmed number to the blacklist. A duplicate is refused.</summary>
    public Task AddBlacklistAsync(string number, string? note = null, string? user = null,
        CancellationToken cancellationToken = default)
    {
        var clean = CleanBlacklistNumber(number);
        return RunAsync(async db =>
        {
            if (await db.Blacklist.AnyAsync(b => b.Number == clean, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"The number '{clean}' is already in the blacklist.");
            }

            db.Blacklist.Add(new BlacklistEntity
            {
                Number = clean,
                Note = note,
                CreatedUtc = DateTime.UtcNow,
                CreatedBy = user,
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>Removes one trimmed number from the blacklist. Returns false when it is not there.</summary>
    public Task<bool> RemoveBlacklistAsync(string number, CancellationToken cancellationToken = default)
    {
        var clean = number?.Trim() ?? "";
        if (clean.Length == 0)
        {
            return Task.FromResult(false);
        }

        return RunAsync(async db =>
        {
            var existing = await db.Blacklist.FirstOrDefaultAsync(b => b.Number == clean, cancellationToken)
                .ConfigureAwait(false);
            if (existing == null)
            {
                return false;
            }

            db.Blacklist.Remove(existing);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>The blacklist, ordered by number.</summary>
    public Task<IReadOnlyList<BlacklistEntry>> ListBlacklistAsync(CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<BlacklistEntry>>(async db =>
        {
            var rows = await db.Blacklist
                .OrderBy(b => b.Number)
                .Select(b => new BlacklistEntry(b.Number, b.Note, b.CreatedUtc, b.CreatedBy))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows;
        }, cancellationToken);

    // ------------------------------------------------------------------ drafts

    /// <summary>Saves the draft text as it is. Any text is accepted; publishing checks it.</summary>
    public Task SaveDraftAsync(int workflowId, string definitionJson, string? updatedBy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definitionJson);

        return RunAsync(async db =>
        {
            if (!await db.Workflows.AnyAsync(w => w.Id == workflowId, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Workflow {workflowId} does not exist.");
            }

            var draft = await db.WorkflowDrafts.FirstOrDefaultAsync(d => d.WorkflowId == workflowId, cancellationToken)
                .ConfigureAwait(false);

            if (draft == null)
            {
                draft = new WorkflowDraftEntity { WorkflowId = workflowId };
                db.WorkflowDrafts.Add(draft);
            }

            draft.DefinitionJson = definitionJson;
            draft.UpdatedUtc = DateTime.UtcNow;
            draft.UpdatedBy = updatedBy;

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    public Task<string?> GetDraftAsync(int workflowId, CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            var draft = await db.WorkflowDrafts
                .Where(d => d.WorkflowId == workflowId)
                .Select(d => d.DefinitionJson)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return draft;
        }, cancellationToken);

    // ------------------------------------------------------------------ versions

    /// <summary>
    /// Checks the draft and, when it has no errors, adds the next version in one transaction.
    /// The caller gets the errors when the draft is refused.
    /// </summary>
    public async Task<PublishResult> PublishAsync(int workflowId, string? user = null, string? note = null,
        CancellationToken cancellationToken = default)
    {
        var draft = await GetDraftAsync(workflowId, cancellationToken).ConfigureAwait(false);
        if (draft == null)
        {
            return PublishResult.Refused(new[] { new ValidationIssue("", "The workflow has no draft to publish.") });
        }

        var errors = new List<ValidationIssue>();
        WorkflowDefinition? definition = null;

        try
        {
            definition = WorkflowParser.Parse(draft);
        }
        catch (WorkflowParseException ex)
        {
            errors.Add(new ValidationIssue("", ex.Message));
        }

        if (definition != null)
        {
            errors.AddRange(WorkflowValidator.Validate(definition).Errors);
        }

        if (errors.Count > 0)
        {
            return PublishResult.Refused(errors);
        }

        return await RunAsync(
            db => InsertVersionAsync(db, workflowId, draft, user, note, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves an old version as the draft and publishes it as a new version.
    /// The old version itself never changes.
    /// </summary>
    public async Task<PublishResult> RollbackAsync(int workflowId, int versionNumber, string? user = null,
        string? note = null, CancellationToken cancellationToken = default)
    {
        var old = await GetVersionAsync(workflowId, versionNumber, cancellationToken).ConfigureAwait(false);
        if (old == null)
        {
            return PublishResult.Refused(new[]
            {
                new ValidationIssue("", $"Version {versionNumber} of workflow {workflowId} does not exist."),
            });
        }

        await SaveDraftAsync(workflowId, old.DefinitionJson, user, cancellationToken).ConfigureAwait(false);

        return await PublishAsync(workflowId, user, note ?? $"Roll back to version {versionNumber}.",
            cancellationToken).ConfigureAwait(false);
    }

    public Task<PublishedWorkflow?> GetPublishedAsync(int workflowId, CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            var version = await db.WorkflowVersions
                .Where(v => v.WorkflowId == workflowId)
                .OrderByDescending(v => v.VersionNumber)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return version == null ? null : ToPublished(version);
        }, cancellationToken);

    public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult<PublishedWorkflow?>(null);
        }

        var cleanName = CleanName(name);
        return RunAsync(async db =>
        {
            var workflowId = await db.Workflows
                .Where(w => w.Name == cleanName)
                .Select(w => (int?)w.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (workflowId == null)
            {
                return null;
            }

            var version = await db.WorkflowVersions
                .Where(v => v.WorkflowId == workflowId.Value)
                .OrderByDescending(v => v.VersionNumber)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return version == null ? null : ToPublished(version);
        }, cancellationToken);
    }

    public Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult<int?>(null);
        }

        var cleanName = CleanName(name);
        return RunAsync(async db =>
        {
            var workflowId = await db.Workflows
                .Where(w => w.Name == cleanName)
                .Select(w => (int?)w.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (workflowId == null)
            {
                return null;
            }

            var number = await db.WorkflowVersions
                .Where(v => v.WorkflowId == workflowId.Value)
                .MaxAsync(v => (int?)v.VersionNumber, cancellationToken)
                .ConfigureAwait(false);

            return number;
        }, cancellationToken);
    }

    public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Task.FromResult(false);
        }

        var cleanName = CleanName(name);
        return RunAsync(async db =>
        {
            return await db.Workflows.AnyAsync(w => w.Name == cleanName, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    public Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            try
            {
                var ids = await db.Database
                    .SqlQueryRaw<string>("SELECT [MigrationId] FROM [__EFMigrationsHistory]")
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                return ids.Count > 0
                    && string.Equals(
                        ids.OrderBy(id => id, StringComparer.Ordinal).Last(),
                        ExpectedMigrationId,
                        StringComparison.Ordinal);
            }
            catch (SqlException ex) when (ex.Number is 208 or 229)
            {
                return false;
            }
        }, cancellationToken);

    public Task<PublishedWorkflow?> GetVersionAsync(int workflowId, int versionNumber,
        CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            var version = await db.WorkflowVersions
                .Where(v => v.WorkflowId == workflowId && v.VersionNumber == versionNumber)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return version == null ? null : ToPublished(version);
        }, cancellationToken);

    public Task<IReadOnlyList<PublishedWorkflow>> ListVersionsAsync(int workflowId,
        CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<PublishedWorkflow>>(async db =>
        {
            var rows = await db.WorkflowVersions
                .Where(v => v.WorkflowId == workflowId)
                .OrderByDescending(v => v.VersionNumber)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows.Select(ToPublished).ToList();
        }, cancellationToken);

    /// <summary>The entry point of the called number, else the default workflow, else none.</summary>
    public Task<PublishedWorkflow?> ResolveForCallAsync(string? calledNumber,
        CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            var number = calledNumber?.Trim() ?? "";

            int? entry = number.Length == 0
                ? null
                : await db.EntryPoints
                    .Where(e => e.CalledNumber == number && e.Enabled)
                    .Select(e => (int?)e.WorkflowId)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

            int? fallback = await db.Workflows
                .Where(w => w.IsDefault == true)
                .Select(w => (int?)w.Id)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            foreach (var workflowId in new[] { entry, fallback }.Where(id => id.HasValue).Select(id => id!.Value)
                         .Distinct())
            {
                var version = await db.WorkflowVersions
                    .Where(v => v.WorkflowId == workflowId)
                    .OrderByDescending(v => v.VersionNumber)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (version != null)
                {
                    return ToPublished(version);
                }
            }

            return null;
        }, cancellationToken);

    // ------------------------------------------------------------------ calls

    /// <summary>Writes the call row at call start. Variables and events come with the finish.</summary>
    public async Task<Guid> StartCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);

        if (call.Id == Guid.Empty)
        {
            call.Id = Guid.NewGuid();
        }

        await RunAsync(async db =>
        {
            db.Calls.Add(ToEntity(call, withChildren: false));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        return call.Id;
    }

    /// <summary>Writes the end of the call and its variables and events in one transaction.</summary>
    public Task FinishCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);

        return RunAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);

            var entity = await db.Calls.FirstOrDefaultAsync(c => c.Id == call.Id, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The call '{call.Id}' does not exist.");

            ApplyEnd(entity, call);

            foreach (var variable in call.Variables)
            {
                entity.Variables.Add(ToEntity(call.Id, variable));
            }

            foreach (var callEvent in call.Events)
            {
                entity.Events.Add(ToEntity(call.Id, callEvent));
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    /// <summary>Writes a whole call with its variables and events in one transaction.</summary>
    public Task<Guid> SaveCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);

        if (call.Id == Guid.Empty)
        {
            call.Id = Guid.NewGuid();
        }

        return RunAsync(async db =>
        {
            if (await db.Calls.AnyAsync(c => c.Id == call.Id, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"The call '{call.Id}' already exists.");
            }

            // One SaveChanges call is one transaction: the call, its variables and its events together.
            db.Calls.Add(ToEntity(call, withChildren: true));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return call.Id;
        }, cancellationToken);
    }

    public Task<CallData?> GetCallAsync(Guid callId, CancellationToken cancellationToken = default)
        => RunAsync(async db =>
        {
            var entity = await db.Calls
                .Include(c => c.Variables)
                .Include(c => c.Events)
                .FirstOrDefaultAsync(c => c.Id == callId, cancellationToken)
                .ConfigureAwait(false);

            if (entity == null)
            {
                return null;
            }

            return new CallData
            {
                Id = entity.Id,
                SipCallId = entity.SipCallId,
                CallerNumber = entity.CallerNumber,
                CalledNumber = entity.CalledNumber,
                StartUtc = entity.StartUtc,
                AnswerUtc = entity.AnswerUtc,
                EndUtc = entity.EndUtc,
                DurationSeconds = entity.DurationSeconds,
                Status = entity.Status,
                EndReason = entity.EndReason,
                WorkflowId = entity.WorkflowId,
                WorkflowVersion = entity.WorkflowVersion,
                Variables = entity.Variables
                    .OrderBy(v => v.Id)
                    .Select(v => new CallVariable(v.Name, v.Type, v.Value))
                    .ToList(),
                Events = entity.Events
                    .OrderBy(e => e.Id)
                    .Select(e => new CallEvent(e.TimeUtc, e.StepId, e.StepType, e.Outcome))
                    .ToList(),
            };
        }, cancellationToken);

    // ------------------------------------------------------------------ publish internals

    private static async Task<PublishResult> InsertVersionAsync(
        IvrDbContext db,
        int workflowId,
        string definitionJson,
        string? user,
        string? note,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // The lock makes two publishes of one workflow take turns, so the version numbers never collide.
        await AcquirePublishLockAsync(db, workflowId, cancellationToken).ConfigureAwait(false);

        var workflow = await db.Workflows.FirstOrDefaultAsync(w => w.Id == workflowId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Workflow {workflowId} does not exist.");

        var last = await db.WorkflowVersions
            .Where(v => v.WorkflowId == workflowId)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var version = new WorkflowVersionEntity
        {
            WorkflowId = workflowId,
            VersionNumber = last + 1,
            DefinitionJson = definitionJson,
            PublishedUtc = DateTime.UtcNow,
            PublishedBy = user,
            Note = note,
        };

        db.WorkflowVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        workflow.UpdatedUtc = version.PublishedUtc;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return PublishResult.Published(ToPublished(version));
    }

    private static async Task AcquirePublishLockAsync(IvrDbContext db, int workflowId, CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("A publish needs a transaction.");

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = "sp_getapplock";
        command.CommandType = CommandType.StoredProcedure;

        AddParameter(command, "@Resource", "NovaIvr.Publish." + workflowId, DbType.String);
        AddParameter(command, "@LockMode", "Exclusive", DbType.String);
        AddParameter(command, "@LockOwner", "Transaction", DbType.String);
        AddParameter(command, "@LockTimeout", PublishLockTimeoutMs, DbType.Int32);

        var result = command.CreateParameter();
        result.ParameterName = "@Result";
        result.Direction = ParameterDirection.ReturnValue;
        result.DbType = DbType.Int32;
        command.Parameters.Add(result);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        var code = result.Value is int value ? value : int.MinValue;
        if (code < 0)
        {
            throw new IvrStoreException(
                $"Workflow {workflowId} could not be locked to publish a version (lock result {code}).");
        }
    }

    private static void AddParameter(DbCommand command, string name, object value, DbType type)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        parameter.DbType = type;
        command.Parameters.Add(parameter);
    }

    // ------------------------------------------------------------------ mapping and checks

    private static PublishedWorkflow ToPublished(WorkflowVersionEntity version)
        => new(
            version.Id,
            version.WorkflowId,
            version.VersionNumber,
            version.DefinitionJson,
            version.PublishedUtc,
            version.PublishedBy,
            version.Note);

    private static CallEntity ToEntity(CallData call, bool withChildren)
    {
        var entity = new CallEntity
        {
            Id = call.Id,
            SipCallId = call.SipCallId,
            CallerNumber = call.CallerNumber,
            CalledNumber = call.CalledNumber,
            StartUtc = call.StartUtc,
            AnswerUtc = call.AnswerUtc,
            EndUtc = call.EndUtc,
            DurationSeconds = call.DurationSeconds,
            Status = call.Status,
            EndReason = call.EndReason,
            WorkflowId = call.WorkflowId,
            WorkflowVersion = call.WorkflowVersion,
        };

        if (withChildren)
        {
            entity.Variables = call.Variables.Select(v => ToEntity(call.Id, v)).ToList();
            entity.Events = call.Events.Select(e => ToEntity(call.Id, e)).ToList();
        }

        return entity;
    }

    private static void ApplyEnd(CallEntity entity, CallData call)
    {
        entity.AnswerUtc = call.AnswerUtc;
        entity.EndUtc = call.EndUtc;
        entity.DurationSeconds = call.DurationSeconds;
        entity.Status = call.Status;
        entity.EndReason = call.EndReason;
        entity.SipCallId = string.IsNullOrWhiteSpace(call.SipCallId) ? entity.SipCallId : call.SipCallId;
        entity.WorkflowId = call.WorkflowId ?? entity.WorkflowId;
        entity.WorkflowVersion = call.WorkflowVersion ?? entity.WorkflowVersion;
    }

    private static CallVariableEntity ToEntity(Guid callId, CallVariable variable)
        => new()
        {
            CallId = callId,
            Name = variable.Name,
            Type = variable.Type,
            Value = variable.Value,
        };

    private static CallEventEntity ToEntity(Guid callId, CallEvent callEvent)
        => new()
        {
            CallId = callId,
            TimeUtc = callEvent.TimeUtc,
            StepId = callEvent.StepId,
            StepType = callEvent.StepType,
            Outcome = callEvent.Outcome,
        };

    private static string CleanName(string? name)
    {
        var clean = name?.Trim() ?? "";
        if (clean.Length == 0)
        {
            throw new ArgumentException("A workflow needs a name.", nameof(name));
        }

        if (clean.Length > NameLength)
        {
            throw new ArgumentException($"A workflow name is at most {NameLength} characters.", nameof(name));
        }

        return clean;
    }

    private static string CleanNumber(string? calledNumber)
    {
        var clean = calledNumber?.Trim() ?? "";
        if (clean.Length == 0)
        {
            throw new ArgumentException("An entry point needs a called number.", nameof(calledNumber));
        }

        return clean;
    }

    private static string CleanBlacklistNumber(string? number)
    {
        var clean = number?.Trim() ?? "";
        if (clean.Length == 0)
        {
            throw new ArgumentException("A blacklist entry needs a number.", nameof(number));
        }

        if (clean.Length > BlacklistNumberLength)
        {
            throw new ArgumentException($"A blacklist number is at most {BlacklistNumberLength} characters.", nameof(number));
        }

        return clean;
    }

    // ------------------------------------------------------------------ database errors

    /// <summary>
    /// Builds the store error for a SQL Server failure. The SQL error number and text stay visible;
    /// the connection string password and the whole connection string are replaced with "***".
    /// </summary>
    internal static IvrStoreException CreateSqlErrorException(
        string server,
        string database,
        int sqlErrorNumber,
        string sqlErrorText,
        Exception? inner,
        string? password,
        string? connectionString,
        string action = "a command failed")
    {
        var text = IvrErrorText.Redact(sqlErrorText, connectionString, password);
        var message =
            $"The IVR database on server '{server}', database '{database}' could not be reached or {action}. " +
            $"SQL error {sqlErrorNumber}: {text}";
        return new IvrStoreException(message, inner, sqlErrorNumber, text);
    }

    private async Task<T> RunAsync<T>(Func<IvrDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        try
        {
            await using var db = new IvrDbContext(_options);
            return await work(db).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var sqlError = FindSqlException(ex);
            if (sqlError == null)
            {
                throw;
            }

            throw CreateSqlErrorException(
                _server, _database, sqlError.Number, sqlError.Message, ex, _password, _connectionString);
        }
    }

    /// <summary>
    /// Finds a SQL Server error inside EF Core wrappers such as DbUpdateException, and inside
    /// aggregate or other wrapper exceptions.
    /// </summary>
    private static SqlException? FindSqlException(Exception root)
    {
        var queue = new Queue<Exception>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            if (current is SqlException sqlError)
            {
                return sqlError;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    queue.Enqueue(inner);
                }
            }

            if (current.InnerException != null)
            {
                queue.Enqueue(current.InnerException);
            }
        }

        return null;
    }
}
