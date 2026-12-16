# NovaIvr.Engine

The first runnable NOVA IVR engine. It listens for an inbound SIP call, answers it and runs a
workflow from a JSON file. It has no database connection in this version.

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

`appsettings.json` is in this folder and is copied next to the program. It uses the same keys as
`NovaIvr.SipTest/appsettings.json`, plus `workflowFile`. The SIP and media keys keep the same names
and defaults. The engine values that differ from the SIP test file:

| Setting | Engine value | Meaning |
|---|---|---|
| `workflowFile` | `sample-workflow.json` | Workflow JSON file. A relative name is taken from the program folder. |
| `audioFolder` | `C:\NovaIvr.Sip\Audio` | Prompt folder. Shared with the SIP test program for now. |
| `logKeyValues` | `false` | Key values and collected digits are logged only when true. |
| `mediaMode` | `Silence` | Not used by the engine while a call handler runs. It stays valid for the shared settings loader. |

The `record*` keys set the voice recording defaults (`recordStartBeep`,
`recordInitialSilenceTimeoutSeconds`, `recordSilenceThresholdDb`, `recordingsFolder`,
`minFreeDiskMegabytes`). The step settings in the workflow set the prompt, length, silence timeout
and end key.

## Logs

The console and `logs\nova-ivr-siptest-YYYYMMDD.log` next to the program. One file per day,
14 days kept.
