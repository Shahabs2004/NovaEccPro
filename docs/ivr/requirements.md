# NOVA IVR: requirements

The inbound IVR module of the NOVA suite (ECC, CDR, IVR). This document says what to build. It is not a task list: work is given one small step at a time, and only that step is built.

Real addresses, host names and passwords never go into this file or into Git.

## 1. Scope

An inbound-only telephone answering service: it receives calls, plays prompts, collects keypad input, records messages, saves the call and hangs up. Administrators design the call flow without code changes or restarting the engine.

Not included: outbound calls or dialing, callbacks, transfers, agent queues, operator extensions, CTI or JTAPI, speech recognition, AI voice conversations, ITSM tickets, whitelist.

## 2. Environment and limits

- Windows Server 2022, SQL Server, Cisco Unified Communications Manager (CUCM) 15, Cisco Unity Connection.
- Calls arrive over an IP SIP trunk that the CUCM administrator configures.
- The application never changes CUCM or Unity Connection and never assumes admin access to them. Voicemail pilot 700 is not touched. No CTI route points, no outbound routes.

## 3. Technology

C#, .NET 10 (LTS), SIPSorcery 10.0.21 or later, Worker Service, ASP.NET Core, Entity Framework Core with migrations, structured logging, WAV audio. No major paid dependency without approval. SIPSorcery's licence has an extra use restriction: review it before any production use.

## 4. Architecture

| Part | Role |
|---|---|
| NovaIvr.Engine | Windows service: SIP, RTP, playback, keys, workflows, recording, call records |
| Nova portal | All IVR pages, under the IVR menu, with the portal's sign-in, roles and audit log. No separate IVR website |
| Projects | NovaIvr.* inside NovaSuite.slnx (Domain, Workflow, Telephony, Data, Engine, tests). No separate solution. Add a project only when needed |

- The engine works without the portal. Restarting or updating the portal never affects calls.
- Portal and engine share the IVR database for configuration. A secured, loopback or authenticated API gives engine status, active calls, events and diagnostics.
- The engine caches published workflows and the blacklist. If SQL is unreachable, call records are queued to disk and saved later.
- SIP code stays behind an interface, so workflows are tested with a fake call.
- Shared settings (SQL Server, time zone, calendar, language, users) are entered once in the portal.

## 5. SIP and media

Defaults, all configurable: UDP, port 5060, no registration, no authentication, G.711 PCMU/PCMA, RFC 4733 keys.

- INVITE, 100 Trying, answer, ACK, BYE, CANCEL, error responses, SDP negotiation.
- OPTIONS ping, hold and resume (re-INVITE), session refresh, INVITE without SDP.
- Accept SIP only from configured peer addresses. Never place a call.
- RTP port range and advertised media IP are explicit settings. Detect RTP timeout.
- Play audio while receiving keys. Count each key once.
- Separate media session per call; audio is never mixed.
- Malformed messages and unsupported codecs are handled without crashing.
- Caller hang-up is handled at every point.

## 6. Call handling

INVITE, new Call ID, read caller and called number, create the call record, answer, load the published workflow version, run it in its own context, save, hang up, set the final status.

- Many calls at once, fully isolated (variables, audio, recordings).
- Configurable concurrent call limit (proposed start: 30). Extra calls are rejected and logged.
- No blocking work on SIP or media paths.
- Documented behaviour for active calls when the engine is stopped. Windows service recovery is configured.

## 7. Workflows

Defined by administrators, stored in SQL Server, run by the engine. Nothing about the conversation is hard-coded.

### Designer
Create, rename, add, edit, delete, reorder and connect steps; branches, error and timeout paths; save draft, validate, publish, history, roll back. Row-based editor first ("on outcome, go to step"); a graphical editor may follow. Usable by a non-programmer.

### Step types
| Group | Steps and settings |
|---|---|
| Audio | Play audio, greeting, goodbye, error message |
| Input | Collect digits, numeric code, menu choice: prompt, min and max digits, end key, timeout, retries, invalid and no-input behaviour, output variable |
| Recording | Record voice: instruction, max and min duration, silence detection and timeout, end key, max attempts, format, storage, output variable |
| Logic | If/else, compare variables, check input, switch |
| Data | Set variable, save call data, log event |
| Call | Hang up |
| Security | Check blacklist |

Each step returns an outcome (success, timeout, invalid, silence, retry limit) that points to the next step. Retries and timeouts are settings and outcomes of steps, not separate steps, so backward jumps and endless loops are impossible.

### Conditions
Blacklisted or not; variable empty or not, equal or not, numeric comparison; input received or timed out; recording valid or silent; retry limit reached.

### Variables
Typed and private to one call. Automatic: CallId, CallerID, CalledNumber, CallerCode, IsBlacklisted, MenuSelection, ProblemDescription, RecordingPath, RecordingDuration, RecordingAttempt. Administrators may add their own.

### Versions
One editable draft. Publishing creates an unchangeable numbered version with time and author. New calls use the new version; running calls keep theirs. Roll back publishes a copy of an old version. No engine restart.

### Validation before publishing
Required settings, audio references, branch destinations, variables, every path ends, no cycles, recording settings. Invalid workflows cannot be published. A missing blacklist check gives a prominent warning.

## 8. Blacklist

A normal workflow step that sets IsBlacklisted, so the workflow decides what happens (for example: announce, then hang up). Entries: number, permanent or temporary, reason, expiry, created date and user. Numbers are normalised before comparison. Behaviour without Caller ID is configurable.

## 9. Default example workflow (every step editable)

1. Check blacklist. If blocked: announcement, hang up.
2. Greeting.
3. Collect the caller code, ending with #, into CallerCode. Prompt: «لطفاً کد شعبه یا کد پرسنلی خود را وارد کنید.» The code is not classified as branch or personnel code.
4. No input: retry; the administrator chooses whether the call may continue without a code.
5. Instruction to describe the problem.
6. Record: max 60 s, 2 retries, WAV, silence detection on, # ends early. No playback or confirmation. All attempts are kept.
7. Save call data.
8. Goodbye.
9. Hang up.

## 10. Recording and audio library

Recordings: one set per call, metadata in SQL, attempts kept, empty or broken files never marked successful, files closed after use, hang-up during recording handled, never blocks other calls.

Audio library: upload with validation, preview, rename, delete unused, duration, size, format; converted to the telephony format (8 kHz, 16-bit mono). Audio used by a published version is never overwritten or deleted. Prompts and recordings are stored separately.

Storage root is configurable: Audio, Recordings\yyyy\MM\dd\CallId, Logs, Backups. Retention and cleanup are configurable, never delete a file being written, show disk usage and warn when space is low.

## 11. Portal pages

- **Overview:** total, today, active, successful, failed and blacklisted calls; recording time; engine, SIP and database health; recent calls and errors. Updates live.
- **Call history:** Call ID, caller, called, CallerCode, start, end, duration, status, workflow and version, recording. Search by number and CallerCode; filter by date, status, workflow. Detail page with executed steps, times and results, all attempts, playback and download.
- **Workflows, Audio, Blacklist, Service diagnostics, Reports.**
- **IVR settings:** listen IP, port, transport, peers, authentication, SIP timeouts, RTP range, media IP, codecs, media timeout, concurrent limit, call and workflow time limits, database retries, log level, storage paths, recording defaults, retention. Changes are validated before they apply.

Clear, responsive, accessible pages with validation, confirmations, loading, error and empty states. Persian text and right-to-left are provided by the portal.

## 12. Data

IVR database: Call (id, caller, called, start, answer, end, duration, status, workflow, version, end reason, SIP Call-ID), Recording, CallVariable, CallEvent, Workflow, WorkflowDraft, WorkflowVersion, EntryPoint (called number to workflow), BlacklistEntry, AudioFile, Setting. Indexes, referential integrity, migrations. Audio is kept in files, not in SQL. Users, roles and audit log belong to the portal database.

## 13. Security

Portal sign-in over HTTPS, hashed passwords, roles (Administrator, Supervisor, Read-only) with permissions. Only authorised users change workflows, blacklist, settings or recordings, or listen to recordings. Safe file uploads, input validation, protected secrets, secured internal API, audit of administrative actions. No configuration or credentials hard-coded.

## 14. Logging

Every line of a call carries its Call ID: SIP events, workflow and step results, playback, recording, blacklist result, database errors, end reason. Log that keys were received, not their values; no passwords or other sensitive data in ordinary logs. Rotation, levels, health checks.

## 15. Testing

- Unit: workflow execution, branches, variables, blacklist, input and timeout, recording validation and retries, versions, call isolation.
- Integration: SQL, publishing and loading, audio, recording storage, internal API.
- Telephony (simulated): INVITE, ACK, BYE, SDP, RTP both ways, G.711, RFC 4733, hang-up, concurrent calls.
- End to end: a full call on the default workflow, and the blacklist path.
- Failure cases: no Caller ID, no or invalid input, silence, hang-up during playback or recording, database down, portal restart, publishing during a call, simultaneous callers.

Report automated, simulated and real CUCM tests separately. Never claim a test that was not run. Telephony is not complete without a real CUCM test.

## 16. Delivery

Install scripts and Windows services on Server 2022, database migrations, configuration template, firewall guide for SIP and RTP, first administrator, backup, upgrade and troubleshooting guides, user and administrator documents, known limitations.

## 17. Accepted when

Answers inbound SIP calls; plays configurable prompts; collects keys and CallerCode; stores Caller ID; blocks callers through workflow logic; follows branches; records with retries; keeps full history and recordings; administrators design, publish and roll back workflows without affecting running calls; dashboard and secure administration work; concurrent calls are isolated; logs allow per-call diagnosis; runs as Windows services and recovers from errors and restarts.

## 18. Rules for the coding agent

Inspect the repository first and do not overwrite or remove existing work. Build and test after each step. No fake, mock or hard-coded behaviour in place of the real thing, and no critical TODOs. If something cannot be done, stop and say why. Ask before changing the architecture, adding outbound or ITSM functions, adding paid dependencies, destroying data or anything touching Cisco.
