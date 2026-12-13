NOVA IVR SIP test - server instructions
=======================================

What this program does
----------------------
It waits for a call from CUCM on UDP 5060 and answers it. It collects keypad
digits from the caller, plays the goodbye prompt and hangs up after 120 seconds
or when the caller hangs up. It never places a call and never changes CUCM.

The media mode is set by "mediaMode" in appsettings.json. Five values:
  Silence   - sends G.711 silence only.
  TestTone  - sends a test tone (440 Hz, 1 s on, 1 s off).
  Prompt    - plays "greeting.wav" once, then silence.
    Collect   - collects keypad digits, then plays "goodbye.wav".
  Record    - records the caller's voice to WAV files. This is the default in
              the shipped appsettings.json.


In Collect mode the call runs like this:
  1. plays "code.wav" (2 short beeps). Pressing a key during it stops the
     beeps at once and that key is the first digit.
  2. waits for the code, ending with '#'. '*' and '#' are the end keys.
  3. on a wrong or missing code it plays "problem.wav" (3 beeps) and asks again,
     up to 3 attempts in total.
  4. plays "goodbye.wav" (4 beeps) and then hangs up (see "The call ends
     after the goodbye").

The call ends after the goodbye
--------------------------------
Record and Collect calls hang up by themselves when the goodbye prompt has
played. Without this the caller hears silence until the phone gives up.

  hangUpAfterGoodbye              end the call after the goodbye (default true)
  hangUpDelayMilliseconds         wait after the goodbye before BYE, 0-5000
                                  (default 500)

With "hangUpAfterGoodbye": false the call stays open until the caller hangs up
or maxCallSeconds is reached. A caller that is on hold gets the BYE when the
call resumes. A caller that hangs up sends no BYE back.

The startup output shows these two values:
  hang up after goodbye: yes, delay 500 ms (Record and Collect modes only)

The new settings (all have defaults, so they can be left out):
  collectPrompt                   WAV played at the start of every attempt (default code.wav)
  collectRetryPrompt              WAV played before each repeat attempt (default problem.wav)
  goodbyePrompt                   WAV played once at the end (default goodbye.wav)
  collectMinDigits                minimum digits for a valid code (default 1)
  collectMaxDigits                maximum digits (default 10, at most 32)
  collectEndKey                   "#", "*" or "" for no end key (default "#")
  collectFirstDigitTimeoutSeconds seconds to wait for the first digit (default 10)
  collectInterDigitTimeoutSeconds seconds to wait between digits (default 5)
  collectRetries                  repeat attempts after a failed one (default 2)

Lines that show a collection (with the Call-ID of the call):
  collection start: minDigits=..., maxDigits=..., endKey=..., ...
  attempt 1 started.
  attempt 1 ended: outcome Success, digits 5, elapsed 2.10s.
  collection finished: outcome Success, attempts 1, digits '12345', terminating key '#'.
  received key '1'. Total key events so far: 1. Digits so far: 1.
  key ignored (not in allowedDigits). Total ignored keys so far: counted.

The call summary at the end adds: media mode, collect outcome, attempts used,
number of digits, terminating key and (only when logKeyValues is true) the digits.

Privacy: set "logKeyValues" to false in production. The digits are a bank code;
with false the log shows only how many digits were received, never their values.
The program never writes the digits to any file other than the log, and only
when logKeyValues is true.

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
    hang up after goodbye: yes, delay 500 ms (Record and Collect modes only)
    audio folder: C:\NovaIvrSip\Audio
    demo prompt: greeting.wav
    max prompt length: 120 s
    prompt files: 4 valid of 4 WAV files in the audio folder
    greeting.wav: 3.0 s
    ...
    key values in the log: True
    max call length: 120 s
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

Record mode (mediaMode = "Record")
----------------------------------
Records the caller's voice to WAV files. After the ACK:
  1. plays recordPrompt (default problem.wav), then a short beep, then records.
  2. the attempt ends with # (or by silence, or at 60 s).
  3. on Silent/TooShort it retries up to 3 attempts.
  4. plays goodbyePrompt once, then hangs up (see "The call ends after the
     goodbye").

New settings:
  recordPrompt                    WAV played before each attempt (default problem.wav)
  recordRetryPrompt                WAV played before each repeat attempt (default problem.wav)
  recordingsFolder                folder for recordings (default Recordings)
  recordMaxSeconds                max length of one attempt, 1-600 (default 60)
  recordMinSeconds                min length for a valid recording (default 1.0)
  recordSilenceTimeoutSeconds     silence after speech ends the attempt (default 3)
  recordInitialSilenceTimeoutSeconds  no speech in this time is Silent (default 6)
  recordSilenceThresholdDb        silence threshold in dBFS (default -45)
  recordEndKey                    "#", "*" or "" (default "#")
  recordRetries                   repeat attempts, 0-10 (default 2)
  recordStartBeep                 play a 200 ms 1 kHz beep (default true)
  minFreeDiskMegabytes            refuse to record below this free space (default 200)

Recordings are stored under Recordings\yyyy\MM\dd\<safe-call-id>\attempt-N.wav.
The Call-ID is made safe: only letters, digits, '-' and '_' are kept. Files are
written as .part and renamed to .wav when closed. They load with WavPromptLoader,
so a recording can be copied to Audio\ and reused as a prompt.

Tune recordSilenceThresholdDb from the level lines in the log (peak/average dBFS).
The recordings folder holds voice data: protect it, never commit it, never send it.
