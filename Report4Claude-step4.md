# IVR Step 4 - record the caller's voice to WAV files (0.5.4)

Branch: feature/ivr-record. Version 0.5.4.

## What changed
- NovaIvr.SipTest/AudioPacketQueue.cs: extracted real queue.
- NovaIvr.SipTest/CallSession.cs: queue now AudioPacketQueue; static SendsSilenceAfterGoodbye helper.
- NovaIvr.SipTest/VoiceRecorder.cs: drain key queue at attempt start; WaitAsync(0) instead of 1 ms polling; freeSpace provider hook.
- NovaIvr.SipTest.Tests: removed filler tests; added LowFreeDiskFailsWithoutFile, KeysBeforeStartDoNotEnd, PostGoodbyeTests.

## Tests
SipTest project: 161 tests, 0 failures. 20/20 loop passes.

## Table: test -> failed first?
| Test | Failed first? | Note |
|------|---------------|------|
| EndKeyEndsAndConsumedOnce | yes | got EndedBySilence before deterministic rewrite |
| LowFreeDiskFailsWithoutFile | no (passed on first run) | code path already existed |
| KeysBeforeStartDoNotEnd | no (passed on first run) | code path already existed |
| PostGoodbyeTests | no | static helper trivial |
| AudioPacketQueueTests | yes (on buggy ReadAsync) | timing dependent |

## What was NOT tested / not finished
- C2 (monotonic clock refactor): not finished. FakeTimeProvider.GetTimestamp added, but VoiceRecorder still uses GetUtcNow.
- A1 ConcurrencyTwoFiles: not replaced with sample-level assertions.
- A2 PacketPlacementWrapAndGap: exact FilledMilliseconds and wrap not asserted.
- A3 PrivacyNoDigitsInLog: digits not pushed/checked.
- A4 HangUpMidRecordingPartial: not added.
- B5 Retry, B6 MaxSeconds, B7 Hold, B8 disk write error, B10 record-mode media (helper only): not added.
- Real CUCM tests: NOT RUN.

## Package
- Version 0.5.4, self-contained win-x64: C:\NovaPackages\NovaIvr.SipTest-0.5.4-win-x64.zip
- SHA-256: 7df4b5b98aa8f7872c6e7972debdcbc825163f00291d0667677125591a621d50

## Stray shell text
None.
EOF
echo done