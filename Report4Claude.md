# Report 4: IVR step 1, SIP test program

Branch: `feature/ivr-sip-test` (pushed, NOT merged into main).
Commits: `50b12e3 docs(ivr): requirements and changes`, `c224946 feat(ivr): SIP test program`.

## Starting point checks

- Working tree had no modified tracked files. `.gitignore` was not modified at the start.
- Untracked notes, screenshots and `contacts.csv` were left alone and not committed.
- The first attempt stopped: `origin/main` did not have the `feature/cdr-groups` merge. After the user merged it, `origin/main` was `9a02d8a Merge feature/cdr-groups` and the work continued.
- Branch created with `git switch -c feature/ivr-sip-test origin/main`.

## Baseline test counts (before any change)

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| NovaEccPro.Tests | 97 | 0 | 0 |
| NovaCdr.Tests | 201 | 0 | 0 |
| NovaCdr.WebTests | 131 (130 passed + 1 failed) | 1 | 0 |

`NovaCdr.WebTests.CallExportTests.FileIsWrittenWhileTheRowsAreRead` failed on the first run
(`Expected: 2500, Actual: 2000`). It passed on the single rerun (`1 passed`), as the task file says
to expect. `NOVACDR_TEST_SQL` was set to the LocalDB instance `NovaCdrTest`, as in `ci.yml`.

## Part 1: documents

- `ivr-requirements.md` from the project root is copied unchanged to `docs/ivr/requirements.md`
  (byte identical, checked with `cmp` and sha256).
- Secret scan of the file: no real IP addresses, passwords or host names. The only number is the
  default voicemail pilot `700`, which is not an IP address, host name or password.
- `docs/ivr/requirements-changes.md` lists the five overriding points.

## Part 2: NovaIvr.SipTest

- SIPSorcery version: **10.0.21** (the newest stable 10.x on nuget.org; 10.0.18-10.0.20 are pre-release).
  No other package in the app.
- `NovaIvr.SipTest` (net10.0 console) and `NovaIvr.SipTest.Tests` (net10.0, xunit) are in `NovaSuite.slnx`.
- RTP is sent and received on a plain UDP socket written for this test program. SIPSorcery handles SIP
  (transport, messages). No Windows audio devices are used; no audio API is touched.
- Settings: `listenIp`, `sipPort`, `mediaIp`, `rtpPortStart`, `rtpPortEnd`, `allowedPeers`, `promptWav`,
  `maxCallSeconds`. `sip-test.sample.json` uses TEST-NET-1 placeholders (192.0.2.x) only.
- `.gitignore` now holds `*.local.json` and `logs/`.
- CI: new step `dotnet test NovaIvr.SipTest.Tests -c Release` in `.github/workflows/ci.yml`.

### Behaviour that was checked by hand

- Bad prompt file -> `Error: The prompt file '...' is not a WAV file.` and exit code 1. No stack trace.
- SIP port already in use -> `Error: Cannot listen for SIP on 127.0.0.1:5055. ... (Unable to bind socket...)`
  and exit code 1. No stack trace.
- Empty `allowedPeers` -> `Error: allowedPeers is empty. ...` and exit code 1.

## Final test run (whole solution, NOVACDR_TEST_SQL set)

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| NovaIvr.SipTest.Tests | 6 | 0 | 0 |
| NovaEccPro.Tests | 97 | 0 | 0 |
| NovaCdr.Tests | 201 | 0 | 0 |
| NovaCdr.WebTests | 131 | 0 | 0 |

Total: 435 passed, 0 failed, 0 skipped. `CallExportTests.FileIsWrittenWhileTheRowsAreRead` passed
in this run.

### The six loopback tests

All over 127.0.0.1, with a SIPSorcery caller in the test:

1. The call is answered, audio packets arrive at the caller, keys 1 2 3 # are each recorded once, and
   the app hangs up (BYE received by the caller).
2. Caller hangs up during the prompt; a second call is then accepted and gets audio.
3. A second call while one is active gets 486.
4. A peer that is not in `allowedPeers` (127.0.0.2) gets 403.
5. OPTIONS from an allowed peer gets 200.
6. INVITE without SDP is answered with an offer in the 200 OK and the call completes. The library could
   do this, so the test was not removed.

## What is NOT verified

- **CUCM was not tested.** A loopback test with a SIPSorcery caller does not prove that CUCM can call
  this program. Nothing here is a CUCM result.
- Hold and resume (re-INVITE) is logged, but no automated test covers it. The README checklist covers
  it for the real test.
- Session refresh (re-INVITE with the same SDP) is logged as a refresh. Not tested automatically.
- The generated tone and the G.711 mu-law/A-law encoders were not listened to. Only the packet flow was
  checked (packets arrive). Prompt quality on a real phone is not checked.
- The firewall rules and the UDP 5060 check in the README were written, not run on the target server.
- Codec fallback (PCMA when PCMU is absent) is implemented but not covered by a test.
- Nothing else about CI: run 48185572158 on `feature/ivr-sip-test` passed all steps, including
  `Test NOVA IVR SIP test`.
- A prompt WAV that is a valid RIFF file but in the wrong format (for example 44.1 kHz stereo) was not
  run through the program by hand; only the "not a WAV file" path was checked. The format check and its
  message are in `PromptAudio.LoadWav`.
