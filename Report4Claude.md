# Report: IVR step 1c - RTCP socket and a sturdier RTP receive loop

Branch: `feature/ivr-sip-test`. Pushed to `origin/feature/ivr-sip-test`. Not merged into `main`.
Steps 1 and 1b are in the same branch and are unchanged by this step, except where this report says so.
The SIP stack, the SDP content and the RTP port range were not changed.

## What changed and why

### RTCP on RTP port + 1

Our SDP has `m=audio <port> RTP/AVP` and no `a=rtcp:` line. By RFC 3550 the other side then sends
RTCP to the next higher port. Nothing listened there before, so Windows answered each RTCP packet
with ICMP port unreachable. The RTP socket was not harmed, but the phone's control traffic had no
receiver.

Now each call opens one more UDP socket on RTP port + 1, bound to the same listen address. It reads
the packet and discards it. It does not parse the packet and never replies. It is closed with the
call, and the number of discarded packets is counted.

To make that safe, calls now use port pairs only: an even RTP port and the next odd port for RTCP.
`BindRtp` walks the range in steps of two. If the RTP port or the RTCP port cannot be bound, it
releases the RTP socket and tries the next pair. When no pair is free, the call ends as before with
a clear "no free UDP port pair" error and the caller gets `500 Internal Server Error`.

With the shipped range 20000-20100 the pairs are 20000/20001 up to 20098/20099. 20100 alone is not
used, because its RTCP port 20101 is outside the range. `SipTestSettings.Validate` now counts pairs
instead of single ports, so a range always holds enough pairs for `maxConcurrentCalls`.

### RTP receive loop

- `SocketError.ConnectionReset` (on Windows: an ICMP port unreachable for an earlier send) no longer
  ends the loop. It is counted as `RTP socket resets`, the first one per call is logged as a warning,
  and reading continues.
- Any other `SocketException` still ends the loop. It is logged as an error with the call id.
- On Windows the socket option `SIO_UDP_CONNRESET` is set on the RTP and the RTCP socket, so the
  reset is not reported at all. Checked on this machine (Windows 10.0.26300): the ioctl call
  succeeds. The counter and the warning are the fallback for platforms without
  that option, and for a socket where the option fails.
- The RTCP loop also ignores a reset and reports any other socket error once, without touching RTP.

## Files changed

- `NovaIvr.SipTest/RtcpSession.cs` - new. One UDP socket that reads and discards RTCP, counts the packets, ignores a reset, reports other errors.
- `NovaIvr.SipTest/UdpSocketTuning.cs` - new. `TryDisableConnectionReset` sets `SIO_UDP_CONNRESET` on Windows and returns false on other platforms.
- `NovaIvr.SipTest/RtpSession.cs` - the receive loop takes an `onReset` and an `onError` callback. A reset is ignored; any other socket error ends the loop. The reset reporting is turned off on the socket.
- `NovaIvr.SipTest/CallSession.cs` - binds an even/odd port pair, releases the RTP socket when the RTCP port fails, logs the pair at debug level, counts resets, logs the first reset as a warning and other socket errors as errors, keeps the RTCP count and closes both sockets.
- `NovaIvr.SipTest/CallRecord.cs` - added `RtcpPacketsReceived` and `RtpSocketResets`. The summary has `RTCP received=N` and `RTP socket resets=N`.
- `NovaIvr.SipTest/SipTestSettings.cs` - the port range check counts even/odd pairs.
- `NovaIvr.SipTest/NovaIvr.SipTest.csproj` - version 0.2.1 to 0.2.2.
- `NovaIvr.SipTest/README.md`, `NovaIvr.SipTest/SERVER-README.txt` - the port pair, the RTCP socket, the reset rule, and the two new summary fields.
- `NovaIvr.SipTest.Tests/TestSipCaller.cs` - helpers: a free block of UDP ports outside the Windows excluded ranges (`FreeRtpRange`), `IsUdpPortBound`, `SendRtcpToAsync` and `CloseRtpSocket`.
- `NovaIvr.SipTest.Tests/SipTestServerTests.cs` - 4 new tests; the server helper can take an explicit RTP range.

No change to `appsettings.json` values, to `NovaSuite.slnx` or to `ci.yml`. No change to the SDP text.

## Test-first proof

The new test `TwoSimultaneousCallsUseDifferentEvenRtpPortsAndTheNextOddRtcpPort` needs no new
production API. It shows the old allocation, which took any free single port. Real output on the old
code:

```
[xUnit.net 00:00:01.39]     NovaIvr.SipTest.Tests.SipTestServerTests.TwoSimultaneousCallsUseDifferentEvenRtpPortsAndTheNextOddRtcpPort [FAIL]
  Failed NovaIvr.SipTest.Tests.SipTestServerTests.TwoSimultaneousCallsUseDifferentEvenRtpPortsAndTheNextOddRtcpPort [655 ms]
  Error Message:
   The first RTP port 58829 is not even.
  Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 655 ms
```

After the change the whole project passes:

```
Passed!  - Failed:     0, Passed:    50, Skipped:     0, Total:    50, Duration: 16 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

CI run on `feature/ivr-sip-test`: success (`Test NOVA IVR SIP test` 50/0/0).

`dotnet build NovaSuite.slnx -c Release`: 0 errors, 18 warnings, all in `NovaCdr.Tests` and
`NovaEccPro.Tests` (untouched projects).

## Tests

`dotnet test NovaIvr.SipTest.Tests/NovaIvr.SipTest.Tests.csproj -c Release`: **50 passed, 0 failed,
0 skipped** (45 from steps 1 and 1b plus 5 new).

New tests:

1. `TwoSimultaneousCallsUseDifferentEvenRtpPortsAndTheNextOddRtcpPort` - two calls at the same time get different even RTP ports, and something is bound on each port + 1.
2. `WhenTheRtcpPortOfAPairIsTakenTheNextPairIsUsed` - the odd port of the first pair is held by the test, so the call takes the second pair of the range (RTP port + 2, RTCP port + 3).
3. `RtcpPacketsAreCountedAndDoNotDisturbRtpOrDtmf` - 5 RTCP packets to port + 1 give `RTCP received=5`; audio and a key press still arrive, with `RTP ignored=0` and digit `4`.
4. `ASendToAClosedPhonePortDoesNotStopTheRtpReceiveLoop` - the phone's RTP socket is closed, so the program sends to a dead port for 600 ms; after the re-INVITE to a new port, 5 more audio packets are received.
5. `WithEveryEvenPortTakenTheNextCallIsRejectedCleanly` - both even ports of a 4-port range are held by the test, the INVITE gets `500`, the call record says `no free UDP port pair`, and no call stays active.

One test-infrastructure note: the first version of the port helper took a free port from the
ephemeral range. On this Windows machine some ephemeral blocks are reserved (Hyper-V), so a port
given out for port 0 could not always be bound by name, and calls got `500`. The helper now scans a
fixed region and checks the whole block with real binds.

## What is not tested

- **Real CUCM and phone: NOT RUN.** Nothing here proves CUCM behaviour or the phone's RTCP.
- RTCP is counted, not parsed. A malformed RTCP packet is discarded like any other. There is no reply, so no RTCP report is sent.
- The reset counter is not exercised on Windows: `SIO_UDP_CONNRESET` removes the reset before the
  loop sees it, and the tests cannot force the failure of the ioctl. The counter and warning path is
  for platforms without the option (Linux, macOS) or a socket where the option fails.
- The warning for the first reset per call and the error log for another socket error are not
  covered by a test, because neither can be produced on this machine without changing production code.
- No test uses port 5060 or a non-loopback address.

## Package

- Path: `C:\NovaPackages\NovaIvr.SipTest-0.2.2-win-x64.zip`
- Size: 42,565,762 bytes, 203 entries
- SHA-256: `C8F102CA4484806482B89B2AEAE9A8223E716084918CC324466CD2B7F636E79C`
- Self-contained win-x64 publish, no `.pdb`, empty `logs/` folder in the package.
- `appsettings.json` keeps the server values: `listenIp 0.0.0.0`, `sipPort 5060`, `mediaIp 10.7.7.14`,
  RTP `20000-20100`, `allowedPeers 10.7.7.0/24`, `acceptedNumbers 888`, `mediaMode Silence`,
  `logKeyValues true`, `maxCallSeconds 60`, `maxConcurrentCalls 30`, `logLevel Information`.
- Local start of the 0.2.2 build on `127.0.0.1:15060` printed `NOVA IVR SIP test 0.2.2` and
  `Listening for SIP over UDP on 127.0.0.1:15060. Media mode: Silence (G.711 silence, no tone). Key values in the log: True.`

## Checklist for the next real test

1. The startup line still shows `RTP ports: 20000-20100`. Both RTP and RTCP stay inside it.
2. The call summary has `RTCP received=` and `RTP socket resets=`. `RTP received` must be greater than 0.
3. `local RTP=` shows an even port, for example `10.7.7.14:20000`.
4. On Windows, `RTP socket resets=0` is expected. A value above 0 with a warning is not fatal.
5. `RTCP received` may be 0 if the phone sends no RTCP. A value above 0 proves the new socket works.

Real CUCM test result: **NOT RUN**.

## After step 1c

Step 1c ended with this report and the 0.2.2 package (`77fcd59`). Two more commits went to
`feature/ivr-sip-test` after that:

- `aa1e86d` - this report holds the CI result of step 1c.
- `a5bb58f` - one more test, `WhenTheRtcpPortOfAPairIsTakenTheNextPairIsUsed`, and the count in
  this report went from 49 to 50. The test holds the odd port of the first pair, so it proves the
  call takes the second pair (RTP port + 2, RTCP port + 3) and ends cleanly.

No production code changed after step 1c. The version stays 0.2.2, and the package stays at
`C:\NovaPackages\NovaIvr.SipTest-0.2.2-win-x64.zip`. The 0.2.2 package does not contain the test
change, but a test does not ship.

Checks on 12 Dec 2026 on this machine:

```
dotnet test NovaIvr.SipTest.Tests/NovaIvr.SipTest.Tests.csproj -c Release
Passed!  - Failed:     0, Passed:    50, Skipped:     0, Total:    50, Duration: 16 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

CI on `feature/ivr-sip-test`: success on the last commit, run `48792272320` (3m 11s).

Not done after step 1c: the real CUCM test, step 1d and the later steps. The branch is not merged
into `main`.
