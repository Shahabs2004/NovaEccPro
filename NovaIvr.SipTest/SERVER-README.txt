NOVA IVR SIP test - server instructions
=======================================

What this program does
----------------------
It waits for a call from CUCM on UDP 5060 and answers it. By default it sends
G.711 silence (no tone), counts key presses, and hangs up after 60 seconds or
when the caller hangs up.
It never places a call and never changes CUCM.

The media mode is Silence by default. If you want the tone, set
"mediaMode": "TestTone" in appsettings.json: 440 Hz, 1 second on, 1 second off.

1. Unzip
--------
Unzip the package to C:\NovaIvrSipTest
The folder must contain:
  NovaIvr.SipTest.exe
  appsettings.json
  SERVER-README.txt
  logs\  (empty at first)

2. Check that UDP 5060 is free
------------------------------
Open a Command Prompt and run:

  netstat -ano | findstr :5060

No line means the port is free.
A line means another program uses the port. Stop that program, or change
"sipPort" in appsettings.json and the matching value in CUCM and the firewall.

3. Start the program
--------------------
Open PowerShell as administrator in C:\NovaIvrSipTest and run:

  .\NovaIvr.SipTest.exe

The startup output must show:
  NOVA IVR SIP test <version>
  Settings file: C:\NovaIvrSipTest\appsettings.json
    listen: 0.0.0.0:5060 (UDP)
    media address in SDP: 10.7.7.14
    RTP ports: 20000-20100
    allowed peers: 10.7.7.0/24
    accepted numbers: 888 (other numbers get 404)
    media mode: Silence (G.711 silence, no tone)
    key values in the log: True
    max call length: 60 s
    max concurrent calls: 30
    log level: Information
  Log file: C:\NovaIvrSipTest\logs\nova-ivr-siptest-<date>.log
  Listening for SIP over UDP on 0.0.0.0:5060. Media mode: Silence (G.711 silence, no tone). Key values in the log: True.
  Press Ctrl+C to stop.

If the port cannot be bound, the program prints an error that names the port
and exits with a non-zero code. It does not keep running.

4. Make the test call
---------------------
Dial 888 from the test phone.
The log must show the INVITE, the 200 OK, the ACK, and the RTP packets.
Press 1 2 3 * #. Each press gives one line, for example:
  received key '1'. Total key events so far: 1. Digits so far: 1.
The default settings put the digit in the log. No beep or tone is sent.
Then say a few words and hang up.

5. Check the call summary
-------------------------
The last lines of the call give the call summary. For a good test:
  RTP received=       must be greater than 0 (the phone sent audio to us)
  RTP ignored=        must be 0 (all audio came from the address in the SDP)
  RTCP received=      may be 0. A value above 0 proves the RTCP socket works.
  RTP socket resets=  should be 0 on Windows.
  digits=             must show 123*#  (with logKeyValues true)
  media mode=Silence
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

6. Stop the program
-------------------
Press Ctrl+C. The program ends the active call and exits.

7. Logs
-------
The logs are in C:\NovaIvrSipTest\logs
There is one file per day, named nova-ivr-siptest-YYYYMMDD.log
Files older than 14 days are deleted.
Copy the file of the test day and send it back.
