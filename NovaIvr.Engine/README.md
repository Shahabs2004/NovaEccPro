# NovaIvr.Engine

The NOVA IVR engine. It listens for an inbound SIP call, answers it and runs a workflow.
The workflow comes from a JSON file (default) or from SQL Server (Database mode).

The engine never places a call, never transfers and never changes CUCM. It waits for CUCM to call it.

## Run

Unzip the package to `C:\NovaIvr.Engine` and run `NovaIvr.Engine.exe`.

```
NovaIvr.Engine.exe [settings.json]
```

Without an argument the program reads `appsettings.json` next to the program. The workflow file is
set by `workflowFile` in the settings file. A relative name is taken from the program folder.

## Shared port and prompt folder

- **The SIP test program (`NovaIvr.SipTest`) and this engine both listen on UDP 5060 by default.**
  Only one of them can run at a time. Stop the other program before you start this one, or give
  one of them another `sipPort`.
- **For now the engine shares the prompt folder of the SIP test program: `C:\NovaIvr.Sip\Audio`.**
  The default `audioFolder` in `appsettings.json` points there. Put the WAV prompts there, or set
  another `audioFolder`.

## Startup checks

The engine checks these items before it binds the SIP port. On any error it prints the messages and
exits with code 1. It never answers a call with an invalid workflow.

1. The settings file is valid.
2. The workflow file exists and can be read.
3. `WorkflowValidator` finds no errors in the workflow. Warnings are printed.
4. In File mode the workflow has no database steps. `SaveCallData` and `CheckBlacklist` are
   refused in File mode, because the engine has no database connection. In Database mode these
   steps are accepted and use the database connection.
5. The audio folder exists.
6. Every prompt file name used in the workflow exists in the audio folder. All missing files are
   listed in one message.

## Sample workflow

`sample-workflow.json` is copied next to the program. It runs the sample branch call:

1. `Menu` plays `greeting.wav`. Keys `1` and `2` are accepted, timeout 5 s, 2 attempts, retry prompt
   `greeting.wav`.
2. Key `1`: `CollectDigits` plays `Code.wav` (retry prompt `CodeRetry.wav`), 4 digits, end key `#`,
   timeout 5 s, 3 attempts. A key pressed during the prompt stops it and counts as the first digit.
3. Then `RecordVoice` plays `problem.wav` (retry prompt `problemRetry.wav`), max 30 s, min 1 s,
   silence timeout 3 s, end key `#`, 2 attempts.
4. Then `PlayAudio` plays `goodbye.wav` and `HangUp` ends the call with BYE.
5. Key `2`, timeout, invalid key, wrong code length and a failed or silent recording also lead to
   `goodbye.wav` and `HangUp`.

Prompt files used by the sample: `greeting.wav`, `Code.wav`, `CodeRetry.wav`, `problem.wav`,
`problemRetry.wav`, `goodbye.wav`.

## Call behaviour

- Keys pressed during a non-interruptible `PlayAudio` step are discarded. The count is logged, and
  the values are logged only when `logKeyValues` is true.
- Keys pressed during a collect prompt or a retry prompt stop the prompt and count as digits.
- On attempt 2 and later the interpreter plays the retry prompt instead of the normal prompt.
- A caller hang-up at any step ends the run cleanly. No `.part` recording file stays on disk.
- When the workflow ends and the call is still active, the engine waits for hold/resume, waits
  `hangUpDelayMilliseconds`, then sends BYE.
- If a call handler throws, the server logs the exception type and message, ends the call with
  BYE, and keeps running for other calls.
- Each call has its own media objects and variables. Concurrent calls are independent.
- In Database mode the engine stores each answered call in SQL Server. The call row is written
  in a background task started right after answer, so the first prompt never waits for the
  database. At the end of the call (any result) the engine writes the end data: status, end
  reason, step events and the variables named by `SaveCallData` steps. Each write has a short
  3-second timeout. A database failure never ends the call or blocks the normal hang-up; the
  engine logs one error line without caller or called numbers. Caller and called numbers are
  stored only in the `Call` row, never in log lines added for call data.
- The recording link is stored relative to `recordingsFolder`. `EngineCallChannel` converts the
  full file path from `VoiceRecorder` to a path relative to `recordingsFolder` (and returns an
  empty path when the file is outside that folder). The interpreter stores this value in the
  workflow variable `RecordingPath` for a successful `RecordVoice` step. There is no
  `RecordVoice` setting that names it; the variable name is fixed. `SaveCallData` stores it only
  when its `variables` setting names `RecordingPath`. An outside path is never stored.

## Settings

`appsettings.json` is in this folder and is copied next to the program. The engine reads only the
keys in the table below. The file uses the same flat key names as `NovaIvr.SipTest/appsettings.json`
for the SIP and media keys, so the shared loader and validation still work.

Keys that the SIP test program uses but the engine does not (for example `mediaMode`, `demoPrompt`,
`collect*`, `goodbyePrompt`, `recordPrompt`, `recordRetryPrompt`, `recordMaxSeconds`,
`recordMinSeconds`, `recordSilenceTimeoutSeconds`, `recordEndKey`, `recordRetries`,
`hangUpAfterGoodbye` and the tone keys) may still be present, but the engine prints a startup
warning for each of them: `setting 'x' is not used by the engine (the workflow decides this)`.
Business rules such as prompts, keys, timeouts, attempts, digit counts and recording limits belong to
the workflow JSON file, not to these settings.

| Setting | Default | Meaning |
|---|---|---|
| `listenIp` | `0.0.0.0` | IP address the SIP UDP listener binds to. |
| `sipPort` | `5060` | UDP port for SIP. The SIP test program uses the same port; run only one at a time. |
| `transport` | `udp` | Transport protocol. Only UDP is supported. |
| `mediaIp` | `10.7.7.14` | IP address placed in the SDP, so the caller sends audio to it. |
| `rtpPortStart` | `20000` | First RTP port. |
| `rtpPortEnd` | `20100` | Last RTP port. Each call needs one even/odd port pair. |
| `allowedPeers` | `["10.7.7.0/24"]` | Addresses or subnets allowed to call the engine. |
| `acceptedNumbers` | `["888"]` | Called numbers the engine answers. Other numbers get 404. |
| `workflowFile` | `sample-workflow.json` | Workflow JSON file. A relative name is taken from the program folder. |
| `audioFolder` | `C:\NovaIvr.Sip\Audio` | Folder with the WAV prompts. Shared with the SIP test program for now. |
| `maxPromptSeconds` | `120` | Maximum length of a prompt WAV file. |
| `logKeyValues` | `false` | When true, key values and collected digits are written to the log. |
| `recordingsFolder` | `Recordings` | Folder for voice recordings. A relative name is taken from the program folder. |
| `recordStartBeep` | `true` | Play a beep before recording starts. |
| `recordInitialSilenceTimeoutSeconds` | `6` | Seconds of silence allowed before speech starts. |
| `recordSilenceThresholdDb` | `-45` | Silence threshold in dB for recording. |
| `minFreeDiskMegabytes` | `200` | Minimum free disk space required before a recording is allowed. |
| `hangUpDelayMilliseconds` | `500` | Wait time after the workflow ends before sending BYE. |
| `maxCallSeconds` | `300` | Maximum length of one call. |
| `maxConcurrentCalls` | `30` | Maximum number of calls at the same time. |
| `logLevel` | `Information` | Log level: Debug, Information, Warning or Error. |
| `workflowSource` | `File` | `File` or `Database`. |
| `workflowName` | empty | Required name of the workflow in Database mode. |
| `workflowReloadSeconds` | `30` | Poll interval for a new published version in Database mode. `0` turns it off. |
| `unknownNumberBehavior` | `Default` | What to do when a call arrives for a number that is not in the entry points while entry points exist. `Default` uses the configured `workflowName`. `Reject` answers with SIP 404. |
| `databaseStartWaitSeconds` | `300` | Service mode only. How long the service waits and retries at start when SQL is not reachable yet. Valid 0..1800. `0` fails at once. Console mode ignores it. |

## Workflow source

The engine reads its workflow from one of two sources, set by `workflowSource` in `appsettings.json`:

- `File` (default): the JSON file named by `workflowFile`.
- `Database`: the latest published version of the workflow named by `workflowName` in SQL Server.
  `workflowName` is required in Database mode. An empty name is a startup error.

In Database mode the connection string is resolved in this order:

1. The `NOVAIVR_CONNECTION_STRING` environment variable.
2. An optional `appsettings.local.json` file next to the program (gitignored). Its format is
   `{ "connectionString": "..." }`.
3. A shared `suite.json` file (non-secret settings). Its location is `%ProgramData%\NovaSuite\suite.json`
   by default, or the folder named by the `NOVASUITE_DIR` environment variable. Its format is
   `{ "sqlServer": "...", "ivrDatabase": "NovaIvr", "encrypt": true, "trustServerCertificate": false }`.
   The engine builds `Server=<sqlServer>;Database=<ivrDatabase>;Integrated Security=True;Encrypt=<encrypt>;TrustServerCertificate=<trustServerCertificate>`.

The connection string is never stored in `appsettings.json`, never logged and never printed.
Only the server and database name are shown at startup. The startup banner prints the source as
`connection: environment variable`, `connection: appsettings.local.json` or
`connection: suite.json (<path>)`.

`suite.json` holds non-secret values only. It is readable by every local user, so it must never
contain a password, user secret or full connection string. `sqlServer` and `ivrDatabase` must be
128 characters or fewer; values with `;`, `=`, quotes or control characters are rejected and make
`suite.json` invalid. The reader ignores any key whose name
looks like a secret (`password`, `pwd`, `secret`, `connectionString`) and prints one warning:
`suite.json must not contain secrets; the key was ignored`. The engine never writes `suite.json`.
A dedicated read-only SQL account and a proper certificate (so `trustServerCertificate` can be
`false`) come in a later step; the sample defaults `trustServerCertificate` to `false`.

### Suite settings command

```
NovaIvr.Engine.exe --suite-show
```

Prints the suite folder, whether `suite.json` exists, the effective values and the connection
source that would be used. It never prints the full connection string, never needs SQL and does
not open the SIP port. Exit code 0 on success, nonzero when `suite.json` is invalid.

The package ships `suite.sample.json` (all values obviously fake) in its root as a template.
Copy it to the suite folder as `suite.json` and edit it. Install and upgrade never create,
copy over or delete the real `suite.json`.

Startup order in Database mode: configuration, then database load and validation, then port bind.
The connection timeout is short (about 15 seconds) so the engine never hangs at startup.
On failure the engine prints one clear error line and exits with code 1. The possible causes are:
not reachable, workflow not found, no published version, invalid definition, missing name,
missing connection string, or an old database schema. A SQL Server failure shows the server
name, the database name, the SQL error number and the redacted SQL error text; the connection
string and its password never appear.

In Database mode the workflow may contain `CheckBlacklist` and `SaveCallData` steps. The
`WorkflowId` and `WorkflowVersion` of the published version loaded at startup are written to
each call row. A blacklist lookup failure fails the run (fail closed) and the call still ends
normally.

### Upgrade order

Engine 0.9.0 expects the `AddBlacklist` migration. Run `sql\ivr-schema.sql` in the NovaIvr
database BEFORE you start engine 0.9.0. An old schema makes the engine refuse to start with this
message:

`The database schema is missing or older than this engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\ivr-schema.sql and check the permissions script.`

## Hot reload of a published workflow (Database mode)

In Database mode the engine polls SQL Server for a new published version of the configured
workflow without a restart. The poll interval is set by `workflowReloadSeconds` in
`appsettings.json` (default 30 seconds). A value of 0 turns the poll off. Allowed values are 0
or any value from 5 to 3600; any other value is a startup error.

- The poll asks the database only for the latest published version number. The full definition
  is loaded only when that number changes. Rollback also creates a new version number, so it
  is picked up the same way.
- Before a new version is activated it passes the same checks as startup: parse, validation,
  audio folder and prompt files. If the new version is invalid the engine keeps the active
  version, logs one error line that names the version number and the problems, and does not
  repeat that line for the same version number.
- Activation is atomic: the workflow definition and its published identity switch together.
  A call takes one snapshot when its handler starts and uses that snapshot until it ends,
  including the `WorkflowId` and `WorkflowVersion` written to its call row. Running calls
  finish on the version they started with; every new call uses the new version.
- A database problem during a poll never affects running calls or the active version. The
  first failure is logged once with the SQL error number and text (no credentials), and one
  line is logged when the database recovers. A workflow that disappears or has no published
  version keeps the active version and logs one warning.
- The startup banner shows the active version number and the reload interval:
  `workflow reload: every 30 s` or `workflow reload: off`.

To publish a new version while the engine runs, import the workflow with the same name and
`--publish` (admin connection string):

```
NovaIvr.Engine.exe --import-workflow <file.json> --name <name> --publish
```

The engine picks up the new version on the next poll. No migration and no new permissions
are needed: the runtime account already has SELECT on `Workflow` and `WorkflowVersion`.

## Routing by called number (Database mode)

In Database mode the engine can run a different workflow for each called number. The mapping is
stored in the `EntryPoint` table: a called number points at a workflow. When a call arrives, the
engine normalizes the dialed number (trim spaces, take the user part of the SIP URI) and looks it
up in the entry points. An exact match selects that workflow. When no entry points are configured,
or routing is not used, every call runs the configured `workflowName`, exactly as before.

Only ENABLED entry points route. An entry point that points at a workflow with no published
version never crashes a call: the engine logs one error line per problem (deduplicated) and falls
back to the configured default workflow when it exists.

### Settings

- `unknownNumberBehavior`: `Default` (default) uses the configured `workflowName`; `Reject`
  answers with SIP 404. An invalid value is a startup error.

### Fallback rules

- Empty entry-point table or routing not configured: the configured `workflowName` is used.
- Unknown number with `Default`: the configured `workflowName` is used.
- Unknown number with `Reject`: SIP 404.
- Disabled entry point: ignored, treated as absent.
- Broken entry point (workflow missing or unpublished): logged once, falls back to the default
  workflow when it exists.

### Hot reload

Entry points are reloaded in the same poll as the published workflows (`workflowReloadSeconds`).
Each call uses one immutable snapshot of the entry-point map and the workflows. A failed reload
keeps the old snapshot.

### Console admin commands

```
NovaIvr.Engine.exe --route-list
NovaIvr.Engine.exe --route-add <number> <workflowName>
NovaIvr.Engine.exe --route-remove <number>
NovaIvr.Engine.exe --route-enable <number>
NovaIvr.Engine.exe --route-disable <number>
```

These are ADMIN actions and use the same connection-string sources. They validate that the
workflow exists. Exit codes follow the blacklist commands (0 success, 1 error, 2 usage).

`--route-list` prints `number`, `workflow` and the enabled flag.

### Upgrade notes

Engine 0.13.0 adds the `Enabled` column to `EntryPoint`. Run `sql\ivr-schema.sql` first if the
startup message says a migration was added, then check `sql\ivr-engine-permissions.sql` for the
new SELECT right on `EntryPoint` (engine) and the SELECT/INSERT/UPDATE/DELETE rights (admin).

## Importing a workflow (admin action)

`NovaIvr.Engine.exe --import-workflow <file.json> --name <name> [--publish]`

The import is an ADMIN action. It uses the same connection-string sources, but the runtime engine
account only has SELECT rights. Run it with an admin connection string, never the runtime one.
The import refuses to run without a connection string and never prints it.

By default the import saves the workflow as a draft. With `--publish` it also publishes it and
prints the resulting version number. Importing the same name again creates a new version.

## Blacklist commands (admin actions)

```
NovaIvr.Engine.exe --blacklist-add <number> [--note <text>]
NovaIvr.Engine.exe --blacklist-remove <number>
NovaIvr.Engine.exe --blacklist-list
```

These commands are ADMIN actions and use the same connection-string sources as the import.
Run them with an admin connection string, never the runtime one. They never print or log the
connection string or its password. Numbers are trimmed and compared by exact text; no phone
number format is invented. The list prints one entry per line: number, note, created time
(UTC) and created by.

## Database schema and permissions

The schema is in `sql\ivr-schema.sql` (copy it to the server). The engine never creates or
changes the schema at runtime. If the schema is missing or older than this engine build, the
engine refuses to start and asks the DBA to run `sql\ivr-schema.sql`.

Minimum rights are in `sql\ivr-engine-permissions.sql`. The runtime engine account gets:

- SELECT on `Workflow`, `WorkflowVersion`, `Blacklist`, `EntryPoint` and `__EFMigrationsHistory`.
- SELECT, INSERT and UPDATE on `Call`. SELECT is needed because `FinishCallAsync` reads the
  call row before it updates it.
- SELECT and INSERT on `CallVariable` and `CallEvent`. INSERT is the only write; SELECT is
  needed because EF Core inserts these identity-key rows with `OUTPUT INSERTED.Id`, and SQL
  Server needs SELECT on the table for the OUTPUT clause.

The import/admin account gets the workflow import rights plus SELECT, INSERT and DELETE on
`Blacklist`.

Operation -> tables -> rights, derived from the code:

| Operation | Tables | Rights |
|---|---|---|
| Startup schema check (`HasExpectedSchemaAsync`) | `__EFMigrationsHistory` | SELECT |
| Startup load workflow (`GetPublishedByNameAsync`) | `Workflow`, `WorkflowVersion` | SELECT |
| Engine: blacklist lookup (`IsBlacklistedAsync`) | `Blacklist` | SELECT |
| Engine: call start (`StartCallAsync`) | `Call` | INSERT |
| Engine: call finish (`FinishCallAsync`) | `Call`, `CallVariable`, `CallEvent` | SELECT + UPDATE (`Call`), SELECT + INSERT (`CallVariable`, `CallEvent`) |
| Engine: call save fallback (`SaveCallAsync`) | `Call`, `CallVariable`, `CallEvent` | SELECT + INSERT (`Call`), SELECT + INSERT (`CallVariable`, `CallEvent`) |
| Import: list and find workflow (`ListWorkflowsAsync`, `WorkflowExistsByNameAsync`) | `Workflow` | SELECT |
| Import: create workflow (`CreateWorkflowAsync`) | `Workflow` | SELECT, INSERT |
| Import: save draft (`SaveDraftAsync`) | `Workflow`, `WorkflowDraft` | SELECT, INSERT, UPDATE |
| Import: publish (`PublishAsync`, `InsertVersionAsync`) | `WorkflowDraft`, `Workflow`, `WorkflowVersion` | SELECT (`WorkflowDraft`), SELECT + UPDATE (`Workflow`), SELECT + INSERT (`WorkflowVersion`) |
| Admin: blacklist list (`ListBlacklistAsync`) | `Blacklist` | SELECT |
| Admin: blacklist add (`AddBlacklistAsync`) | `Blacklist` | SELECT, INSERT |
| Admin: blacklist remove (`RemoveBlacklistAsync`) | `Blacklist` | SELECT, DELETE |
| Engine: route lookup (startup and reload) | `EntryPoint` | SELECT |
| Admin: route list (`ListEntryPointsAsync`) | `EntryPoint` | SELECT |
| Admin: route add (`SetEntryPointAsync`) | `EntryPoint` | SELECT, INSERT, UPDATE |
| Admin: route remove (`RemoveEntryPointAsync`) | `EntryPoint` | SELECT, DELETE |
| Admin: route enable/disable (`SetEntryPointEnabledAsync`) | `EntryPoint` | SELECT, UPDATE |

Notes, derived from the code:

- Publishing inserts a new `WorkflowVersion` row and updates `Workflow.UpdatedUtc`. It does not
  update or delete `WorkflowVersion` rows, so no UPDATE right is needed on `WorkflowVersion`.
- Publishing does not delete the draft. The draft stays in `WorkflowDraft` and is overwritten on
  the next save, so no DELETE right is needed.
- `sp_getapplock` is a system stored procedure that every database user can execute. The
  permissions script does not grant EXECUTE on it.
- The import command also runs the schema check, so the import account needs SELECT on
  `__EFMigrationsHistory`.
- The engine account needs SELECT on `Call` in addition to INSERT and UPDATE, because
  `FinishCallAsync` reads the row first and `SaveCallAsync` checks that the call does not exist.
- The engine account needs SELECT on `CallVariable` and `CallEvent` in addition to INSERT,
  because EF Core inserts these identity-key rows with `OUTPUT INSERTED.Id`. SQL Server
  requires SELECT on the table for the OUTPUT clause. Without it, every call save fails with
  SQL error 229: The SELECT permission was denied.
- The engine account has no DELETE right on `Call`; the call rows are kept.
- The old schema message at startup is: `The database schema is missing or older than this
  engine, or the account cannot read __EFMigrationsHistory; ask the DBA to run sql\ivr-schema.sql
  and check the permissions script.` Run `sql\ivr-schema.sql` before starting engine 0.9.0.

## SQL accounts for NOVA ECC Pro and NOVA CDR

The same least-privilege approach applies to NOVA ECC Pro (`PhoneBook`) and NOVA CDR (`NovaCdr`).
An administrator creates each database and its tables once. At runtime the app only needs the
table rights in `docs/sql/ecc-permissions.sql` and `docs/sql/cdr-permissions.sql`.

### Prepare each database once (admin)

1. Create the database and tables with an admin login:
   - ECC: start the app once with an admin login, or use **Create / verify database** on the
     dashboard.
   - CDR: start the app once with an admin connection so it creates the schema, or use an
     existing schema.
2. Make sure the Windows login exists on the SQL Server. The scripts do not create logins or
   store passwords. Each script has a commented `CREATE LOGIN ... FROM WINDOWS` example.
3. Connect as admin to the target database and run the matching script:
   - `docs/sql/ecc-permissions.sql` for `PhoneBook`.
   - `docs/sql/cdr-permissions.sql` for `NovaCdr`.

Each script is safe to run again. It creates the database user when missing and grants only
the rights the app needs. Run the checks queries at the end; the role result must be empty.

### Switch ECC to the Windows login

Run the `NovaEccPro` service, or the console app, under that Windows account. The Service tab
installs the service as `LocalSystem` and does not choose an account. Change the service logon
account with Windows Services or `sc.exe config`, then restart the service.

In the dashboard open **SQL & Settings** and use the **SQL Server** card:

- turn on **Windows authentication**;
- turn on **Encrypt connection**;
- turn off **Trust server certificate**;
- leave the SQL login and password fields unused;
- click **Save settings**, then **Test connection**.

In `%ProgramData%\NovaEccPro\settings.json` the same values are `Sql.IntegratedSecurity=true`,
`Sql.Encrypt=true` and `Sql.TrustServerCertificate=false`.

Production settings require the SQL Server certificate to be trusted on this machine. With
**Trust server certificate** off, the connection fails if the certificate is not trusted.

### Switch CDR to the Windows login

Run the `NovaCdr` service, or the console app, under that Windows account. Change the service
logon account with Windows Services or `sc.exe config`, then restart the service.

In **First-time setup**, or on **Import status** in the **Database connection** card, enter a
connection string with integrated security, for example:

```
Server=SQLHOST;Database=NovaCdr;Integrated Security=True;Encrypt=True
```

Save it with **Save connection**, or finish setup. The certificate must be trusted on this
machine. Do not set `TrustServerCertificate=True` in production.

### Roll back

1. Stop the service and switch its SQL login back:
   - ECC: in **SQL & Settings**, turn off **Windows authentication** and enter the previous
     login, or restore the saved `settings.json`.
   - CDR: in **Import status > Database connection**, save the previous connection string,
     or restore the saved `settings.json`.
2. Start the service and check that it connects.
3. As admin, run the commented **ROLLBACK** block at the end of the permissions script to
   `REVOKE` the table rights and `DROP USER`. Drop the SQL login only when no other database
   uses it. No schema change is needed for rollback.

## Logs

The console and `logs\nova-ivr-engine-YYYYMMDD.log` next to the program. One file per day,
14 days kept.

## Windows service

The engine can run as the Windows service `NovaIvrEngine`. The service is auto-detected:
when the SCM starts the executable it runs as a service, otherwise it runs as a console program.

Install, upgrade and uninstall scripts are in the `scripts` folder of the package:

```
powershell.exe -ExecutionPolicy Bypass -File scripts\Install.ps1
powershell.exe -ExecutionPolicy Bypass -File scripts\Upgrade.ps1
powershell.exe -ExecutionPolicy Bypass -File scripts\Uninstall.ps1
```

The service reports Running only after the startup checks pass. In service mode a transient
database connection error at start (server not found, network error, timeout, database starting up)
is retried every 2 s, 4 s, 8 s, then every 15 s until the database answers or
`databaseStartWaitSeconds` (default 300, range 0..1800) has passed. From the start of every
service start the service asks the SCM for additional start time in 30 s slices, renewed every
20 s until StartAsync returns, so a slow first check and the whole wait stay in Start-Pending.
Other errors (login failed, missing schema,
workflow not found, invalid connection string) fail at once. In console mode every error fails at
once. On stop, new INVITEs get `503 Service Unavailable`, existing calls
drain for up to `serviceStopWaitSeconds` (default 30, range 0..300), then remaining calls are ended
with BYE. Pressing Ctrl+C in console mode uses the same routine.

`serviceStopWaitSeconds` is set in `appsettings.json`. A value of 0 means no wait.

## Recordings retention

The engine stores call recordings under its `Recordings` folder. By default nothing is ever
deleted (`recordingRetentionDays` = 0). Set `recordingRetentionDays` to a number of days to
enable automatic cleanup of old recordings.

Settings (in `appsettings.json`):
- `recordingRetentionDays`: integer, default 0 (keep forever). Valid: 0 or 1..3650.
- `recordingCleanupIntervalMinutes`: integer, default 60. Valid: 5..1440.

Behaviour:
- A background pass runs at startup and then every interval, only when retention is on.
- Only `.wav` and `.part` files older than the retention period are deleted.
- Empty call folders that became empty during the pass are removed in the same pass.
- Empty folders older than the retention period (and at least 24 h) are also removed.
- The `Recordings` root is never deleted. Non-empty folders are never deleted.
- Files modified in the last 24 h are never deleted, even with retention 1 day.
- Running calls are protected by the active-recording tracker and by the 24 h margin.
- Reparse points (symlinks/junctions) are never followed and nothing is deleted through them.
- Deletion errors (locked files, access denied) are counted and skipped, never fatal.

CLI command:
```
NovaIvr.Engine.exe --cleanup-recordings [--dry-run] [settings.json]
```
Runs one pass and exits (exit code 0 on success, nonzero on error). `--dry-run` deletes
nothing and prints counts and total size only. If retention is 0 it prints
"Retention is off (recordingRetentionDays = 0). Nothing to do." and exits 0.
The command does not need the SQL connection and does not open the SIP port.
Running calls are protected by the 24 hour margin only (the CLI cannot see active calls).

Recommendation: run `--cleanup-recordings --dry-run` first and review the counts before
enabling automatic cleanup.
