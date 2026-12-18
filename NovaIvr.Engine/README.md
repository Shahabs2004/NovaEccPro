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
4. The workflow has no database steps. `SaveCallData` and `CheckBlacklist` are refused in this
   version, because the engine has no database connection.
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

## Workflow source

The engine reads its workflow from one of two sources, set by `workflowSource` in `appsettings.json`:

- `File` (default): the JSON file named by `workflowFile`.
- `Database`: the latest published version of the workflow named by `workflowName` in SQL Server.
  `workflowName` is required in Database mode. An empty name is a startup error.

In Database mode the connection string is resolved in this order:

1. The `NOVAIVR_CONNECTION_STRING` environment variable.
2. An optional `appsettings.local.json` file next to the program (gitignored). Its format is
   `{ "connectionString": "..." }`.

The connection string is never stored in `appsettings.json`, never logged and never printed.
Only the server and database name are shown at startup.

Startup order in Database mode: configuration, then database load and validation, then port bind.
The connection timeout is short (about 15 seconds) so the engine never hangs at startup.
On failure the engine prints one clear error line and exits with code 1. The possible causes are:
not reachable, workflow not found, no published version, invalid definition, missing name,
missing connection string, or an old database schema.

## Importing a workflow (admin action)

`NovaIvr.Engine.exe --import-workflow <file.json> --name <name> [--publish]`

The import is an ADMIN action. It uses the same connection-string sources, but the runtime engine
account only has SELECT rights. Run it with an admin connection string, never the runtime one.
The import refuses to run without a connection string and never prints it.

By default the import saves the workflow as a draft. With `--publish` it also publishes it and
prints the resulting version number. Importing the same name again creates a new version.

## Database schema and permissions

The schema is in `sql\ivr-schema.sql` (copy it to the server). The engine never creates or
changes the schema at runtime. If the schema is missing or older than this engine build, the
engine refuses to start and asks the DBA to run `sql\ivr-schema.sql`.

Minimum rights are in `sql\ivr-engine-permissions.sql`. The runtime account gets SELECT only, on
`Workflow`, `WorkflowVersion` and `__EFMigrationsHistory`.

Import/admin rights, derived from the code:

| Operation | Tables | Rights |
|---|---|---|
| Startup schema check (`HasExpectedSchemaAsync`) | `__EFMigrationsHistory` | SELECT |
| Startup load workflow (`GetPublishedByNameAsync`) | `Workflow`, `WorkflowVersion` | SELECT |
| Import: list and find workflow (`ListWorkflowsAsync`, `WorkflowExistsByNameAsync`) | `Workflow` | SELECT |
| Import: create workflow (`CreateWorkflowAsync`) | `Workflow` | SELECT, INSERT |
| Import: save draft (`SaveDraftAsync`) | `Workflow`, `WorkflowDraft` | SELECT, INSERT, UPDATE |
| Import: publish (`PublishAsync`, `InsertVersionAsync`) | `WorkflowDraft`, `Workflow`, `WorkflowVersion` | SELECT (`WorkflowDraft`), SELECT + UPDATE (`Workflow`), SELECT + INSERT (`WorkflowVersion`) |

Notes, derived from the code:

- Publishing inserts a new `WorkflowVersion` row and updates `Workflow.UpdatedUtc`. It does not
  update or delete `WorkflowVersion` rows, so no UPDATE right is needed on `WorkflowVersion`.
- Publishing does not delete the draft. The draft stays in `WorkflowDraft` and is overwritten on
  the next save, so no DELETE right is needed.
- `sp_getapplock` is a system stored procedure that every database user can execute. The
  permissions script does not grant EXECUTE on it.
- The import command also runs the schema check, so the import account needs SELECT on
  `__EFMigrationsHistory`.

## Logs

The console and `logs\nova-ivr-engine-YYYYMMDD.log` next to the program. One file per day,
14 days kept.
