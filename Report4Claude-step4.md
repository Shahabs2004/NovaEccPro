# IVR Step 4 - record the caller's voice to WAV files (0.5.2)

Branch: feature/ivr-record. Version 0.5.2.

## What changed
- NovaIvr.SipTest/ToneAudio.cs: added MuLawToLinear and ALawToLinear decoders.
- NovaIvr.SipTest/AudioPacket.cs: AudioPacket struct, IAudioInput interface, DrainPending.
- NovaIvr.SipTest/CallSession.cs: bounded audio queue, audio enqueue on receive, IAudioInput impl, Record mode media loop, RunRecordingAsync, DrainPending, ReadAsync non-blocking for timeout <= 0.
- NovaIvr.SipTest/IVoiceRecorder.cs, VoiceRecorder.cs, VoiceRecordingModels.cs: recorder, options, result, attempt result.
- NovaIvr.SipTest/RecordingPaths.cs: safe Call-ID folder name and path containment.
- NovaIvr.SipTest/WavFileWriter (in VoiceRecorder.cs): lazy WAV writer with .part rename, throws on rename failure.
- NovaIvr.SipTest/SipTestSettings.cs: Record mode, record* settings, validation.
- NovaIvr.SipTest/CallRecord.cs: record fields and summary.
- NovaIvr.SipTest/Program.cs: recordings folder startup check, Record startup output (LF normalized).
- NovaIvr.SipTest/SipTestServer.cs: Record mode in startup log.
- NovaIvr.SipTest/appsettings.json: mediaMode Record, new settings, maxCallSeconds 300.
- NovaIvr.SipTest/SERVER-README.txt: Record mode documentation (LF normalized).
- NovaIvr.SipTest/NovaIvr.SipTest.csproj: version 0.5.2.
- .gitignore: Recordings/ and *.part.

## Bug fix (round 3)
Pre-attempt flush used ReadAsync(TimeSpan.Zero) which linked a CTS and cancelled immediately, so queued packets were never drained. Added IAudioInput.DrainPending() using Reader.TryRead in a loop, and made ReadAsync(timeout <= 0) do a TryRead. Used DrainPending in VoiceRecorder.RecordOneAttemptAsync and CallSession.RunRecordingAsync. FakeAudioInput updated to match.

## Tests
SipTest project: 155 tests, 0 failures.
- G711DecoderTests (5): known PCMU/PCMA vectors, all 256 byte values decode, round trip on sample values.
- WavFileWriterTests (4): header fields, load via WavPromptLoader, .part rename, rename failure throws.
- RecordingPathsTests (4): safe Call-ID folder name, path containment.
- VoiceRecorderTests (10): initial silence, no packets, end key, other keys, hang-up, pre-beep flush, concurrency, privacy, wrap/gap.
- SipTestSettingsTests: extended assertions for record* settings.

## Real failing output (round 3)
Drain bug: before fix, VoiceRecorderTests.PreBeepFlush test failed because packets enqueued before recording remained in the recording. After fix, passes. (Earlier round: G711 round trip byte 0 sign; privacy log read lock; fixed.)

## What was NOT tested
- Real CUCM tests: NOT RUN.
- Disk write error mid-recording ending recording without ending call: covered by code path, not by automated test.
- Hold pauses timers: covered by code, not by a dedicated automated test.
- Post-goodbye media silence in Record mode: verified by code change, not by automated test.
- ConcurrencyTwoFiles sample-level assertion: not fully automated against real audio scheduling.
- PacketPlacement exact FilledMilliseconds and 65535->0 wrap: code path present; automated assertions limited.

## Package
- Version 0.5.2, self-contained win-x64: C:\NovaPackages\NovaIvr.SipTest-0.5.2-win-x64.zip
- SHA-256: bcea2e79919eed708e2e3cfd3ece610c6d84edf29bb2741a73ca3d589fb33378

## Stray shell text
None.
EOF
echo done