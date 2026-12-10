# Report: IVR step 1 - SIP test program

Branch: `feature/ivr-sip-test`. Pushed to `origin/feature/ivr-sip-test`. Not merged into `main`.

The branch already existed from the first version of step 1 and that version is in `main`.
I did not delete it or force-push. I fast-forwarded the local branch to `origin/main`, then added the new work as new commits.

## What this is

A small console program that proves CUCM can call the IVR server. It answers OPTIONS and INVITE
over SIP/UDP, plays a tone made in code, counts key events, and ends the call on BYE or after
`maxCallSeconds`. It never places a call and never transfers. There is no workflow engine here.

## Files

- `NovaIvr.SipTest/Program.cs` - startup output (version, settings, log file), non-zero exit when the port cannot be bound.
- `NovaIvr.SipTest/SipTestServer.cs` - the SIP endpoint: OPTIONS 200, peer check 403, number check 404, limit 486, several calls at the same time, BYE/CANCEL/re-INVITE routing by Call-ID.
- `NovaIvr.SipTest/CallSession.cs` - one call: 100 Trying, 200 OK with SDP, 488 when no G.711, ACK wait, tone playback, key count, hang-up reasons.
- `NovaIvr.SipTest/SipTestSettings.cs` - the settings, the server defaults, subnet (CIDR) peer matching, settings checks with clear messages.
- `NovaIvr.SipTest/appsettings.json` - the server defaults, read from next to the program.
- `NovaIvr.SipTest/SipLog.cs` - console plus one log file per day in `logs`, 14 days kept, configurable level.
- `NovaIvr.SipTest/ToneAudio.cs` - the 440 Hz tone and silence pattern, and the G.711 mu-law/A-law encoders.
- `NovaIvr.SipTest/SdpHelper.cs` - reads the offer, writes our SDP with the offered G.711 codecs and the offered telephone-event payload type.
- `NovaIvr.SipTest/RtpSession.cs` - one UDP socket per call for RTP.
- `NovaIvr.SipTest/CallRecord.cs` - what the call did, as a summary line in the log.
- `NovaIvr.SipTest/IIvrSipEndpoint.cs` - the interface in front of the SIP part, so later steps can use a fake call.
- `NovaIvr.SipTest/SERVER-README.txt` - one page for the server: unzip, check the port, start, stop, where the logs are.
- `NovaIvr.SipTest/README.md` - how to run it locally and the real-test checklist.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj` - version 0.2.0, SIPSorcery, copies `appsettings.json` and `SERVER-README.txt` to the output.
- `NovaIvr.SipTest.Tests/SipTestServerTests.cs` - the loopback tests.
- `NovaIvr.SipTest.Tests/SipTestSettingsTests.cs` - settings, defaults, subnet matching, log file tests.
- `NovaIvr.SipTest.Tests/TestSipCaller.cs` - the SIPSorcery caller used by the tests.
- Removed: `PromptAudio.cs` (replaced by `ToneAudio.cs`), `SipTraceLogger.cs` (replaced by `SipLog.cs`), `sip-test.sample.json` (replaced by `appsettings.json`).

`NovaIvr.SipTest` and `NovaIvr.SipTest.Tests` and their `ci.yml` step were already in the solution and CI. I did not change `NovaSuite.slnx` or `ci.yml`.

## SIPSorcery

Version 10.0.21, the newest stable 10.x on NuGet at the time of this step (checked on 2026-12-10).
Licence note: SIPSorcery has an extra use restriction. This step is a test only. Review the licence before any production use.

## Settings and defaults

| Setting | Default |
|---|---|
| `listenIp` | `0.0.0.0` |
| `sipPort` | `5060` |
| `transport` | `udp` |
| `mediaIp` | `10.7.7.14` |
| `rtpPortStart`, `rtpPortEnd` | `20000`, `20100` |
| `allowedPeers` | `10.7.7.0/24` |
| `acceptedNumbers` | `888` (others get 404) |
| `toneFrequency` | `440` |
| `toneOnMilliseconds`, `toneOffMilliseconds` | `1000`, `1000` |
| `maxCallSeconds` | `60` |
| `maxConcurrentCalls` | `30` |
| `logLevel` | `Information` |

An address or a subnet works in `allowedPeers`. The tests override the settings in code; the published defaults are not edited.

## Tests

`dotnet test NovaIvr.SipTest.Tests -c Release`: **31 passed, 0 failed, 0 skipped**.

SipTestServerTests:
1. `OptionsFromAnAllowedPeerGets200`
2. `InviteIsAnsweredWithValidSdpAudioArrivesAndTheCallEndsOnBye`
3. `PcmaOnlyOfferIsAnsweredWithPcmaAndAudioArrivesWithPayloadType8`
4. `InviteWithoutSdpIsAnsweredWithAnOfferAndTheCallCompletes`
5. `CancelAfterTheInviteEndsTheCallCleanly`
6. `APeerThatIsNotInAllowedPeersGets403`
7. `ASubnetInAllowedPeersLetsTheCallIn`
8. `AWrongNumberGets404`
9. `AnOfferWithoutG711Gets488`
10. `ACallAboveTheConcurrentLimitGets486`
11. `TwoSimultaneousCallsStayIsolated`
12. `AHoldReInviteIsAnsweredAndTheResumeReInviteKeepsTheAudioGoing`
13. `AKeyEventIsCountedOnceAndTheValueIsNotRecorded`
14. `AMalformedMessageDoesNotCrashTheProgram`
15. `TheCallEndsAfterMaxCallSeconds`
16. `ACallerHangUpIsFollowedByASecondCall`
17. `APortThatIsAlreadyInUseGivesAClearError`
18. `TheProgramExitsWithANonZeroCodeWhenThePortIsInUse`

SipTestSettingsTests:
19. `TheDefaultsAreTheServerValues`
20. `TheShippedAppSettingsFileHoldsTheServerValues`
21-27. `AllowedPeersAcceptsAddressesAndSubnets` (7 cases)
28. `ABadSettingGivesAClearMessage`
29. `AnEmptyAllowedPeersListStopsTheProgram`
30. `TheLogIsOneFilePerDayAndOldFilesAreRemoved`
31. `TheLogLevelHidesLowerLevels`

Whole solution, with `NOVACDR_TEST_SQL` set: **535 passed, 0 failed, 0 skipped**
(NovaIvr.SipTest 31, NovaIvr.Workflow 46, NovaEccPro 97, NovaCdr 201, NovaCdr web 131, NovaIvr.Data 29).
One NovaCdr.WebTests test failed once during a full run and passed when that project ran again. Two later full runs were green.

CI on GitHub: run 48488031825 for `feature/ivr-sip-test` (commit `800b88a`) passed. The step `Test NOVA IVR SIP test` succeeded.

## Package for the server

- Zip: `C:\NovaPackages\NovaIvr.SipTest-0.2.0-win-x64.zip`
- SHA-256: `85CA93CCACD3BFCF0EF4D15587A406972A1088BBF2B8C70B4663BB2C3AB81ECC`
- Size: 42,561,659 bytes, 204 entries. Self-contained `win-x64`, so nothing must be installed on the server.
- Contains: `NovaIvr.SipTest.exe`, the runtime files, `appsettings.json` with the server defaults, `SERVER-README.txt`, and an empty `logs/` folder.
- Checked: no `.pdb`, no local log files, no user-profile paths, no settings from this machine.
- The publish folder and the zip are outside the repo and are not committed.

## What I did not test

- The real CUCM call. CUCM is not reachable from this machine. **Real CUCM tests: NOT RUN.**
- A CANCEL that arrives strictly before the 200 OK. The test sends the INVITE and the CANCEL back to back and checks that the call ends. Which one the server reads first depends on timing.
- 30 calls at the same time under real load. The tests use a limit of 1 and 2.
- Listening on `0.0.0.0` on a second interface. All tests bind `127.0.0.1` with free ports and never use 5060.
- The Windows firewall rules and the CUCM trunk configuration.
- Nothing else. The GitHub Actions run for this branch (`48488031825`, commit `800b88a`) passed: the step `Test NOVA IVR SIP test` succeeded, and so did every other step.

## Checklist for your real CUCM test

1. Copy `C:\NovaPackages\NovaIvr.SipTest-0.2.0-win-x64.zip` to 10.7.7.14, check the SHA-256 above, unzip to `C:\NovaIvrSipTest`, and run `NovaIvr.SipTest.exe` in an administrator PowerShell.
   The startup output must show `listen: 0.0.0.0:5060 (UDP)`, `media address in SDP: 10.7.7.14`, and `Listening for SIP over UDP on 0.0.0.0:5060.`
2. `Device > Trunk`: NOVA-IVR-Trunk shows **In Service** within about one minute.
   Proof in the log: `<- OPTIONS from 10.7.7.10. Sent 200 OK.`
3. Dial 888. Expected lines, each with the Call-ID of that call:
   - `[<callid>] INVITE from <caller> to 888. Peer 10.7.7.10. INVITE had SDP: True.`
   - `[<callid>] -> 100 Trying`
   - `[<callid>] -> 200 OK. Codec PCMU, telephone-event offered: True.`
   - `[<callid>] <- ACK`
   - `[<callid>] call answered. Playing the test tone.`
   - `[<callid>] first RTP packet received, <n> bytes, payload type 0.`
4. You hear 1 second of tone, 1 second of silence, repeated. Press a few keys.
   Expected: one line per press, `[<callid>] received a key event. Total key events so far: N.`
   The key value is not logged.
5. Hang up. Expected: `[<callid>] hanging up: the caller hung up`, then `call ended: the caller hung up`,
   then a `Call summary` line with `RTP sent`, `RTP received` and `ended because: the caller hung up`.
   After 60 seconds instead, the reason is `maxCallSeconds`.
6. Hold and resume from the phone. Expected: `re-INVITE: hold ...` and `re-INVITE: resume ...`.
7. A second caller gets `486`: `rejected: N calls are active and the limit is 30. Sent 486 Busy Here.`
8. A call to a number that is not 888 gets `404`. A call from outside 10.7.7.0/24 gets `403`.
9. If something fails, send me the log file `C:\NovaIvrSipTest\logs\nova-ivr-siptest-<date>.log`, and if the SIP messages are in question, a capture with the filter `udp.port==5060` or `rtp`. I will not guess a fix before I see it.

Real CUCM test result: **NOT RUN**.
