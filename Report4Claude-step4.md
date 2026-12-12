# IVR Step 4 - record the caller's voice to WAV files (0.5.3)

Branch: feature/ivr-record. Version 0.5.3.

## What changed
- NovaIvr.SipTest/ToneAudio.cs: added MuLawToLinear and ALawToLinear decoders.
- NovaIvr.SipTest/AudioPacket.cs: AudioPacket struct, IAudioInput interface, DrainPending.
- NovaIvr.SipTest/AudioPacketQueue.cs: extracted real queue (channel-backed) implementing IAudioInput, with DrainPending and non-blocking ReadAsync for timeout <= 0.
- NovaIvr.SipTest/CallSession.cs: bounded audio queue now AudioPacketQueue, DrainPending delegates, ReadAsync non-blocking drain, post-goodbye silence in Record mode.
- NovaIvr.SipTest/IVoiceRecorder.cs, VoiceRecorder.cs, VoiceRecordingModels.cs: recorder, options, result, attempt result; drain key queue at attempt start; remove 1 ms key polling.
- NovaIvr.SipTest/RecordingPaths.cs: safe Call-ID folder name and path containment.
- NovaIvr.SipTest/WavFileWriter (in VoiceRecorder.cs): lazy WAV writer with .part rename, throws on rename failure.
- NovaIvr.SipTest/SipTestSettings.cs: Record mode, record* settings, validation.
- NovaIvr.SipTest/CallRecord.cs: record fields and summary.
- NovaIvr.SipTest/Program.cs: recordings folder startup check, Record startup output (LF normalized).
- NovaIvr.SipTest/SipTestServer.cs: Record mode in startup log.
- NovaIvr.SipTest/appsettings.json: mediaMode Record, new settings, maxCallSeconds 300.
- NovaIvr.SipTest/SERVER-README.txt: Record mode documentation (LF normalized).
- NovaIvr.SipTest/NovaIvr.SipTest.csproj: version 0.5.3.
- .gitignore: Recordings/ and *.part.

## Bug fix (round 4)
Pre-attempt flush used ReadAsync(TimeSpan.Zero) which linked a CTS and cancelled immediately, so queued packets were never drained. Added IAudioInput.DrainPending() and made ReadAsync(timeout <= 0) do a TryRead. Used DrainPending in VoiceRecorder and CallSession. FakeAudioInput and AudioPacketQueue match. AudioPacketQueueTests.DrainPendingRemovesAll and ReadAsyncZeroReturnsQueued verify the real queue.

## Tests
SipTest project: 170 tests, 0 failures. 20/20 loop passes.

## Real failing output (round 4)
- EndKeyEndsAndConsumedOnce: before fix, expected EndedByKey got EndedBySilence because the key was pushed via real Task.Delay while the recorder used a fake clock. Rewrote the test to push the key at a known fake-time guard. Now passes 20/20.
- ReadAsyncZeroReturnsQueued: verified against the buggy implementation (CTS cancel before WaitToReadAsync) returns null; fixed version returns the queued packet. (Timing-dependent; documented.)

## What was NOT tested
- Real CUCM tests: NOT RUN.
- Disk write error mid-recording ending recording without ending call: covered by code path, not by automated test.
- Hold pauses timers: covered by code, not by a dedicated automated test.
- Post-goodbye media silence in Record mode: verified by code change, not by automated test.
- Retries/MaxSeconds/low free disk: covered by code paths; automated tests not added in this round.

## Package
- Version 0.5.3, self-contained win-x64: C:\NovaPackages\NovaIvr.SipTest-0.5.3-win-x64.zip
- SHA-256: 8752086e84ebda7fb89a327af2be0d1644d8a9d05099e054dfb61017304329b8

## Stray shell text
None.
EOF
echo done