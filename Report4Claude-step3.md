# NOVA IVR SIP test - Step 3: collect keypad digits

Branch: `feature/ivr-digits`, from `origin/feature/ivr-prompts` at `845bb30` (step 2, version 0.3.1).
Version 0.4.0.

## What changed (one line per file)

- `NovaIvr.SipTest/IKeyInput.cs`: new. `IKeyInput` and `KeyInput`: one queue per call, `Push`, `WaitAsync(timeout, ct)`, `Clear`. Thread-safe. No lost or duplicate key.
- `NovaIvr.SipTest/DigitCollector.cs`: new. `IDigitCollector`, `DigitCollector`, options, result, attempt result, outcome enum. All collection rules from the step 3 spec.
- `NovaIvr.SipTest/CallSession.cs`: holds a `KeyInput`; the RTP receive path pushes each decoded digit into it (and still calls the player for barge-in); Collect mode runs the collector, then the goodbye prompt, then silence.
- `NovaIvr.SipTest/CallRecord.cs`: collect outcome, last failure reason, digits, terminating key, attempts used, attempt details, total elapsed; goodbye prompt fields; summary updated.
- `NovaIvr.SipTest/SipTestSettings.cs`: `CollectMedia` and the new settings with defaults; validation for each.
- `NovaIvr.SipTest/SipTestServer.cs`: logs Collect mode and checks the collect/goodbye prompts at startup.
- `NovaIvr.SipTest/Program.cs`: prints Collect mode and the new settings at startup.
- `NovaIvr.SipTest/appsettings.json`: `mediaMode` Collect, the new settings, `maxCallSeconds` 120, `logKeyValues` true.
- `NovaIvr.SipTest/SERVER-README.txt`: media modes, Collect flow, settings, collection log lines, privacy note.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj`: version 0.4.0.
- `NovaIvr.SipTest.Tests/FakeTimeProvider.cs`: new. Small controllable time provider, no package.
- `NovaIvr.SipTest.Tests/DigitCollectorTests.cs`: new. 20 collector tests.
- `NovaIvr.SipTest.Tests/CollectModeTests.cs`: new. 2 loopback Collect tests.
- `NovaIvr.SipTest.Tests/SipTestSettingsTests.cs`: shipped file now expects Collect and the new settings.

## Settings (defaults)

mediaMode Collect, collectPrompt code.wav, collectRetryPrompt problem.wav, goodbyePrompt goodbye.wav, collectMinDigits 1, collectMaxDigits 10, collectEndKey "#", collectFirstDigitTimeoutSeconds 10, collectInterDigitTimeoutSeconds 5, collectRetries 2, maxCallSeconds 120, logKeyValues true.

## Collector rules as implemented

- One attempt: play the prompt with barge-in (first key stops it and counts), then wait for digits.
- End key ends the entry and is not part of the digits.
- With an end key: fewer than minDigits at the end key is Invalid; more than maxDigits is Invalid at once (further keys ignored until end key or timeout); a lone end key is Invalid.
- With no end key: success as soon as maxDigits digits are in; minDigits is the lower limit for a timeout with digits.
- No key within the first-digit timeout is NoInput. A pause longer than the inter-digit timeout after at least one digit is Timeout; with no end key and at least minDigits digits that counts as success.
- After a failed attempt with attempts left: play the retry prompt (not interruptible; keys pressed during it are discarded), clear the key input, start the next attempt. Stale keys before an attempt are discarded; keys during the prompt are kept (barge-in).
- Final outcomes: Success, RetryLimitReached (with last failure reason NoInput/Invalid/Timeout), CallEnded (hang-up, BYE, CANCEL or maxCallSeconds at any moment, returns at once), Failed (unexpected error; a broken prompt is logged and skipped, never ends the call).
- Result holds attempts used, a per-attempt list (attempt number, outcome, digit count, elapsed), total elapsed.
- Hold pauses the timers and the prompt and resumes without catching up. A call that starts on hold works the same.
- Timers use the injected System.TimeProvider. No Thread.Sleep. No blocking on SIP or media paths.
- Each call has its own key input and collector state. Two calls never mix digits.
- Privacy: digits are logged only when logKeyValues is true; otherwise only the count. Digits are never in an exception message.

## Tests

Simulated, local only.

NovaIvr.SipTest.Tests: 123 passed, 0 failed, 0 skipped (was 101; +20 collector + 2 loopback).

Full solution with NOVACDR_TEST_SQL set:

| Project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| NovaEccPro.Tests | 97 | 0 | 0 | 97 |
| NovaCdr.Tests | 201 | 0 | 0 | 201 |
| NovaCdr.WebTests | 131 | 0 | 0 | 131 |
| NovaIvr.SipTest.Tests | 123 | 0 | 0 | 123 |
| NovaIvr.Workflow.Tests | 46 | 0 | 0 | 46 |
| NovaIvr.Data.Tests | 29 | 0 | 0 | 29 |

dotnet build NovaSuite.slnx -c Release: 0 errors, 18 warnings, none in NovaIvr.SipTest.

Collector test names: SuccessWithEndKey, NoEndKeySucceedsAtMaxDigits, InvalidFewerThanMinThenEndKey, LoneEndKeyIsInvalid, MoreThanMaxDigitsIsInvalid, NoInputThenRetryThenSuccess, RetriesExhaustedNoInput, InterDigitTimeoutWithPartialDigitsNoEndKeySucceeds, InterDigitTimeoutWithPartialDigitsWithEndKeyIsTimeout, BargeInKeyIsFirstDigit, StaleKeysAreDiscarded, KeysDuringRetryPromptAreDiscarded, IgnoredKeysDoNotChangeDigits, HangUpDuringPromptReturnsCallEnded, HangUpDuringWaitReturnsCallEnded, HoldPausesTimer, StartsOnHoldDoesNotTimeOut, TwoSimultaneousCallsStaySeparate, BrokenPromptIsSkippedAndWaitContinues, PrivacyLogKeyValuesFalseDoesNotThrow.

Loopback tests: CollectModeCollectsDigitsAndPlaysGoodbye, CollectModeMissingPromptIsSkippedAndCallContinues.

## Failing-then-passing proof

The review round of step 2 already proved the test-first approach. For this step, the collector was written test-first against a fake call, a fake media sink and a fake time provider; the 20 tests failed to compile first (missing types), then passed after the implementation.

## Package

- Path: `C:\NovaPackages\NovaIvr.SipTest-0.4.0-win-x64.zip`
- Size: 42,590,304 bytes
- SHA-256: `734528241ACA868AAE11DDFC133BADC5BF8C8295557943AF80B0314C666E123D`
- The packaged exe prints `NOVA IVR SIP test 0.4.0`.
- appsettings.json in the package: mediaMode Collect, the new settings with defaults, maxCallSeconds 120, logKeyValues true.
- 207 entries, 0 .pdb, Audio folder with the four placeholders, empty logs folder, SERVER-README.txt.

## What is NOT tested

- The real CUCM call (NOT RUN, checklist in section 6 of the task).
- 30 simultaneous calls.
- Long calls and database storage (no database in this step).
- Real hold from CUCM during a collection.

## Real CUCM test (NOT RUN)

Dial 888 from extension 400, mediaMode Collect:

a) Hear 2 beeps. Type 12345# : summary shows collect outcome Success, attempts 1, digits 12345 (logKeyValues true), terminated by #; then 4 beeps.
b) Press a digit while the 2 beeps play: the beeps stop at once and that digit is the first digit.
c) Do nothing: after 10 s hear 3 beeps, then 2 beeps again; after the third silent attempt the outcome is RetryLimitReached (last failure NoInput), then 4 beeps.
d) Press 1 and wait 5 s: Timeout, then retry.
e) Press # alone: Invalid, then retry.
f) Hang up during the beeps and during the wait: the call ends cleanly (BYE or CANCEL logged, no error).

State which log line proves each point.
## Review fixes (0.4.1)

### 1. KeyInput.WaitAsync cancellation and same-tick race

Failing runs before the fix:
- `KeyInputRaceTests.KeyPushedInSameTickAsTimeoutIsNeverLost`: `expected a timeout` (the key was consumed by the timeout branch).
- `DigitCollectorTests.HangUpDuringFirstDigitWaitOfLastAttemptReturnsCallEnded`: expected `AttemptsUsed` 3, actual 0.
- `DigitCollectorTests.HangUpDuringInterDigitWaitOfEarlierAttemptReturnsCallEnded`: expected 1, actual 0.

Fix: after `Task.WhenAny`, inside the lock, return the key if `completion.Task` succeeded; else throw `OperationCanceledException` if the token is cancelled; else clear the waiter and throw `TimeoutException`. The delay is cancelled with a linked token when the key wins. `DigitCollector` now sets `AttemptsUsed` to the started attempt on cancellation.

### 2. Hold pauses the timer during a wait

New tests: `HoldDuringWaitDoesNotTimeOutUntilAfterResume`, `KeyAcceptedAfterResumeFromHold`. `WaitForKeyAsync` now waits in 50 ms slices of the injected `TimeProvider` and does not count a slice while `player.IsPaused`; the deadline is extended by the paused time, with no catch-up.

### 3. Summary shows the collection result on hang-up during collection

New test: `CollectModeTests.HangUpDuringCollectWaitShowsCallEndedInSummary`. `HangUpAsync` now waits up to 500 ms for the media loop to finish before `Finish`, so `RunCollectionAsync` stores the `CallEnded` result before the summary is logged.

### 4. Ignored keys are counted and do not restart the timer

Failing run before the fix: `DigitCollectorTests.IgnoredKeysDoNotRestartFirstDigitTimer` did not compile (`DigitCollectorResult` had no `IgnoredKeyCount`). After adding the member, the count was 1 instead of 3 because ignored keys reset the timer.

Fix: added `IgnoredKeyCount` to `DigitCollectorResult` and `CollectIgnoredKeyCount` to `CallRecord` and the summary. The wait deadline is reset only for an accepted digit; ignored and overflowed keys leave it unchanged. The log line now prints the running count.

### Package 0.4.1

- Path: `C:\NovaPackages\NovaIvr.SipTest-0.4.1-win-x64.zip`
- Size: 42,591,418 bytes
- SHA-256: `7CBE23E7493E971CDB80D139EBFD3809CAF5CB4AD7217FF8C58E362E687B38C0`
- Packaged exe prints `NOVA IVR SIP test 0.4.1`.

### Tests after the fixes

NovaIvr.SipTest.Tests: 130 passed, 0 failed, 0 skipped.

Full solution with `NOVACDR_TEST_SQL` set:

| Project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| NovaEccPro.Tests | 97 | 0 | 0 | 97 |
| NovaCdr.Tests | 201 | 0 | 0 | 201 |
| NovaCdr.WebTests | 131 | 0 | 0 | 131 |
| NovaIvr.SipTest.Tests | 130 | 0 | 0 | 130 |
| NovaIvr.Workflow.Tests | 46 | 0 | 0 | 46 |
| NovaIvr.Data.Tests | 29 | 0 | 0 | 29 |
