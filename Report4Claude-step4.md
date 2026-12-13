# IVR Step 4 - record the caller's voice to WAV files (0.5.5)

Branch: feature/ivr-record. Version 0.5.5. Real CUCM tests: NOT RUN.

## The bug

Real CUCM test, Record mode: the caller spoke and hung up during a recording, no key pressed.
`attempt-1.wav.part` stayed on disk, locked by the IVR process, and the partial recording was
never finalized.

Cause, confirmed in the code: the writer task used the call token
(`pcmChannel.Reader.ReadAllAsync(cancellationToken)`). A hang-up cancelled the token, the read
threw `OperationCanceledException`, `writer.Close()` never ran, and the `FileStream` stayed open.
The exception was only logged.

Second cause found while testing: on a hang-up with a valid partial recording the attempt got
`EndReason = "CallEnded (partial)"`, which did not match the `"CallEnded"` test in `RecordAsync`,
so the outcome became `Success` instead of `CallEnded`.

## What changed

- `NovaIvr.SipTest/VoiceRecorder.cs`
  - The writer task reads with `CancellationToken.None`, drains what is already queued after
    `Writer.Complete()`, and calls `writer.Close()` in a `finally` block.
  - The main loop catches `OperationCanceledException` and treats it as `CallEnded`; the recorder
    does not throw into the call.
  - `RecordAsync` checks `writer.CloseError` and a writer error again after the writer task ends,
    and calls `Close()` a second time (it is idempotent).
  - New rule for the attempt file: a writer error deletes the file. After a hang-up only a valid
    partial (speech detected and at least `recordMinSeconds`) is kept as `attempt-N.wav`; every
    other hang-up deletes the file. `DeleteAttemptFiles` removes both `attempt-N.wav` and
    `attempt-N.wav.part`.
  - A writer error sets verdict `Failed`, the attempt is marked `Failed`, and `RecordAsync`
    returns `Failed` with the reason "the recording writer failed". Nothing is thrown.
  - `EndReason` for a hang-up is now exactly `"CallEnded"`.
  - New optional constructor parameter `writerFactory` (test seam for a failing writer).
- `NovaIvr.SipTest/VoiceRecorder.cs` - `WavFileWriter`
  - `Close()` is idempotent (`_closed` flag), never throws, and always disposes the stream in a
    `finally`, also when the header patch fails or the rename fails.
  - A problem is reported in `CloseError` and through an optional log action.
  - The class is no longer sealed and `WritePcm` is virtual, so a test can inject a failing writer.
- `NovaIvr.SipTest/Program.cs`
  - On start the program counts stale `*.part` files under the recordings folder and prints one
    warning with the count, also written to the log. It never deletes them.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj`: version 0.5.5.
- `NovaIvr.SipTest.Tests/TestSipCaller.cs`: the test caller retries the bind of its SIP and RTP
  UDP port. One of the 20 loop runs failed with
  `System.ApplicationException : Unable to bind socket using end point 127.0.0.1:62544.` in
  `PromptModeTests.PromptModePlaysTheDemoPromptOnceAndThenSendsSilence`. The port probe and the
  bind are two steps, so another test can take the port in between. This is test code only, not
  a product bug.

## Tests first

New file `NovaIvr.SipTest.Tests/RecordingHangUpTests.cs`. Real files in a temp folder, real
`WavFileWriter`, real `VoiceRecorder`, fake clock (`FakeTimeProvider`), fake audio input. Packets
are fed while the recorder runs; the token is cancelled only after the last packet was read, so no
real-time sleep decides the result.

### Failing output against 0.5.4 (real output)

```
[xUnit.net 00:00:01.59]     RecordingHangUpTests.HangUpAfterSpeechKeepsFinalFile [FAIL]
  Assert.Equal() Failure: Values differ
Expected: CallEnded
Actual:   Success

[xUnit.net 00:00:02.40]     RecordingHangUpTests.NoPartFilesAfterEveryCancellationPath [FAIL]
  Assert.Empty() Failure: Collection was not empty
Collection: ["C:\Users\Shahab\AppData\Local\Temp\nova-ivr-"···, "C:\Users\Shahab\AppData\Local\Temp\nova-ivr-"···]

[xUnit.net 00:00:03.04]     RecordingHangUpTests.HangUpWithoutSpeechLeavesNoFile [FAIL]
  Assert.Empty() Failure: Collection was not empty
Collection: ["C:\Users\Shahab\AppData\Local\Temp\nova-ivr-"···]

[xUnit.net 00:00:03.66]     RecordingHangUpTests.HangUpBelowMinSecondsLeavesNoFile [FAIL]
  Assert.Empty() Failure: Collection was not empty
Collection: ["C:\Users\Shahab\AppData\Local\Temp\nova-ivr-"···]

Failed!  - Failed:     4, Passed:     1, Skipped:     0, Total:     5, Duration: 2 s
```

The collection in the `.part` test held two `*.part` files: the locked files from the bug.

### Result after the fix

```
Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10  (RecordingHangUpTests + WavFileWriterTests)
```

## Table: test -> failed first?

| Test | Failed first? | Note |
|------|---------------|------|
| HangUpAfterSpeechKeepsFinalFile | yes | outcome was Success, not CallEnded |
| HangUpWithoutSpeechLeavesNoFile | yes | `attempt-1.wav` stayed on disk |
| HangUpBelowMinSecondsLeavesNoFile | yes | `attempt-1.wav` stayed on disk (TooShort is deleted) |
| NoPartFilesAfterEveryCancellationPath | yes | two `*.part` files stayed |
| WriterFailureLeavesNoFileAndNoPartial | could not run on 0.5.4 | it needs the new `writerFactory`; before that a failing writer could not be injected |
| WavFileWriterCloseTwiceAndDisposeAfterClose | no, passed on 0.5.4 | `Close` already returned early on the normal path; the new flag also covers the failure path |
| WavFileWriterTests.RenameFailureReported | changed | 0.5.4 threw `IOException`; now `Close` does not throw, sets `CloseError`, and the test checks that the handle is released |

## Test counts

| Project | Result |
|---------|--------|
| NovaIvr.SipTest.Tests | 168 passed, 0 failed, 0 skipped |
| NovaIvr.EccPro.Tests | 97 passed, 0 failed |
| NovaIvr.Cdr.Tests | 142 passed, 59 skipped, 201 total |
| NovaIvr.Cdr.WebTests | 131 passed, 0 failed |
| NovaIvr.Ivr.Workflow.Tests | 46 passed, 0 failed |
| NovaIvr.Ivr.Data.Tests | 29 skipped (no LocalDB) |

SipTest was 162 in 0.5.4. It is 168 now: +6 new hang-up and writer tests. Three filler tests
(`ExtraSmokeTests`, and the padding facts in `G711DecoderTests` and `AudioPacketQueueTests`) were
removed in this branch; those removals were already in the working tree and are committed here.

20x loop of `NovaIvr.SipTest.Tests`: 20/20 passed, after the port retry above. Before that fix
one of 20 runs failed once (1 test) with the port error; it did not fail again in 33 more runs.

## What was NOT tested

- Real CUCM tests: NOT RUN.
- A rename failure inside a real call was not exercised end to end; only the `WavFileWriter`
  level test covers it.
- The startup warning for stale `*.part` files was not tested through a call. It was checked by
  hand: with one `attempt-1.wav.part` in the recordings folder, the program printed
  `Warning: there are 1 stale recording file(s) (*.part) in the recordings folder.` and wrote the
  same line as a WARNING to the log.

## Package

- Self-contained win-x64, built from commit c44e453 (the report commit only adds this file).
- Path: `C:\NovaPackages\NovaIvr.SipTest-0.5.5-win-x64.zip`
- SHA-256: `66f233efa2af4c9fcabf00edfc03f96bd725bcbaac1d79358599aee6408b0b51`
- Contents: 206 files, the program and its DLLs, `appsettings.json`, `SERVER-README.txt`, `Audio`
  with the four placeholder WAV files, empty `logs` and `Recordings`. No `.pdb`, no log file, no
  recording.
- The exe of the package printed `NOVA IVR SIP test 0.5.5` on start.
