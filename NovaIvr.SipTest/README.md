# NovaIvr.SipTest

A small SIP test program. It proves one thing only: **CUCM can call us**.

It listens for SIP over UDP, answers one call at a time, plays a prompt, logs each key press, hangs up on `#`, and hangs up after `maxCallSeconds`. It never places a call and never transfers.

This is step 1 of the IVR work. It is not the IVR engine.

## What it does

- SIP over UDP on `sipPort` (default 5060). No registration, no authentication.
- `OPTIONS` from an allowed peer gets `200 OK`. It is used as a ping.
- `INVITE` from an address that is not in `allowedPeers` gets `403`, and the address is logged.
- One call at a time. A second call gets `486 Busy Here`.
- Answers with G.711 PCMU, or PCMA when PCMU is not offered. RFC 4733 telephone-event is accepted.
- Plays `promptWav`, or a generated 1 kHz tone when `promptWav` is empty.
- Logs each key exactly once. On `#` it logs the digits, plays a short tone and hangs up.
- Holds and resumes are logged when a re-INVITE arrives. Session refresh re-INVITEs are logged too.
- Answers an INVITE that has no SDP with its own offer in the `200 OK`, then uses the SDP in the ACK.
- Per call it logs: caller, called number, whether the INVITE had SDP, the chosen codec, whether telephone-event was offered, hold/resume re-INVITEs, RTP packets sent and received, and why the call ended.
- The full SIP trace goes to a file in the `logs` folder next to the settings file.

## Settings

Copy `sip-test.sample.json` to `sip-test.local.json` (that name is in `.gitignore`) and fill in the real values.

| Setting | Meaning |
|---|---|
| `listenIp` | Address to listen on. `0.0.0.0` means all addresses. |
| `sipPort` | UDP port for SIP. Default 5060. |
| `mediaIp` | The address this host is known by. It is put in the SDP, so the other side sends audio to it. |
| `rtpPortStart`, `rtpPortEnd` | The UDP port range for RTP. One port is used per call. |
| `allowedPeers` | The CUCM addresses that may call us. The program refuses to start when this list is empty. |
| `promptWav` | Optional prompt. Must be 8 kHz, 16-bit, mono, PCM WAV. Empty means a generated tone. |
| `maxCallSeconds` | Longest call. Default 60. |

Convert a prompt with:

```bash
ffmpeg -i in.wav -ar 8000 -ac 1 -sample_fmt s16 out.wav
```

## Before the test: is UDP 5060 free?

PowerShell, run as administrator:

```powershell
Get-NetUDPEndpoint -LocalPort 5060 | Format-Table LocalAddress, LocalPort, OwningProcess
```

No row means the port is free. Do not stop the NOVA CDR service on port 8090; it uses TCP and does not conflict.

If another program holds 5060, set another `sipPort` in the settings file, or stop that program.

## Before the test: Windows Firewall

Allow only the CUCM addresses. Replace the two placeholders with the CUCM publisher and subscriber addresses.

```powershell
# SIP, UDP 5060, in
New-NetFirewallRule -DisplayName "NOVA IVR SIP test - SIP" -Direction Inbound -Protocol UDP `
  -LocalPort 5060 -RemoteAddress 192.0.2.20,192.0.2.21 -Action Allow

# RTP range, UDP, in
New-NetFirewallRule -DisplayName "NOVA IVR SIP test - RTP" -Direction Inbound -Protocol UDP `
  -LocalPort 40000-40100 -RemoteAddress 192.0.2.20,192.0.2.21 -Action Allow
```

Change the port range to match `rtpPortStart` and `rtpPortEnd`.

Remove the rules after the test:

```powershell
Remove-NetFirewallRule -DisplayName "NOVA IVR SIP test - SIP"
Remove-NetFirewallRule -DisplayName "NOVA IVR SIP test - RTP"
```

## Run it

```powershell
dotnet run --project NovaIvr.SipTest -c Release -- sip-test.local.json
```

The program prints the trace file path. Press Ctrl+C to stop.

Two error cases give a clear message and stop:

- a prompt file that is missing or not 8 kHz, 16-bit, mono PCM WAV
- a SIP port that another program already uses

## Checklist for the real CUCM test

A loopback test with a SIPSorcery caller is not a CUCM test. Only the list below proves CUCM can call this program.

1. The program starts and prints `Listening for SIP over UDP on <ip>:5060`.
2. CUCM is configured to send the call to this address. In the CUCM trace, the INVITE reaches us.
3. The call is answered: the caller hears audio.
4. The prompt is heard clearly, with no gaps or noise.
5. Each key press is logged once, in order, as `key pressed: 1` and so on.
6. `#` ends the call: the log shows `digits collected: ...`, the caller hears the tone, and the call is dropped.
7. Caller hang-up: drop the call from the phone. The log says `the caller hung up` and `Ready for the next call.` The next call is answered.
8. Hold from the phone: the log shows a hold re-INVITE and pauses the audio. Resume: the log shows the resume and the audio continues.
9. A second caller while the first call is active gets busy (`486`). The log says `Another call is active`.
10. In the log, check the call summary line:
    - `INVITE had SDP` is true for a normal CUCM INVITE. If it is false, the ACK carried the answer and the codec line still shows the chosen codec.
    - `codec` is the codec that was negotiated (PCMU is usual).
    - `telephone-event offered` is true, otherwise `#` cannot be collected.
    - `RTP sent` and `RTP received` both grow during the call.
    - `ended because` gives the reason.
11. A call from an address that is not in `allowedPeers` gets `403` and is logged.

Keep the trace file with the result. It has every SIP message.
