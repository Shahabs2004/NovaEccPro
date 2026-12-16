# NovaIvr.SipTest

A small SIP test program. It proves one thing only: **CUCM can call us, and the call is answered and ended cleanly.**

> Note: the SIP test program and `NovaIvr.Engine` both listen on UDP 5060 by default. Only one of them can run at a time. The engine shares the prompt folder of this program (`C:\NovaIvr.Sip\Audio`) for now.

It listens for SIP over UDP, answers calls to an accepted number, plays a WAV prompt or a generated test tone, counts key events, and hangs up when the caller hangs up or after the maximum call length. It never places a call and never transfers. It is not the IVR engine.

## What it does

- SIP over UDP on `sipPort` (default 5060). No registration, no authentication.
- `OPTIONS` from an allowed peer gets `200 OK`. This keeps the CUCM trunk In Service.
- `INVITE` from an address that is not in `allowedPeers` gets `403`.
- `INVITE` to a number that is not in `acceptedNumbers` gets `404`.
- More active calls than `maxConcurrentCalls` gets `486 Busy Here`.
- An offer with no PCMU or PCMA gets `488 Not Acceptable Here`.
- Answers with `100 Trying`, then `200 OK` with SDP that lists the G.711 codecs from the offer and the telephone-event payload type from the offer.
- Media mode `TestTone`: plays a tone made in code, `toneFrequency` Hz for `toneOnMilliseconds`, then silence for `toneOffMilliseconds`, repeated. No audio file is needed.
- Media mode `Silence`: sends G.711 digital silence (0xFF for PCMU, 0xD5 for PCMA) every 20 ms, so RTP keeps flowing and the phone does not time out.
- Media mode `Prompt`: after the ACK it plays the file named in `demoPrompt` from the `audioFolder` once, then sends silence until the caller hangs up or `maxCallSeconds` ends the call. A missing or broken file is logged with the reason and the call continues with silence.
- The player (`PromptPlayer`, `IPromptPlayer`) sends the prompt frames into the same RTP stream as the silence of the media loop: one sequence-number series, one timestamp series, 160 samples per 20 ms frame, and the marker bit on the first frame of the prompt. Frames are scheduled against a `Stopwatch`, so the delay errors do not add up. A key stops the playback within two frames when `interruptOnKey` is true. A hold re-INVITE pauses it and resume plays on from the same position. The player needs only `IPromptMediaSink`, so a fake call can use it.
- Accepts RTP only from the media address that the caller put in its SDP `c=` line. The address is checked for every packet, so a re-INVITE that changes it takes effect at once. Packets from any other address are dropped, counted as `RTP ignored`, and the first one is logged as a warning.
- Each call takes a port pair: an even RTP port and the next odd port for RTCP. The RTCP socket reads and discards RTCP packets and never replies. The SDP is unchanged (no `a=rtcp` line). The discarded packets are counted as `RTCP received`.
- A socket reset on the RTP socket (on Windows, an ICMP port unreachable from the address we send to) does not end the receive loop. It is counted as `RTP socket resets`, and the first one per call is logged as a warning. On Windows the reset reporting is turned off on the RTP and RTCP sockets with `SIO_UDP_CONNRESET`. Any other socket error ends the receive loop and is logged as an error with the Call-ID.
- Counts RFC 4733 key events. All packets of one press carry the same RTP timestamp, so the repeat of the end bit gives one digit, not several. With `logKeyValues` false it logs the count only; with true it logs the digit.
- Handles an INVITE without SDP (the `200 OK` carries the offer), CANCEL, re-INVITE (hold, resume) and session refresh.
- Every call log line carries the SIP Call-ID.

The SIP part is behind `IIvrSipEndpoint` (`SipTestServer` implements it), so later steps can use a fake call.

## Settings

`appsettings.json` sits next to the program. The defaults are the IVR server values.

| Setting | Default | Meaning |
|---|---|---|
| `listenIp` | `0.0.0.0` | Address to listen on. `0.0.0.0` means every IPv4 address. |
| `sipPort` | `5060` | UDP port for SIP. |
| `transport` | `udp` | Only `udp` is supported. |
| `mediaIp` | `10.7.7.14` | The address put in the SDP, so the caller sends audio there. |
| `rtpPortStart`, `rtpPortEnd` | `20000`, `20100` | UDP ports for RTP and RTCP. One even/odd pair is used per call: RTP on the even port, RTCP on the next odd port. |
| `allowedPeers` | `10.7.7.0/24` | Addresses or subnets that may call. |
| `acceptedNumbers` | `888` | Called numbers that are answered. Others get 404. |
| `mediaMode` | `Silence` in code, `Prompt` in the shipped `appsettings.json` | `Silence` sends G.711 silence; `TestTone` sends the tone below; `Prompt` plays `demoPrompt` once, then silence. |
| `audioFolder` | `Audio` | Folder with the WAV prompts. A relative name is taken from the program folder. |
| `demoPrompt` | `greeting.wav` | The file that media mode `Prompt` plays. A file name only: no folder, no drive letter, no `..`. |
| `maxPromptSeconds` | `120` | A longer prompt file is refused with a clear message. |
| `logKeyValues` | `false` | `true` logs the digit of each key press and puts the digits in the call summary. |
| `toneFrequency` | `440` | Tone in Hz. |
| `toneOnMilliseconds` | `1000` | Length of the tone. |
| `toneOffMilliseconds` | `1000` | Length of the silence. |
| `maxCallSeconds` | `60` | Longest call. |
| `maxConcurrentCalls` | `30` | Calls above this get 486. |
| `logLevel` | `Information` | `Trace`, `Debug`, `Information`, `Warning`, `Error` or `None`. |

Run with another settings file: `NovaIvr.SipTest.exe other.json`

## Prompts

A prompt is a WAV file in `audioFolder`, named by file name only. A name with a path separator, a drive letter or `..` is refused before the disk is touched. The whole converted file is held in memory, so replacing or deleting it during a call cannot disturb that call. The library caches a prompt with its last-write time and length: a changed file is read again for the next call.

The loader (`WavPromptLoader`) reads RIFF/WAVE, needs a `fmt` chunk of PCM (format 1), accepts 8 or 16 bit, mono or stereo, at any sample rate, skips unknown chunks such as `LIST` and `fact`, and accepts `WAVE_FORMAT_EXTENSIBLE` when its sub-format is PCM. It refuses, with a clear message, a non-PCM format, 24 or 32 bit, an empty data chunk, a truncated or corrupt header, a data chunk larger than the file, and a file longer than `maxPromptSeconds`.

Conversion to 8 kHz mono 16-bit:

1. Stereo is mixed down by averaging the two channels (8-bit unsigned samples are first moved to 16-bit signed).
2. When the file is above 8 kHz, a 63-tap Hamming-windowed sinc low-pass filter at 3.4 kHz runs at the file's own sample rate. That is below the 4 kHz Nyquist frequency of 8 kHz, so nothing aliases into the voice band.
3. Linear interpolation then gives 8 kHz. An 8 kHz mono 16-bit file is passed through unchanged.

The test `AnAntiAliasFilterRemovesAToneAboveTheTargetNyquist` proves the filter works: a 7 kHz tone in a 16 kHz file would alias to 1 kHz without it, and the test requires the output peak to stay below one eighth of the input amplitude. `TwoOppositeChannelsBecomeSilenceWhenMixedDown` proves the downmix, and `An8kMono16BitFileIsNotChanged` proves the pass-through.

Playback encodes to the codec of the call (PCMU or PCMA), never assumed.

### Sample prompts

```
NovaIvr.SipTest.exe --make-sample-audio
```

writes `greeting.wav`, `code.wav`, `problem.wav` and `goodbye.wav` into `audioFolder` if they are not there yet (8 kHz, mono, 16-bit, 3 s, 1 to 4 short beeps). An existing file is never overwritten. They are placeholders for real recordings.

## Startup output

The program prints the version, the effective settings, the audio folder, the demo prompt, every valid prompt file with its length, every file that cannot be used with the reason, the log file, and the address and port it listens on.
If the SIP port cannot be bound, it prints a clear error (port in use or blocked) and exits with code 1.

## Logs

The console and `logs\nova-ivr-siptest-YYYYMMDD.log`. One file per day, 14 days kept.

## Before the real test: is UDP 5060 free?

```powershell
Get-NetUDPEndpoint -LocalPort 5060 | Format-Table LocalAddress, LocalPort, OwningProcess
```

No row means the port is free. The NOVA CDR service on port 8090 uses TCP and does not conflict.

## Firewall on the server

Allow only the CUCM subnet.

```powershell
New-NetFirewallRule -DisplayName "NOVA IVR SIP test - SIP" -Direction Inbound -Protocol UDP `
  -LocalPort 5060 -RemoteAddress 10.7.7.0/24 -Action Allow

New-NetFirewallRule -DisplayName "NOVA IVR SIP test - RTP" -Direction Inbound -Protocol UDP `
  -LocalPort 20000-20100 -RemoteAddress 10.7.7.0/24 -Action Allow
```

Remove them after the test:

```powershell
Remove-NetFirewallRule -DisplayName "NOVA IVR SIP test - SIP"
Remove-NetFirewallRule -DisplayName "NOVA IVR SIP test - RTP"
```

## Checklist for the real CUCM test

A loopback test with a SIPSorcery caller is not a CUCM test. Only this list proves CUCM can call the program.

1. `Device > Trunk` shows NOVA-IVR-Trunk **In Service** within about a minute.
2. The log shows `OPTIONS` from the CUCM node and `Sent 200 OK`.
3. Dial 888: the log shows the `INVITE`, `100 Trying`, `200 OK`, and `ACK`.
4. The greeting is heard once, clearly, then silence. The log shows `prompt start` and `prompt end ... outcome Completed`.
5. Each key press adds one to `Total key events so far`. With `logKeyValues` true the line also shows the digit and `Digits so far`.
6. The caller hears nothing: the default media mode is `Silence`. The call ends on hang-up: `the caller hung up`.
7. Hold and resume: the log shows a hold re-INVITE, then a resume re-INVITE.
8. In the call summary: `codec` and its payload type, `media mode`, `local RTP`, `remote RTP`, `RTP sent`, `RTP received`, `RTP ignored`, `RTCP received`, `RTP socket resets`, and `ended because` are all filled in.
   `RTP received` must be greater than 0 and `RTP ignored` must be 0. With `logKeyValues` true the summary shows `digits=`.
   `RTCP received` may be 0 when the phone sends no RTCP. A value above 0 proves the RTCP socket works. `RTP socket resets` should be 0 on Windows, because the reset reporting is turned off.
9. A call to another number gets `404`. A call from a peer outside `allowedPeers` gets `403`.
