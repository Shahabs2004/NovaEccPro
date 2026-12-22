using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace NovaIvr.Data.Tests;

/// <summary>
/// Captures the real SQL that EF Core sends for the engine operations and the admin operations,
/// then proves that every INSERT with an OUTPUT clause targets a table on which the permissions
/// script grants SELECT to that account. The permissions script is read from the repo.
/// </summary>
public sealed class SqlAuditTests : IvrSqlTestBase
{
    [SqlFact]
    public async Task CapturedSql_EveryInsertWithOutput_HasSelectInPermissionsScript()
    {
        var script = await File.ReadAllTextAsync(FindPermissionsScript());
        var engineGrants = ParseGrants(script, "EngineServiceAccount");
        var adminGrants = ParseGrants(script, "IvrAdmin");

        // Setup outside the capture: one published workflow, one entry point and one blacklist row.
        var workflowId = await Store.CreateWorkflowAsync("audit-flow");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        var published = await Store.PublishAsync(workflowId);
        Assert.True(published.Succeeded);
        await Store.SetEntryPointAsync("7200", workflowId, enabled: true);
        await Store.AddBlacklistAsync("5559999", "audit");

        IReadOnlyList<(string Table, bool Output)> engineInserts;
        using (var capture = new SqlCapture(DatabaseName))
        {
            Assert.True(await Store.HasExpectedSchemaAsync());
            Assert.NotNull(await Store.GetPublishedByNameAsync("audit-flow"));
            Assert.Equal(1, await Store.GetPublishedVersionNumberAsync("audit-flow"));
            Assert.NotEmpty(await Store.ListEntryPointsAsync());
            Assert.True(await Store.IsBlacklistedAsync("5559999"));
            Assert.False(await Store.IsBlacklistedAsync("5559998"));

            var start = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
            var callId = Guid.NewGuid();
            var call = new CallData
            {
                Id = callId,
                SipCallId = "audit-call-1@test",
                CallerNumber = "5551111",
                CalledNumber = "7200",
                StartUtc = start,
                AnswerUtc = start,
                WorkflowId = workflowId,
                WorkflowVersion = 1,
            };
            await Store.StartCallAsync(call);
            call.EndUtc = start.AddSeconds(5);
            call.DurationSeconds = 5;
            call.Status = CallStatus.Completed;
            call.EndReason = "The workflow completed.";
            call.Variables = new List<CallVariable> { new("CallerID", "text", "5551111") };
            call.Events = new List<CallEvent>
            {
                new(start, "greeting", "PlayAudio", "success"),
                new(start.AddSeconds(5), "end", "HangUp", null),
            };
            await Store.FinishCallAsync(call);

            var fallback = new CallData
            {
                Id = Guid.NewGuid(),
                SipCallId = "audit-call-2@test",
                StartUtc = start,
                Status = CallStatus.Rejected,
                Variables = new List<CallVariable> { new("CallerID", "text", "5551111") },
                Events = new List<CallEvent> { new(start, "end", "HangUp", null) },
            };
            await Store.SaveCallAsync(fallback);

            engineInserts = capture.Inserts();
        }

        IReadOnlyList<(string Table, bool Output)> adminInserts;
        using (var capture = new SqlCapture(DatabaseName))
        {
            var adminWorkflowId = await Store.CreateWorkflowAsync("audit-admin-flow");
            await Store.SaveDraftAsync(adminWorkflowId, TestFlows.Valid, "tester");
            Assert.True((await Store.PublishAsync(adminWorkflowId, "tester")).Succeeded);
            await Store.AddBlacklistAsync("6669999", "note", "tester");
            Assert.Contains(await Store.ListBlacklistAsync(), b => b.Number == "6669999");
            Assert.True(await Store.RemoveBlacklistAsync("6669999"));
            await Store.SetEntryPointAsync("7300", adminWorkflowId, enabled: true);
            Assert.Contains(await Store.ListEntryPointsAsync(), e => e.CalledNumber == "7300");
            Assert.True(await Store.SetEntryPointEnabledAsync("7300", false));
            Assert.True(await Store.SetEntryPointEnabledAsync("7300", true));
            Assert.True(await Store.RemoveEntryPointAsync("7300"));
            Assert.True(await Store.HasExpectedSchemaAsync());

            adminInserts = capture.Inserts();
        }

        // The call row uses a client-generated Guid key. CallVariable and CallEvent use identity
        // keys, so EF Core inserts them with OUTPUT INSERTED.[Id].
        Assert.Contains(engineInserts, item => item.Table == "Call" && !item.Output);
        Assert.Contains(engineInserts, item => item.Table == "CallVariable" && item.Output);
        Assert.Contains(engineInserts, item => item.Table == "CallEvent" && item.Output);

        foreach (var (table, output) in engineInserts.Where(item => item.Output))
        {
            Assert.True(
                engineGrants.TryGetValue(table, out var rights) && rights.Contains("SELECT"),
                $"The permissions script must grant SELECT to the engine account on dbo.{table}; the captured INSERT uses OUTPUT.");
        }

        foreach (var (table, output) in adminInserts.Where(item => item.Output))
        {
            Assert.True(
                adminGrants.TryGetValue(table, out var rights) && rights.Contains("SELECT"),
                $"The permissions script must grant SELECT to the admin account on dbo.{table}; the captured INSERT uses OUTPUT.");
        }
    }

    private static Dictionary<string, HashSet<string>> ParseGrants(string script, string account)
    {
        var grants = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var pattern = new Regex(
            @"GRANT\s+(?<rights>[A-Za-z,\s]+?)\s+ON\s+dbo\.(?<table>\w+)\s+TO\s+\[DOMAIN\\" +
            Regex.Escape(account) + @"\]\s*;",
            RegexOptions.IgnoreCase);

        foreach (Match match in pattern.Matches(script))
        {
            var table = match.Groups["table"].Value;
            if (!grants.TryGetValue(table, out var rights))
            {
                rights = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                grants[table] = rights;
            }

            foreach (var right in match.Groups["rights"].Value
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                rights.Add(right);
            }
        }

        return grants;
    }

    private static string FindPermissionsScript()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "docs", "sql", "ivr-engine-permissions.sql");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            "docs/sql/ivr-engine-permissions.sql was not found above the test output folder.");
    }

    private sealed class SqlCapture : IDisposable
    {
        private readonly string _database;
        private readonly List<string> _commands = new();
        private readonly IDisposable _allListeners;
        private readonly List<IDisposable> _subscriptions = new();

        public SqlCapture(string database)
        {
            _database = database;
            _allListeners = DiagnosticListener.AllListeners.Subscribe(new ListenerObserver(this));
        }

        public IReadOnlyList<(string Table, bool Output)> Inserts()
        {
            lock (_commands)
            {
                var result = new List<(string Table, bool Output)>();
                var pattern = new Regex(
                    @"INSERT\s+INTO\s+\[(?<table>[^\]]+)\](?<rest>[\s\S]*?)(?=INSERT\s+INTO\s+\[|$)",
                    RegexOptions.IgnoreCase);

                foreach (var text in _commands)
                {
                    foreach (Match match in pattern.Matches(text))
                    {
                        var output = Regex.IsMatch(match.Groups["rest"].Value, @"\bOUTPUT\b", RegexOptions.IgnoreCase);
                        result.Add((match.Groups["table"].Value, output));
                    }
                }

                return result;
            }
        }

        private void OnListener(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
            {
                _subscriptions.Add(listener.Subscribe(new EventObserver(this)));
            }
        }

        private void OnEvent(KeyValuePair<string, object?> pair)
        {
            if (pair.Key == null || !pair.Key.EndsWith("CommandExecuted", StringComparison.Ordinal))
            {
                return;
            }

            var payload = pair.Value;
            var command = payload?.GetType()
                .GetProperty("Command", BindingFlags.Public | BindingFlags.Instance)
                ?.GetValue(payload) as DbCommand;
            if (command == null)
            {
                return;
            }

            if (!string.Equals(command.Connection?.Database, _database, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            lock (_commands)
            {
                _commands.Add(command.CommandText);
            }
        }

        public void Dispose()
        {
            _allListeners.Dispose();
            foreach (var subscription in _subscriptions)
            {
                subscription.Dispose();
            }
        }

        private sealed class ListenerObserver : IObserver<DiagnosticListener>
        {
            private readonly SqlCapture _owner;

            public ListenerObserver(SqlCapture owner) => _owner = owner;

            public void OnNext(DiagnosticListener value) => _owner.OnListener(value);

            public void OnError(Exception error)
            {
            }

            public void OnCompleted()
            {
            }
        }

        private sealed class EventObserver : IObserver<KeyValuePair<string, object?>>
        {
            private readonly SqlCapture _owner;

            public EventObserver(SqlCapture owner) => _owner = owner;

            public void OnNext(KeyValuePair<string, object?> value) => _owner.OnEvent(value);

            public void OnError(Exception error)
            {
            }

            public void OnCompleted()
            {
            }
        }
    }
}
