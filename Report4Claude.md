# Report 4: IVR workflow core (step 2)

Branch: `feature/ivr-workflow-core` (pushed, NOT merged into main).
Commit: `4322b24 feat(ivr): workflow definition, validator and interpreter`.

## Starting point checks

- `git status`: no modified tracked files. Untracked notes, screenshots and `contacts.csv` were left
  alone and not committed.
- `git fetch --prune origin`: OK. `feature/ivr-workflow-core` did not exist locally or on the remote.
- `git log --oneline -6 origin/main` showed `809cef5 Merge feature/ivr-sip-test-pcma` at the top.
- Branch created with `git switch -c feature/ivr-workflow-core origin/main`.
- Baseline run, `NOVACDR_TEST_SQL` set to LocalDB `NovaCdrTest`:

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| NovaIvr.SipTest.Tests | 7 | 0 | 0 |
| NovaEccPro.Tests | 97 | 0 | 0 |
| NovaCdr.WebTests | 131 | 0 | 0 |
| NovaCdr.Tests | 201 | 0 | 0 |

`CallExportTests.FileIsWrittenWhileTheRowsAreRead` did not fail in this run, so no rerun was needed.

## Part 1: projects

- `NovaIvr.Workflow` (net10.0 class library, no packages) and `NovaIvr.Workflow.Tests` (xunit, same
  package versions as the other test projects), both in `NovaSuite.slnx`.
- `.github/workflows/ci.yml`: new step `Test NOVA IVR workflow core`
  (`dotnet test NovaIvr.Workflow.Tests -c Release`).
- `NovaIvr.Workflow` has no reference to SIPSorcery or to `NovaIvr.SipTest`.

## Part 2: definition

- `WorkflowDefinition`: `schemaVersion` (1 only), `name`, `startStepId`, `steps`.
- `WorkflowStep`: `id`, `type`, `settings` (raw JSON) and `next` (outcome name to step id).
- Step types: PlayAudio, CollectDigits, CheckBlacklist, SetVariable, Compare, SaveCallData, HangUp.
- `WorkflowParser` reads the JSON with `System.Text.Json`. `WorkflowParseException` covers: empty
  JSON, invalid JSON, a root that is not an object, a missing or wrong `schemaVersion`, missing
  `steps`, a step with no id or no type, an unknown step type, and a `settings`/`next` that is not an
  object.

## Part 3: validator

`WorkflowValidator.Validate` returns errors and warnings, each with the step id and a message.
Errors: no start step, a start step that does not exist, duplicate ids, an outcome to a missing step,
an unknown step type, missing or out-of-range settings (`minDigits > maxDigits`, `maxAttempts < 1`,
`timeoutSeconds < 1`, a missing `audio`, `prompt`, `output`, `name`, `type`, `operator`, `value` or
`variables`, an unknown operator or variable type, a HangUp with outcomes), an unreachable step, a
cycle anywhere in the graph, a non-HangUp step with no outcome (a path that does not end in HangUp),
and a Compare variable that no step sets. Warning: no CheckBlacklist step.

## Part 4: interpreter

- `ICallChannel`: `CallId`, `CallerId`, `CalledNumber`, `PlayAsync`, `CollectDigitsAsync`,
  `IsBlacklistedAsync`. ASCII only, no audio file or SIP type.
- `WorkflowInterpreter.RunAsync(workflow, channel, ct)`: auto variables CallId, CallerID,
  CalledNumber; IsBlacklisted set by CheckBlacklist; CallerCode (or any name) set by CollectDigits.
- CollectDigits repeats up to `maxAttempts`: a short or long digit string is retried; after the last
  attempt it takes `timeout` if the last attempt timed out, otherwise `invalid`.
- Caller hang-up (a cancelled token or `OperationCanceledException` from the channel, or
  `DigitsOutcome.CallerHungUp`) ends the run with `CallerHungUp` and the saved call data. No exception
  escapes. The step that was running is in the executed list with the outcome `hungUp`.
- Result: status (Completed, CallerHungUp, Failed), executed steps with start, end and outcome, saved
  call data, and a reason when the run failed.
- Step limit default 1000. A runtime that goes past it ends as Failed with a reason.
- No static state: variables and call data are local to each run.

## Part 5: tests (46)

- Default flow (requirements section 9, as far as this step supports it) as JSON in the test: normal
  call, blocked caller, no input then retry, no input after all attempts (timeout outcome), too-short
  digits after all attempts (invalid outcome).
- Caller hang-up during PlayAudio and during CollectDigits; the second keeps the saved call data.
- Compare: all six operators, numbers compared as numbers (`9` less than `10`, as text and as a
  number), text comparison.
- Two runs at the same time with different callers keep their own `CallerCode`.
- Validator: one test per error and the warning; the default flow has no errors and no warnings.
- Parser: bad JSON, empty JSON, unknown step type, wrong schemaVersion, missing schemaVersion, a step
  without an id.
- A cycle is rejected by the validator; with the validator bypassed, the step limit stops the run.

## Final test run (whole solution, NOVACDR_TEST_SQL set)

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| NovaIvr.Workflow.Tests | 46 | 0 | 0 |
| NovaIvr.SipTest.Tests | 7 | 0 | 0 |
| NovaEccPro.Tests | 97 | 0 | 0 |
| NovaCdr.WebTests | 131 | 0 | 0 |
| NovaCdr.Tests | 201 | 0 | 0 |

Total: 482 passed, 0 failed, 0 skipped. Build had no warnings from the new projects.

## What is NOT verified

- Everything runs with a fake channel. No real audio, no SIP call, no phone, no CUCM.
- The validator is a static check of the graph. It does not prove that a workflow behaves well with
  real callers.
- Compare reads an unset variable as empty. A workflow that passes validation can still compare an
  automatic variable that a channel leaves empty.
- Numbers are compared as numbers when both sides parse as numbers; otherwise text order is used.
  This rule is mine, not from the requirements file.
- Retry behaviour when the last attempt has a different reason than an earlier one takes the last
  attempt's reason. For example, a timeout then a short code gives `timeout`.
- Step timing uses the machine clock (`DateTimeOffset.Now`). The times were not compared with an
  external clock.
- No concurrency stress test: two runs are covered, not many at once.
- The CI job for the new step has not run yet on GitHub at the time this report was written.
