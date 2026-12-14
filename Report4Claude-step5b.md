# Report4Claude-step5b

## Head commit
abb6da1 (implementation commit; branch head follows after report commit)

## Test counts
- SipTest before: 195 passed, 0 failed, 0 skipped.
- SipTest after: 198 passed, 0 failed, 0 skipped (+3 CollectRetryPromptTests).
- Total after: 437 passed (SipTest 198, Cdr 142, Ecc 97, Data 0 passed/29 skipped).

## Test output tail (SipTest)
```
Passed!  - Failed:     0, Passed:   198, Skipped:     0, Total:   198, Duration: 1 m 32 s - NovaIvr.SipTest.Tests.dll (net10.0)
```

## R1-R5 results
- R1 retry attempt plays only retry file: PASS
- R2 key during retry prompt interrupts and counts as first digit: PASS
- R3 no retry prompt plays normal prompt on retry: PASS
- R4 key during Demo greeting discarded, counted, logged: PASS
- R5 existing Collect tests unchanged except two updated for new behavior: PASS (DigitCollector 25/25, CollectMode unchanged)

## Files changed
- NovaIvr.SipTest/NovaIvr.SipTest.csproj
- NovaIvr.SipTest/IKeyInput.cs
- NovaIvr.SipTest/DigitCollector.cs
- NovaIvr.SipTest/CallSession.cs
- NovaIvr.SipTest.Tests/DigitCollectorTests.cs
- NovaIvr.SipTest.Tests/DemoModeTests.cs
- NovaIvr.SipTest.Tests/CollectRetryPromptTests.cs

## appsettings changes
No changes.

## Not tested
- Real CUCM integration (no real calls placed).