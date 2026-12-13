# IVR Step 4 - record the caller's voice to WAV files (0.5.6)

Branch: feature/ivr-record. Version 0.5.6. Real CUCM tests: NOT RUN.

## The two changes

1. Hang up after the goodbye. Found in the real CUCM test: after the goodbye prompt the IVR stayed
   silent until the caller hung up or `maxCallSeconds` ended the call. Record and Collect calls now
   end themselves. After the goodbye prompt (outcome Completed, missing, or failed) the call waits
   `hangUpDelayMilliseconds` and then sends BYE through the existing `HangUpAsync` path. The end
   reason is `the IVR flow finished`.
   - New settings: `hangUpAfterGoodbye` (default true) and `hangUpDelayMilliseconds` (default 500,
     range 0-5000). Both are validated, and both are in `appsettings.json`, `SERVER-README.txt` and
     the startup output.
   - Prompt, Silence and TestTone modes are not changed.
   - A caller on hold does not get the BYE until the call resumes or ends.
   - With `hangUpAfterGoodbye` false the old behaviour stays.
   - The record or collect result is stored before the goodbye starts, so it is stored before the
     call summary. A caller hang-up during or right after the goodbye causes no second BYE and no
     exception (`_ended` guards `HangUpAsync`).
2. No goodbye after the call ended. In Record and Collect modes the goodbye prompt does not start
   when the call already ended (caller hung up or token cancelled), so no `goodbye prompt start` or
   `goodbye prompt end` line is written. The summary is still written once.
   The line at answer now names the real media mode. Before, every mode other than Prompt and
   Silence printed `Media mode TestTone: playing the test tone`.

## What changed in the code

- `NovaIvr.SipTest/GoodbyeHangUp.cs` (new): the small decision method, no clock and no SIP.
  `GoodbyeHangUp.Decide(mediaMode, hangUpAfterGoodbye, held, callEnded)` returns `StaySilent`,
  `HangUpNow` or `WaitForResume`. A call that already ended always gives `StaySilent`; only Record
  and Collect can hang up; a held call gives `WaitForResume`.
- `NovaIvr.SipTest/CallSession.cs`
  - `EndAfterGoodbyeAsync` calls the decision, waits for the resume when the caller is on hold,
    waits `hangUpDelayMilliseconds`, checks the call again, and calls
    `HangUpAsync("the IVR flow finished", waitForMediaLoop: false)`. It runs after the goodbye in
    the Record and Collect branches only.
  - `IsCallEnded` (token cancelled or `_ended`) is used by the goodbye and by the new end step.
  - `PlayGoodbyePromptAsync` returns before loading the file and before the start line when the
    call already ended. It records `GoodbyePromptOutcome = "CallEnded"`.
  - `HangUpAsync` has a `waitForMediaLoop` parameter. A hang-up from inside the media loop does not
    wait for the media loop (it is the media loop), so no 500 ms stall.
  - The answered line names Prompt, Silence, Collect, Record or TestTone. The later
    `collecting keypad digits` and `recording voice` lines no longer repeat `call answered`.
- `NovaIvr.SipTest/SipTestSettings.cs`: `HangUpAfterGoodbye` (true) and `HangUpDelayMilliseconds`
  (500), with the range check 0-5000.
- `NovaIvr.SipTest/appsettings.json`, `NovaIvr.SipTest/SERVER-README.txt`,
  `NovaIvr.SipTest/Program.cs`: the two settings and the new startup line
  `hang up after goodbye: yes, delay 500 ms (Record and Collect modes only)`.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj`: version 0.5.6.
- `NovaIvr.SipTest.Tests/TestSipCaller.cs`: `ByeCount`, so a test can check that exactly one BYE
  arrived. (Test code only.)

## Tests first

New files: `NovaIvr.SipTest.Tests/GoodbyeHangUpDecisionTests.cs` and
`NovaIvr.SipTest.Tests/GoodbyeHangUpLoopTests.cs`. New tests in
`NovaIvr.SipTest.Tests/SipTestSettingsTests.cs`. Real settings objects, real files in a temp
folder, real loopback SIP call with a SIPSorcery caller, log files read from disk.

### (a) Decision method and (b) settings: first output

The type and the two settings did not exist yet, so the test project did not compile. That was the
first failure:

```
NovaIvr.SipTest.Tests\GoodbyeHangUpDecisionTests.cs(15,105): error CS0246: The type or namespace
name 'GoodbyeHangUpAction' could not be found (are you missing a using directive or an assembly
reference?)
NovaIvr.SipTest.Tests\GoodbyeHangUpDecisionTests.cs(12,47): error CS0103: The name
'GoodbyeHangUpAction' does not exist in the current context
```

Then the decision type existed and the settings had their defaults but no range check:

```
  Failed SipTestSettingsTests.AHangUpDelayOutsideTheRangeIsRejected(delay: 5001) [8 ms]
   Assert.Throws() Failure: No exception was thrown
  Failed SipTestSettingsTests.AHangUpDelayOutsideTheRangeIsRejected(delay: -1) [< 1 ms]
   Assert.Throws() Failure: No exception was thrown
  Failed SipTestSettingsTests.TheShippedAppSettingsFileHoldsTheServerValues [48 ms]
   Assert.Contains() Failure: Sub-string not found
Not found: "\"hangUpAfterGoodbye\""
Failed!  - Failed:     3, Passed:    36, Skipped:     0, Total:    39
```

The seven decision tests passed on their first run after the compile error was cleared. They could
not fail on an assertion, because the type they call did not exist before this round.

### (c) and (d) Media loop: first output

```
  Failed GoodbyeHangUpLoopTests.TheCallerHangsUpDuringTheRecordingAndNoGoodbyeStarts [1 s]
   Assert.DoesNotContain() Failure: Sub-string found
                                ↓ (pos 1947)
String: ···"61aa215264f31b32c7] goodbye prompt start:"···

  Failed GoodbyeHangUpLoopTests.RecordModeHangsUpOnceAfterTheGoodbyeAndTheDelay [25 s]
   The program did not end the call after the goodbye.
   at GoodbyeHangUpLoopTests.RecordModeHangsUpOnceAfterTheGoodbyeAndTheDelay()

  Failed GoodbyeHangUpLoopTests.TheAnsweredLineNamesCollectMode [147 ms]
   Assert.DoesNotContain() Failure: Sub-string found
                                ↓ (pos 1357)
String: ···"b52] call answered. Media mode TestTone: "···

  Failed GoodbyeHangUpLoopTests.TheAnsweredLineNamesRecordMode [166 ms]
   Assert.DoesNotContain() Failure: Sub-string found
                                ↓ (pos 1360)
String: ···"5ee] call answered. Media mode TestTone: "···

Failed!  - Failed:     4, Passed:     0, Skipped:     0, Total:     4
```

The first `TheAnsweredLineNames*` run passed, because the assertion only looked for
`call answered. Media mode Collect` (and `Record`), which the later collection and recording lines
already printed. The test was made stronger with `Assert.DoesNotContain("Media mode TestTone", log)`
and then failed, as shown above.

### Result after the fix

```
Passed!  - Failed:     0, Passed:    43, Skipped:     0, Total:    43  (GoodbyeHangUpDecisionTests +
SipTestSettingsTests + GoodbyeHangUpLoopTests)
```

## Table: test -> failed first?

| Test | Failed first? | Note |
|------|---------------|------|
| Decide: Record/Collect -> HangUpNow (3 cases) | compile error only | the type did not exist; no assertion could fail |
| TheSettingOffKeepsTheOldBehaviour | compile error only | same |
| TheOtherModesAreNeverEnded (3 cases) | compile error only | same |
| AheldCallWaitsForTheResume | compile error only | same |
| AnEndedCallStaysSilentEvenWhenHeld | compile error only | same |
| AnEndedCallStaysSilentWithoutHeld | compile error only | same |
| AHangUpDelayOutsideTheRangeIsRejected (2 cases) | yes | no exception was thrown |
| AHangUpDelayOnTheEdgesIsAccepted (2 cases) | no | 0 and 5000 were never refused |
| TheDefaultsAreTheServerValues (new asserts) | no | the default 500 was there with the stub; the check is for the real default |
| TheShippedAppSettingsFileHoldsTheServerValues | yes | the two keys were not in the file |
| RecordModeHangsUpOnceAfterTheGoodbyeAndTheDelay | yes | no BYE at all; the call stayed silent |
| TheCallerHangsUpDuringTheRecordingAndNoGoodbyeStarts | yes | `goodbye prompt start` was logged after the hang-up |
| TheAnsweredLineNamesRecordMode | yes (after the stronger assert) | the line said `Media mode TestTone` |
| TheAnsweredLineNamesCollectMode | yes (after the stronger assert) | the line said `Media mode TestTone` |

## Test counts

| Project | Result |
|---------|--------|
| NovaIvr.SipTest.Tests | 186 passed, 0 failed, 0 skipped |
| NovaIvr.EccPro.Tests | 97 passed, 0 failed |
| NovaIvr.Cdr.Tests | 142 passed, 59 skipped, 201 total |
| NovaIvr.Cdr.WebTests | 131 passed, 0 failed |
| NovaIvr.Ivr.Workflow.Tests | 46 passed, 0 failed |
| NovaIvr.Ivr.Data.Tests | 29 skipped (no LocalDB), 0 failed |

SipTest was 168 in 0.5.5. It is 186 now: +10 decision tests (3 theory cases, 6 facts/theories),
+4 settings cases, +4 media-loop tests.

20x loop of `NovaIvr.SipTest.Tests`: the second loop is 20/20 passed. The first loop had one
failure in run 08 (1 test, 185 passed) whose name was not kept by the log; 6 runs just after it and
the whole second loop passed. The earlier rounds saw the same kind of single failure once, caused
by two tests taking the same UDP port between the probe and the bind.

## What was NOT tested

- Real CUCM tests: NOT RUN.
- The hold case was not exercised through a real call, only through the decision method. The media
  loop waits for the resume, but no test calls a Record or Collect call, puts it on hold and then
  resumes it after the goodbye.
- The 20-run loop failure of the first loop was not identified; its test name is not in the log.

## Package

- Self-contained win-x64, built from commit 3ecc593 (the report commit only adds this file).
- Path: `C:\NovaPackages\NovaIvr.SipTest-0.5.6-win-x64.zip`
- SHA-256: `8dd4be0b29433ec5b1c8df118d6b3cf3f7c2a9582d221b9875616e116554e837`
- Contents: 207 files, the program and its DLLs, `appsettings.json` with the two new settings,
  `SERVER-README.txt`, `Audio` with the four placeholder WAV files, empty `logs` and `Recordings`.
  No `.pdb`, no log file, no recording.
- The exe of the package printed `NOVA IVR SIP test 0.5.6` and the line
  `  hang up after goodbye: yes, delay 500 ms (Record and Collect modes only)` on start.
