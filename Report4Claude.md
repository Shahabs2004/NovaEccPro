# IVR step 2: play audio prompts (WAV files) to the caller

Branch: `feature/ivr-prompts`, from `main` at `da44f9e` (steps 1, 1b and 1c merged).
Version 0.3.1: 0.3.0 plus the review fixes in section 11.

**This file is for the merge request only. Delete it before the merge into `main`.**

## 1. What changed

| File | Change |
|---|---|
| `NovaIvr.SipTest/PromptAudio.cs` | New. `PromptAudio`, `PromptAudioException` and `WavPromptLoader`: reads RIFF/WAVE, checks it, converts to 8 kHz mono 16-bit. |
| `NovaIvr.SipTest/PromptLibrary.cs` | New. The audio folder: safe file names, load with a cache on last-write time and length, `Scan()` for the startup list. |
| `NovaIvr.SipTest/IPromptPlayer.cs` | New. `PromptOutcome`, `PromptPlaybackResult`, `IPromptMediaSink`, `IPromptPlayer`. |
| `NovaIvr.SipTest/PromptPlayer.cs` | New. `FramePacer` (Stopwatch clock) and `PromptPlayer`: 160 samples every 20 ms, marker bit, key interrupt, pause on hold, cancel on call end. |
| `NovaIvr.SipTest/SampleAudio.cs` | New. The four placeholder prompts (3 s, 1 to 4 beeps) and `EnsureFiles`, which never overwrites. |
| `NovaIvr.SipTest/CallSession.cs` | Media mode Prompt: plays `demoPrompt` once after the ACK, then silence. Implements `IPromptMediaSink`, sets the RTP marker bit, passes keys to the player, pauses the player on hold. |
| `NovaIvr.SipTest/CallRecord.cs` | Prompt file, outcome, reason, frames sent, max and average timing error, in the call summary. |
| `NovaIvr.SipTest/SipTestSettings.cs` | New settings `audioFolder`, `demoPrompt`, `maxPromptSeconds`; `mediaMode` accepts `Prompt`; `PromptMedia`; validation of the new values. |
| `NovaIvr.SipTest/SipTestServer.cs` | Owns one `PromptLibrary`, passes it to every call, logs the audio folder and the prompt list at startup. |
| `NovaIvr.SipTest/Program.cs` | `--make-sample-audio`, and the startup output shows the audio folder, the demo prompt and every prompt file (invalid ones with the reason). |
| `NovaIvr.SipTest/appsettings.json` | Server defaults with `mediaMode Prompt`, `demoPrompt greeting.wav`, `audioFolder Audio`, `maxPromptSeconds 120`. |
| `NovaIvr.SipTest/NovaIvr.SipTest.csproj` | Version 0.3.0. |
| `NovaIvr.SipTest/README.md` | Prompt mode, the loader and its filter, the player rules, the new settings, the sample audio command. |
| `NovaIvr.SipTest/SERVER-README.txt` | Unzip to `C:\NovaIvrSip`, the Audio folder, own recordings, the startup list, the prompt log lines. |
| `NovaIvr.SipTest.Tests/TestWav.cs` | New. Builds WAV files for the tests, including broken ones, and a temporary audio folder. |
| `NovaIvr.SipTest.Tests/PromptAudioTests.cs` | New. 16 loader and G.711 tests. |
| `NovaIvr.SipTest.Tests/PromptLibraryTests.cs` | New. 7 library tests. |
| `NovaIvr.SipTest.Tests/PromptPlayerTests.cs` | New. 7 player tests with a fake call. |
| `NovaIvr.SipTest.Tests/PromptModeTests.cs` | New. 10 loopback call tests for media mode Prompt. |
| `NovaIvr.SipTest.Tests/TestSipCaller.cs` | Records every received RTP packet: payload type, sequence, timestamp, marker, payload length, first payload byte. |
| `NovaIvr.SipTest.Tests/SipTestSettingsTests.cs` | 7 more cases: Prompt is its own mode, a demo prompt with a path is refused, an empty audio folder is refused, the shipped file holds the new values. |

No change to the SDP content, the RTP/RTCP port range, the CUCM side, `NovaEccPro/`, `NovaCdr/`, `NovaCdr.Core/` or their tests. All changes are in `NovaIvr.SipTest` and `NovaIvr.SipTest.Tests`.

## 2. Settings

| Setting | Default in code | Value in the package | Meaning |
|---|---|---|---|
| `mediaMode` | `Silence` | `Prompt` | `Silence`, `TestTone` or `Prompt`. |
| `audioFolder` | `Audio` | `Audio` | Folder with the WAV prompts. A relative name is taken from the program folder. |
| `demoPrompt` | `greeting.wav` | `greeting.wav` | The file that mode `Prompt` plays. File name only. |
| `maxPromptSeconds` | `120` | `120` | A longer prompt is refused with a clear message. |

Code default stays `Silence` so the earlier steps keep their behaviour; the shipped `appsettings.json` sets `Prompt`, as this step asks.

## 3. How the loader converts audio, and how I checked it

1. **Read**: `RIFF` + `WAVE`, then walk the chunks. `fmt ` gives format, channels, rate and bits. Unknown chunks (`LIST`, `fact`, ...) are skipped, and the odd-size padding byte is honoured. `WAVE_FORMAT_EXTENSIBLE` is accepted only when its 16-byte sub-format GUID is PCM; the format tag is then treated as 1.
2. **Refuse**: non-PCM format, 24 or 32 bit, no `fmt`, no `data`, an empty data chunk, a data chunk bigger than the file, a chunk with a negative size, a file shorter than a header. Each message says what is wrong and what to do. A refusal never ends a call: the reason is logged with the Call-ID and the call plays silence.
3. **Length check**: `frames / sampleRate` against `maxPromptSeconds`, checked before any conversion work.
4. **Mix down**: stereo is the average of left and right. 8-bit PCM is unsigned, so `(byte - 128) << 8` moves it to 16-bit signed.
5. **Anti-alias**: when the file rate is above 8 kHz, a 63-tap Hamming-windowed sinc low-pass filter at 3.4 kHz runs at the file's own rate. 3.4 kHz is below the 4 kHz Nyquist of 8 kHz, so no tone above 4 kHz can fold back into the voice band.
6. **Resample**: linear interpolation from the file rate to 8 kHz. An 8 kHz file is not filtered and not interpolated at all, so it is unchanged.
7. **Memory**: the whole converted file is a `short[]` held by the `PromptAudio` object. A call never reads the file again, so replacing or deleting it during a call cannot disturb that call. The cache key is the file name plus last-write time and length.

How I checked it:
- `An8kMono16BitFileIsNotChanged` compares the samples one by one.
- `AnAntiAliasFilterRemovesAToneAboveTheTargetNyquist` writes a 7 kHz tone into a 16 kHz file. Without the filter, decimation would fold it to 1 kHz at full amplitude. The test requires the output peak to stay below one eighth of the input amplitude, and it passes.
- `TwoOppositeChannelsBecomeSilenceWhenMixedDown` uses left = +signal and right = -signal: the average must be near zero.
- `A16kStereoFileBecomes8kMonoWithTheRightDuration` checks 1.0 s in gives 8000 samples and the peak stays in 5000..8400 for an input of 8000.
- Every refusal has its own test with a message check.

## 4. The player

- One RTP stream per call. During a prompt the player sends the frames; the media loop waits for it and then continues with silence. Sequence numbers and timestamps come from the same counters, so there is no gap and no jump after the prompt.
- 160 samples per frame, one frame every 20 ms, on a `FramePacer` that holds an absolute due time against a `Stopwatch`. `Task.Delay` errors do not accumulate.
- Marker bit on the first frame of the prompt only.
- The last frame of a file whose sample count is not a multiple of 160 is padded with zeros to 160 samples, so every frame is 20 ms.
- `interruptOnKey` true: the flag is checked before every frame, so a key stops the playback within one frame (20 ms), which is inside the two-frame limit. `interruptOnKey false`: keys are counted and logged by the call and do not touch the player.
- Cancellation (BYE, CANCEL, `maxCallSeconds`, stop) ends the playback at once with `CallEnded`.
- Hold (`a=sendonly` or `inactive`) sets `IsPaused`: no frame is sent, the position stays, and the pacer is reset so the pause is not sent as a burst on resume.
- The player needs only `IPromptMediaSink` (`PayloadType`, `SendPromptFrame`), so it has no SIP dependency and the tests drive it with a fake call.

## 5. Tests

Command: `dotnet test NovaIvr.SipTest.Tests/NovaIvr.SipTest.Tests.csproj -c Release`

**NovaIvr.SipTest.Tests: 101 passed, 0 failed, 0 skipped** (50 from steps 1, 1b and 1c, 51 new).

New tests:

Review round 1 (4): `AnUnknownChunkWithAHugeSizeIsRejectedWithAClearMessage`, `EveryTruncationAndMutationGivesAPromptOrAClearError`, `ADemoFileWithABrokenChunkDoesNotEndTheCall`, `AnInviteThatStartsOnHoldPlaysNoPromptUntilResume`. See section 11.

Loader and encoding (16): `An8kMono16BitFileIsNotChanged`, `A16kStereoFileBecomes8kMonoWithTheRightDuration`, `TwoOppositeChannelsBecomeSilenceWhenMixedDown`, `An8BitFileIsConvertedTo16Bit`, `ExtraChunksAreSkipped`, `WaveFormatExtensibleWithThePcmSubFormatIsAccepted`, `ANonPcmFileIsRejected`, `A24BitFileIsRejected`, `AnEmptyDataChunkIsRejected`, `ATruncatedFileIsRejected`, `ACorruptHeaderIsRejected`, `ADataChunkLargerThanTheFileIsRejected`, `AFileLongerThanMaxPromptSecondsIsRejected`, `AnAntiAliasFilterRemovesAToneAboveTheTargetNyquist`, `KnownSampleVectorsGiveTheExpectedPcmuBytes`, `KnownSampleVectorsGiveTheExpectedPcmaBytes`.

The G.711 vectors: 0 gives 0xFF (mu-law) and 0xD5 (A-law); 32767 gives 0x80 and 0xAA; -32768 gives 0x00 and 0x2A. `APcmaCallReceivesThePromptAsALaw` proves the real path: a PCMA-only offer gets payload type 8 and 0xD5 silence frames, so the A-law encoder ran.

Library (7): `APathIsRejectedAsAPromptName` (`../`, `..\`, `C:\`, `/`, `Audio\`, `..`, empty, `?`), `AValidFileIsCachedAndAChangedFileIsReadAgain`, `AMissingFileGivesAClearMessage`, `AMissingFolderGivesAClearMessage`, `AHugeNameIsRejectedBeforeTheDiskIsTouched`, `ScanListsValidFilesAndFlagsInvalidOnes`, `ARelativeFolderIsTakenFromTheProgramFolder`.

Player (7, fake call): `ATwoSecondPromptSendsAbout100FramesWithoutGaps`, `AKeyStopsThePlaybackWithinTwoFramesWhenInterruptOnKeyIsTrue`, `AKeyDoesNotStopThePlaybackWhenInterruptOnKeyIsFalse`, `CancellationDuringThePlaybackEndsItAsCallEnded`, `APauseSendsNoFramesAndResumeContinuesFromTheSamePosition`, `AMissingFileFailsWithTheReason`, `TwoPlayersPlayDifferentFilesWithoutMixingThem`.

Mode, loopback calls (10): `PromptModePlaysTheDemoPromptOnceAndThenSendsSilence`, `AMissingDemoPromptLogsAnErrorAndTheCallContinuesWithSilence`, `AnInvalidDemoPromptLogsAnErrorAndTheCallContinuesWithSilence`, `AKeyDuringTheDemoPromptDoesNotStopItBecauseInterruptOnKeyIsFalse`, `TheCallerHangsUpDuringThePromptAndTheCallEndsCleanly`, `AHoldReInvitePausesThePromptAndResumeContinuesIt`, `AFileDeletedDuringThePlaybackDoesNotDisturbTheCall`, `AFileReplacedDuringThePlaybackDoesNotDisturbTheCall`, `APcmaCallReceivesThePromptAsALaw`, `SilenceModeSendsNoPrompt`.

Settings (7 cases): `PromptModeIsItsOwnMediaMode`, `ADemoPromptWithAPathIsRejected`, `AnEmptyAudioFolderIsRejected`, and 2 more cases in `MediaModeSelectsSilenceOrTheTestTone`.

Whole solution, `NOVACDR_TEST_SQL` set to LocalDB `NovaCdrTest`, nothing skipped:

| Project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| NovaEccPro.Tests | 97 | 0 | 0 | 97 |
| NovaCdr.Tests | 201 | 0 | 0 | 201 |
| NovaCdr.WebTests | 131 | 0 | 0 | 131 |
| NovaIvr.SipTest.Tests | 101 | 0 | 0 | 101 |
| NovaIvr.Workflow.Tests | 46 | 0 | 0 | 46 |
| NovaIvr.Data.Tests | 29 | 0 | 0 | 29 |

`dotnet build NovaSuite.slnx -c Release`: Build succeeded, **0 errors**, 18 warnings, all in projects this branch does not touch (no warning in `NovaIvr.SipTest`).

## 6. Failing-then-passing proof

First: the tests, against API stubs that throw `NotImplementedException`.

```
Failed!  - Failed:    36, Passed:    54, Skipped:     0, Total:    90, Duration: 16 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

Among the 36: `PromptPlayerTests.ATwoSecondPromptSendsAbout100FramesWithoutGaps`,
`PromptModeTests.PromptModePlaysTheDemoPromptOnceAndThenSendsSilence`,
`PromptAudioTests.AnAntiAliasFilterRemovesAToneAboveTheTargetNyquist`,
`PromptAudioTests.ACorruptHeaderIsRejected`,
`PromptLibraryTests.AValidFileIsCachedAndAChangedFileIsReadAgain`, and the rest of the new tests.
The 54 that passed were the step 1 to 1c tests and the settings name check.

Then, after the implementation:

```
Passed!  - Failed:     0, Passed:    97, Skipped:     0, Total:    97, Duration: 14 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

Three test failures in the first implementation run were defects in my own tests, not in the program, and I fixed the tests, not the assertions' strength:

- The 1 kHz test tone starts every 160-sample frame at phase zero, so every first payload byte was 0xFF. The tests now use 440 Hz.
- Two tests read the log file but created the server with log level `None`, so the file was empty.
- Two tests hung up before the 1.5 s or 2 s prompt had finished, so the outcome was `CallEnded` instead of `Completed`. They now wait for the frames after the prompt.

## 7. Timing figures

From `PromptPlayerTests.ATwoSecondPromptSendsAbout100FramesWithoutGaps`, measured on this machine with the test output:

```
frames=100, elapsed=2010 ms, max timing error=14.7 ms, average timing error=6.9 ms
```

A 2 s file gave exactly 100 frames, and the run took 2010 ms. The pacer sends on the due time of each frame, so the error stays at the level of the Windows timer resolution (about 15.6 ms) and does not grow with the length of the prompt.

The real call adds one figure to the log: `prompt end ... max timing error <n> ms`, so the real CUCM run reports its own number.

## 8. Package

- Path: `C:\NovaPackages\NovaIvr.SipTest-0.3.1-win-x64.zip`
- Size: 42,581,532 bytes, 207 entries.
- SHA-256: `18A2FA92B109EF5949D62AB0D6BF91DEA2975B6C69C8C1D866BC44706884DE05`
- The packaged exe prints `NOVA IVR SIP test 0.3.1`.
- Contents: the self-contained program, `appsettings.json` (checked from inside the zip: `mediaMode Prompt`, `audioFolder Audio`, `demoPrompt greeting.wav`, `maxPromptSeconds 120`, `logKeyValues true`), `Audio\` with the four 3.0 s placeholders, an empty `logs\` entry, `SERVER-README.txt`.
- No `.pdb` (0 entries), no log file, nothing from the user profile.

## 9. NOT tested

- **The real CUCM call: NOT RUN.** All results above are loopback tests with a SIPSorcery caller on this machine. They say nothing about CUCM.
- Long prompts under load (for example 120 s each on 30 calls at once).
- 30 simultaneous calls. The loopback tests use 1 or 2 calls.
- The behaviour of the real phone's jitter buffer and loudness with real Persian recordings; only a generated tone was played.

## 11. Review round 1: one bug and two small fixes

### 11.1 The bug: an exception type that ended a call

`WavPromptLoader.Load` walked chunks with `int` arithmetic. A chunk size near `int.MaxValue`
(for example `0x7FFFFFF0`) made `body + size` overflow to a negative `position`, and the next
`Encoding.ASCII.GetString` threw `ArgumentOutOfRangeException`. `PlayDemoPromptAsync` catches only
`PromptAudioException`, so the exception reached `RunAsync`, which ended an answered call with no BYE.

Fix, in three parts:

1. Every chunk offset and chunk end is a `long` now (fmt, data, unknown chunks). A huge size cannot wrap.
2. A chunk that runs past the end of the file stops the scan. The checks after the scan then report what is missing
   (no `fmt`, no `data`) as a `PromptAudioException`. A `data` chunk that is larger than the file is still rejected
   with its own message, as before.
3. `PromptLibrary.Load` wraps any non-`PromptAudioException` from reading or loading into a `PromptAudioException`
   with a clear message. `PlayDemoPromptAsync` also catches any other exception and logs it, and the media loop guards
   the whole prompt with a `try`, so a prompt can never end a call.

Tests (written first):

- `AnUnknownChunkWithAHugeSizeIsRejectedWithAClearMessage`: an unknown chunk of size `0x7FFFFFF0` gives
  `PromptAudioException`. The test uses `Assert.Throws<PromptAudioException>`, which fails on any other exception type.
- `EveryTruncationAndMutationGivesAPromptOrAClearError`: a valid WAV is truncated at every length from 0 to the full file,
  and 2000 copies are mutated (1 to 4 changed bytes each, fixed seed `20261212`). Every result must be a loaded prompt
  or a `PromptAudioException`; any other exception fails the test with its type and message.
- `ADemoFileWithABrokenChunkDoesNotEndTheCall`: a real loopback call whose demo file has the huge unknown chunk stays up,
  sends silence, logs the error, returns `prompt outcome Failed`, and answers the caller's BYE. Before the fix this call
  disappeared without a BYE.

Failing run before the fix (3 failed, 1 passed):

```
  Failed NovaIvr.SipTest.Tests.PromptAudioTests.AnUnknownChunkWithAHugeSizeIsRejectedWithAClearMessage [9 ms]
  Error Message:
   Assert.Throws() Failure: Exception type was not an exact match
Actual:   typeof(System.ArgumentOutOfRangeException)
---- System.ArgumentOutOfRangeException : Non-negative number required. (Parameter 'byteIndex')
  Failed NovaIvr.SipTest.Tests.PromptModeTests.ADemoFileWithABrokenChunkDoesNotEndTheCall [10 s]
  Failed NovaIvr.SipTest.Tests.PromptModeTests.AnInviteThatStartsOnHoldPlaysNoPromptUntilResume [525 ms]
Failed!  - Failed:     3, Passed:     1, Skipped:     0, Total:     4, Duration: 10 s
```

After the fix: `Passed! - Failed: 0, Passed: 101, Skipped: 0, Total: 101`.

### 11.2 A call that starts on hold

`ApplyOffer` set `_held` for `a=sendonly` or `a=inactive` but did not pause the player, so the prompt
played into the held call. It now sets `_player.IsPaused = _held`, so the prompt starts only when a resume
re-INVITE arrives. `AnInviteThatStartsOnHoldPlaysNoPromptUntilResume` sends `a=sendonly`, waits 500 ms and
requires zero RTP packets, then sends `a=sendrecv` and requires the prompt with its marker bit and a
`Completed` outcome.

### 11.3 Version and package

Version 0.3.1. Package and SHA-256 are in section 8.

## 12. Data check

`git ls-files | grep -i -E "contacts|screenshot|\.csv|\.wav"` shows no prompt file from this branch and no data I added:

```
NovaEccPro/Data/ContactsCsv.cs
NovaEccPro/wwwroot/sample-contacts.csv
screenshot-requests.png
```

All three come from the initial commit on `main`; `NovaIvr.SipTest` has no tracked `.wav` (the placeholders are made by
`--make-sample-audio` in the publish folder).

**One thing to note for you, not changed by this step:** `NovaEccPro/wwwroot/sample-contacts.csv` (on `main` since the
initial commit) starts with `9121234567,Shahab Sadeghi`, which looks like a real number and name. It is outside this step
and outside `NovaIvr.SipTest`, so I did not touch it. Tell me if you want a separate task for it.

## 13. Checklist for the real CUCM test (NOT RUN)

Dial 888 from extension 400.

1. The greeting is heard once, clean, with no clicks. Proof: the log shows
   `prompt start: 'greeting.wav', 3.0 s, codec PCMU, 24000 samples at 8 kHz mono 16-bit.`
   and then `prompt end: 'greeting.wav', outcome Completed, frames sent 150, ...`.
2. After the greeting there is silence, and the call stays up.
3. A key pressed during the greeting does not stop it. Proof: the outcome stays `Completed` and the log shows the key line (`received key '1'`).
4. The call summary shows `prompt=greeting.wav (outcome Completed, frames sent 150, ...)`, `RTP received=` greater than 0 and `RTP ignored=0`.
5. Replace `Audio\greeting.wav` with the Persian recording (any sample rate), restart the program, and call again. Proof: the startup list shows `greeting.wav: <n> s` where `<n>` is the new length, and the log shows the new length in `prompt start`.
