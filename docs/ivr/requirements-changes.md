# NOVA IVR: changes to the requirements

These points override `docs/ivr/requirements.md`.

1. No separate IVR website, users or roles. IVR pages go into the Nova portal and use its sign-in.

2. No separate IVRPlatform solution. Projects are named `NovaIvr.*` and live in `NovaSuite.slnx`.

3. Work is done one small step at a time, each reviewed before merge.

4. SIP handling must also cover OPTIONS ping, hold (re-INVITE), session refresh and INVITE without SDP.

5. .NET 10, and SIPSorcery 10.0.21 or later.
