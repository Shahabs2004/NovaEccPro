# Report: IVR step 1b - RTP receive filter, DTMF check and media mode

Branch: `feature/ivr-sip-test`. Pushed to `origin/feature/ivr-sip-test`. Not merged into `main`.
The step 1 work is in the same branch; this file describes step 1b. The SIP stack was not rewritten.

## What changed and why

The real CUCM test showed `RTP received=0` and `key events received=0`, while a capture showed the
audio and the key events arriving at UDP 20000. The cause was the receive filter in `RtpSession`:
it accepted a packet only when its source address equaled the SIP peer (the CUCM node). The phone
sends its audio and its RFC 4733 keys directly, so every real packet was dropped. The loopback tests
passed only because SIP and RTP came from the same address there.

The filter now compares the packet source with the media address that the caller put in its SDP
`c=` line. That address is read again for every packet, so a re-INVITE that moves the media address
takes effect immediately. Audio from any other address is still dropped.

## Files changed

- `NovaIvr.SipTest/RtpSession.cs` - `StartReceiving` takes `(onPacket, onIgnored)`. A packet is accepted only when its source address equals `RemoteEndPoint.Address`; the value is read per packet. `onIgnored` gets the source and the expected address.
- `NovaIvr.SipTest/CallSession.cs` - uses the new filter; counts ignored packets; logs the first rejection once as a warning; logs the negotiated media address and the SIP peer at the start of the call; decodes keys by RTP timestamp; sends G.711 silence in Silence mode; fills the new record fields.
- `NovaIvr.SipTest/ToneAudio.cs` - added `MuLawSilence = 0xFF` and `ALawSilence = 0xD5`. The tone generator is unchanged.
- `NovaIvr.SipTest/CallRecord.cs` - added `CodecPayloadType`, `MediaMode`, `LogKeyValues`, `LocalRtpEndPoint`, `RemoteRtpEndPoint`, `RtpPacketsIgnored`, `KeyDigits` and `AddKeyDigit`. The summary line has the new fields.
- `NovaIvr.SipTest/SipTestSettings.cs` - added `mediaMode` (default `Silence`), `logKeyValues` (default `false`), `SilenceMedia`, and a check that rejects any mode other than `Silence` or `TestTone` with a clear message.
- `NovaIvr.SipTest/appsettings.json` - added `"mediaMode": "Silence"` and `"logKeyValues": true`.
- `NovaIvr.SipTest/Program.cs` - the startup output shows the media mode and whether key values are logged.
- `NovaIvr.SipTest/SipTestServer.cs` - the startup log line shows the media mode and `logKeyValues`.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj` - version 0.2.0 to 0.2.1.
- `NovaIvr.SipTest/README.md`, `NovaIvr.SipTest/SERVER-README.txt` - the two settings, the two media modes, the receive rule, and the new call summary.
- `NovaIvr.SipTest.Tests/TestSipCaller.cs` - SIP address and RTP address can differ (the SDP `c=` line and the RTP socket use the RTP address); one key press now carries one RTP timestamp, with the end bit repeated on request; helpers for raw audio packets, a second RTP socket and a re-INVITE with a new media address.
- `NovaIvr.SipTest.Tests/SipTestServerTests.cs` - 11 new tests (listed below).
- `NovaIvr.SipTest.Tests/SipTestSettingsTests.cs` - 3 new tests and the new default values.

No change to ports, to the SDP content, or to RTCP in this step. `NovaSuite.slnx` and `ci.yml` are untouched.

## Exact setting changes

| Setting | Before | After | Where |
|---|---|---|---|
| `mediaMode` | - | `"Silence"` | `appsettings.json`; code default `"Silence"` |
| `logKeyValues` | - | `true` | `appsettings.json`; code default `false` |
| `version` | `0.2.0` | `0.2.1` | `NovaIvr.SipTest.csproj` |

The other settings and their values did not change: `listenIp 0.0.0.0`, `sipPort 5060`, `transport udp`,
`mediaIp 10.7.7.14`, RTP ports `20000-20100`, `allowedPeers 10.7.7.0/24`, `acceptedNumbers 888`,
`toneFrequency 440`, `toneOnMilliseconds 1000`, `toneOffMilliseconds 1000`, `maxCallSeconds 60`,
`maxConcurrentCalls 30`, `logLevel Information`.

## How each media mode works

- `Silence` (the default): every 20 ms the call sends one G.711 frame of digital silence, 160 bytes,
  filled with `0xFF` for PCMU payload type 0 or `0xD5` for PCMA payload type 8. The RTP sequence
  number and timestamp advance as usual, so the phone sees a normal stream and does not time out.
  No tone is sent.
- `TestTone`: unchanged from step 1. The same `ToneAudio.Generate` 440 Hz on/off pattern is encoded
  with the existing G.711 encoders and sent every 20 ms.
- On hold (a re-INVITE with `a=sendonly` or `a=inactive`) neither mode sends audio; the previous
  behaviour is kept.

## DTMF (RFC 4733)

- A packet is a key only when its payload type equals the telephone-event payload type that CUCM
  offered (normally 101). Audio packets never pass that check.
- One press is several packets with the same RTP timestamp, then a packet with the end bit, which a
  phone may repeat. The decoder now compares the pair (event number, RTP timestamp) with the last
  accepted press. The same pair again is a repeat, not a new digit. A new timestamp is a new press.
  The old code reset on the end bit, so repeated end packets of one press would each have counted.
- Event 0-9 gives `'0'`-`'9'`, 10 gives `'*'`, 11 gives `'#'`. Other events are counted and logged
  but do not add a digit.
- `logKeyValues` false: the log says `received a key event. Total key events so far: N.` and the
  summary shows the count only. True: the log shows the digit and `Digits so far`, and the summary
  shows `digits=`.
- The digits are always collected in the record; the setting only controls what is written out.

## Test-first proof of the address bug

The new test `RtpFromTheAddressInTheSdpIsAcceptedWhenTheSipComesFromAnotherAddress` sends SIP from
`127.0.0.1` and RTP with `c=IN IP4 127.0.0.2`. It needs no new production code to compile. On the old
code it failed (real output):

```
[xUnit.net 00:00:01.12]     NovaIvr.SipTest.Tests.SipTestServerTests.RtpFromTheAddressInTheSdpIsAcceptedWhenTheSipComesFromAnotherAddress [FAIL]
  Failed NovaIvr.SipTest.Tests.SipTestServerTests.RtpFromTheAddressInTheSdpIsAcceptedWhenTheSipComesFromAnotherAddress [856 ms]
  Error Message:
   The program dropped the RTP that came from the address in the SDP.
  Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 856 ms
```

After the fix it passes, and so does the whole test project:

```
Passed!  - Failed:     0, Passed:    45, Skipped:     0, Total:    45, Duration: 13 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

## Tests

`dotnet test NovaIvr.SipTest.Tests/NovaIvr.SipTest.Tests.csproj -c Release`: **45 passed, 0 failed, 0 skipped** (31 from step 1 plus 14 new).

New in SipTestServerTests:
1. `RtpFromTheAddressInTheSdpIsAcceptedWhenTheSipComesFromAnotherAddress` - the failing-then-passing test above. RTP received is greater than 0.
2. `EveryDigitFromZeroToNineStarAndHashDecodesToTheRightCharacter` - `0123456789*#` gives digits `0123456789*#` and 12 key events.
3. `OnePressWithThreeEndPacketsGivesExactlyOneDigit` - 3 packets without the end bit and the end bit repeated 3 times give 1 event and the digit `5`.
4. `TwoPressesOfTheSameDigitGiveTwoDigits` - `77`.
5. `AudioPacketsAreNeverCountedAsDigits` - PCMU audio raises `RTP received` and gives 0 key events and no digits.
6. `RtpFromAnAddressThatWasNotNegotiatedIsIgnoredCountedAndLoggedOnce` - 5 packets from `127.0.0.9` give `RTP received=0`, `RTP ignored=5`, and exactly one warning line naming both addresses.
7. `AReInviteThatChangesTheMediaAddressAcceptsTheNewAddressAndIgnoresTheOld` - 5 packets from the old address and 5 from the new one give `RTP received=5` and `RTP ignored=5`; the summary names the new address.
8. `SilenceModeSendsG711SilenceWithTheRightByteAndNoTone` - more than 10 PCMU packets, all with first byte `0xFF`, exactly one distinct first byte.
9. `TestToneModeStillSendsTheTone` - at least 4 distinct first bytes and not every packet is `0xFF`.
10. `AKeyEventIsCountedOnceAndTheValueIsNotRecorded` - extended: with `logKeyValues` false the summary has no `digits=`.

New in SipTestSettingsTests:
11. `MediaModeSelectsSilenceOrTheTestTone` (4 cases) and `AnUnknownMediaModeIsRejected`.
12. `TheDefaultsAreTheServerValues` and `TheShippedAppSettingsFileHoldsTheServerValues` now check `mediaMode=Silence` and `logKeyValues=true` in the shipped file.

Whole solution: `dotnet build NovaSuite.slnx -c Release` gives **0 errors** (18 warnings, all in projects that were not changed).

## RTCP finding (investigated only, not implemented)

- Our SDP is `m=audio <port> RTP/AVP 0 8 101` with no `a=rtcp:` attribute. RFC 3550 says RTCP then
  uses the next higher port. So our SDP does imply RTCP on RTP port + 1. The phone sending RTCP to
  UDP 20001 is correct behaviour, not a fault.
- Nothing listens on port + 1 today, so Windows answers with ICMP port unreachable. Our RTP socket
  is a separate socket on the even port, so the ICMP does not stop our audio. The phone may log
  RTCP send errors, or may stop sending sender reports. There is no evidence yet that it broke a call.
- Cheapest harmless handling, if you approve it: bind one extra UDP socket per call on RTP port + 1
  and read and discard what arrives. It keeps the RTP ports, the SDP and the RTCP behaviour exactly
  as they are now, and it stops the ICMP replies. About 10 lines in `RtpSession`.
- The other options are worse: `a=rtcp:<port+1>` changes nothing, because that is already implied;
  a separate RTCP port would need a free port outside the range and a new SDP line; "advertising no
  RTCP" is not possible with the `RTP/AVP` profile.

## Package for the server

- Zip: `C:\NovaPackages\NovaIvr.SipTest-0.2.1-win-x64.zip`
- SHA-256: `BAE02FEFBF1C295F1261F4DB8B894D1DE2995AB36D2B3BFB73341DCF6EA8C426`
- Size: 42,563,978 bytes, 204 entries (203 files and the empty `logs/` folder). Self-contained `win-x64`, so nothing must be installed on the server.
- `appsettings.json` inside the zip: the server defaults, `"mediaMode": "Silence"`, `"logKeyValues": true`.
- Checked: no `.pdb`, no log files, no user-profile paths, no settings from this machine.
- The publish folder and the zip are outside the repo and are not committed.

## What I did not test

- The real CUCM call and the real phone. **Real CUCM test: NOT RUN.**
- RTCP handling: nothing was implemented, so nothing was tested.
- 30 calls at the same time under real load.
- Listening on `0.0.0.0` on a second interface. All tests bind loopback addresses (`127.0.0.1` to
  `127.0.0.9`) with free ports and never use 5060.
- The Windows firewall rules and the CUCM trunk configuration.
- Nothing else. The GitHub Actions run for this branch (`48595320139`, the report commit) passed. The step `Test NOVA IVR SIP test` gave `Passed! - Failed: 0, Passed: 45, Skipped: 0`, and every other test step passed too.

## Checklist for your real CUCM test

Dial 888, press `1 2 3 * #`, say a few words, hang up. Then check:

1. Startup line: `Listening for SIP over UDP on 0.0.0.0:5060. Media mode: Silence (G.711 silence, no tone). Key values in the log: True.`
   This proves the mode and the key logging.
2. `[<callid>] negotiated media address from the SDP: <phone ip>:<port> (the SIP peer is <cucm ip>).`
   This proves the program took the media address from the phone's SDP, not from CUCM.
3. `[<callid>] call answered. Media mode Silence: sending G.711 silence.`
   This proves no tone is played. You must hear no beep.
4. `[<callid>] first RTP packet received, <n> bytes, payload type 0.`
   This proves the audio from the phone now passes the filter.
5. `[<callid>] received key '1'. Total key events so far: 1. Digits so far: 1.`
   One line per press, with `123*#` at the end. This proves the RFC 4733 decoding.
6. The call summary: `RTP received=` greater than 0, `RTP ignored=0`, `digits=123*#`, `media mode=Silence`,
   `local RTP=10.7.7.14:20xxx`, `remote RTP=<phone ip>:<port>`, `codec=PCMU (payload type 0)`.
   There must be no `ignored an RTP packet from` warning.
7. Hold and resume still give the hold and resume re-INVITE lines.

If `RTP received` is still 0, the audio is blocked before it reaches the program: send me the log and,
if possible, a capture of UDP 20000-20101. I will not guess a fix before I see it.

Real CUCM test result: **NOT RUN**.
