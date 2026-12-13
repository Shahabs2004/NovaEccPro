NOVA IVR SIP test - server instructions
=======================================

What this program does
----------------------
It waits for a call from CUCM on UDP 5060 and answers it. It plays one WAV
prompt, counts key presses, and hangs up after 60 seconds or when the caller
hangs up. After the prompt it sends G.711 silence, so the line stays open and
the phone does not time out.
It never places a call and never changes CUCM.

The media mode is Prompt by default: it plays the file "greeting.wav" from the
Audio folder once, then silence. The other modes are Silence (no audio) and
TestTone (440 Hz, 1 second on, 1 second off). Set "mediaMode" in
appsettings.json to choose one.

1. Unzip
--------
Unzip the package to C:\NovaIvrSip
The folder must contain:
  NovaIvr.SipTest.exe
  appsettings.json
  SERVER-README.txt
  Audio\  (greeting.wav, code.wav, problem.wav, goodbye.wav)
  logs\   (empty at first)

2. Check that UDP 5060 is free
------------------------------
Open a Command Prompt and run:

  netstat -ano | findstr :5060

No line means the port is free.
A line means another program uses the port. Stop that program, or change
"sipPort" in appsettings.json and the matching value in CUCM and the firewall.

3. Start the program
--------------------
Open PowerShell as administrator in C:\NovaIvrSip and run:

  .\NovaIvr.SipTest.exe

The startup output must show:
  NOVA IVR SIP test <version>
  Settings file: C:\NovaIvrSip\appsettings.json
    listen: 0.0.0.0:5060 (UDP)
    media address in SDP: 10.7.7.14
    RTP ports: 20000-20100
    allowed peers: 10.7.7.0/24
    accepted numbers: 888 (other numbers get 404)
    media mode: Prompt (plays 'greeting.wav' once, then G.711 silence)
    audio folder: C:\NovaIvrSip\Audio
    demo prompt: greeting.wav
    max prompt length: 120 s
    prompt files: 4 valid of 4 WAV files in the audio folder
    greeting.wav: 3.0 s
    ...
    key values in the log: True
    max call length: 60 s
    max concurrent calls: 30
    log level: Information
  Log file: C:\NovaIvrSip\logs\nova-ivr-siptest-<date>.log

The startup list is the fastest check that your audio is usable. A file that
cannot be used is shown as:
    <name>: INVALID, <the reason>

If the port cannot be bound, the program prints an error that names the port
and exits with a non-zero code. It does not keep running.

4. Put your own recordings in the Audio folder
----------------------------------------------
Copy your WAV files into C:\NovaIvrSip\Audio and keep the same names
(greeting.wav, code.wav, problem.wav, goodbye.wav). To use another name, change
"demoPrompt" in appsettings.json.

Any normal PCM WAV works: 8 or 16 bit, mono or stereo, any sample rate. The
program converts it to 8 kHz, 16-bit mono for the call. A 24-bit or 32-bit file,
an MP3 or a broken file is refused with a clear message, and the call plays
silence instead.

The file is read into memory when a call starts. You may replace a file while
calls run: running calls keep their copy, and the next call uses the new file.
There is no need to restart the program for a changed file with the same name.
Restart the program to see the new startup list.

To write the four placeholder prompts again into an empty Audio folder, run:

  .\NovaIvr.SipTest.exe --make-sample-audio

An existing file is never overwritten.

5. Make the test call
---------------------
Dial 888 from the test phone.
The log must show the INVITE, the 200 OK, the ACK, the prompt and the RTP
packets. These lines show a played prompt, with the Call-ID of the call:

  prompt start: 'greeting.wav', 3.0 s, codec PCMU, 24000 samples at 8 kHz mono 16-bit.
  prompt end: 'greeting.wav', outcome Completed, frames sent 150, elapsed 3.01 s, max timing error 8.4 ms.

Pressing a key during the prompt does not stop it: the demo prompt uses
interruptOnKey false, so keys are only counted. Each press gives one line,
for example:
  received key '1'. Total key events so far: 1. Digits so far: 1.
Then say a few words and hang up.

A prompt that cannot be played gives an error line and the call continues with
silence:
  prompt 'greeting.wav' cannot be played: <the reason> The call continues with silence.

6. Check the call summary
-------------------------
The last lines of the call give the call summary. For a good test:
  RTP received=       must be greater than 0 (the phone sent audio to us)
  RTP ignored=        must be 0 (all audio came from the address in the SDP)
  RTCP received=      may be 0. A value above 0 proves the RTCP socket works.
  RTP socket resets=  should be 0 on Windows.
  digits=             must show the pressed keys (with logKeyValues true)
  media mode=Prompt
  prompt=             must show the file, outcome Completed, frames sent and the
                      timing error, for example:
                      prompt=greeting.wav (outcome Completed, frames sent 150, max timing error 8.4 ms)
  local RTP=          must be 10.7.7.14:20xxx (an even port)
  remote RTP=         must be the phone address and port, for example 10.7.7.119:16xxx

Each call uses an even RTP port and the next odd port for RTCP. Both ports are
inside the RTP range 20000-20100, so the firewall rule for that range is enough.

  A line in the log names the media address that the phone put in its SDP:
    negotiated media address from the SDP: 10.7.7.119:16xxx (the SIP peer is 10.7.7.11).
  Audio from any other address gives one warning:
    ignored an RTP packet from <address> because the negotiated media address is <address>.

If RTP received is 0, the phone sent no audio to the address in our SDP, or a
firewall blocks UDP 20000-20100. Send me the log file.

7. Stop the program
-------------------
Press Ctrl+C. The program ends the active call and exits.

8. Logs
-------
The logs are in C:\NovaIvrSip\logs
There is one file per day, named nova-ivr-siptest-YYYYMMDD.log
Files older than 14 days are deleted.
Copy the file of the test day and send it back.
