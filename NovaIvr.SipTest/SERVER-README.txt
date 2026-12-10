NOVA IVR SIP test - server instructions
=======================================

What this program does
----------------------
It waits for a call from CUCM on UDP 5060 and answers it. It plays a test tone
(440 Hz, 1 second on, 1 second off, repeated), counts key presses, and hangs up
after 60 seconds or when the caller hangs up.
It never places a call and never changes CUCM.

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
    tone: 440 Hz, 1000 ms on, 1000 ms off, repeating
    max call length: 60 s
    max concurrent calls: 30
    log level: Information
  Log file: C:\NovaIvrSipTest\logs\nova-ivr-siptest-<date>.log
  Listening for SIP over UDP on 0.0.0.0:5060.
  Press Ctrl+C to stop.

If the port cannot be bound, the program prints an error that names the port
and exits with a non-zero code. It does not keep running.

4. Make the test call
---------------------
Dial 888 from the test phone.
You must hear the tone. The log must show the INVITE, the 200 OK, the ACK,
RTP packets, and the reason the call ended.

5. Stop the program
-------------------
Press Ctrl+C. The program ends the active call and exits.

6. Logs
-------
The logs are in C:\NovaIvrSipTest\logs
There is one file per day, named nova-ivr-siptest-YYYYMMDD.log
Files older than 14 days are deleted.
Copy the file of the test day and send it back.
