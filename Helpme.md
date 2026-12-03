# Helpme — NOVA ECC Pro

Quick notes for developers working on this project.

## Build and test

```
cd NovaEccPro
dotnet build
cd ../NovaEccPro.Tests
dotnet test
```

## AXL

- Default query (in `CucmSettings.AxlDefaultQuery`) targets Unified CM 15 `numplan` joined with `devicenumplanmap`, `endusernumplanmap`, and `enduser`.
- Verified against live CUCM 15: DN 400 linked to enduser Shahab Sadeghi returns firstname="Shahab", lastname="Sadeghi".
- SOAPAction header: `CUCM:DB ver={version} executeSQLQuery`
- AXL namespace: `http://www.cisco.com/AXL/API/{version}`
- TLS: thumbprint validation allows the configured thumbprint even when chain validation fails.

## UDS

- Endpoint: `GET /cucm-uds/users?number={URL-encoded}`
- UDS has its own port setting (`UdsPort`); falls back to AXL port if not set.
- Matches all normalized forms on both sides (PhoneNormalizer.NormalizeCandidates).
- Single exact match only; ambiguous results rejected.
- JSON parsed first, then XML as fallback.

## Name resolution

- Source priority: first source in `SourcePriority` that returns a name wins.
- Name field priority: first non-empty field wins within a source.
- AXL first+last requires BOTH firstname AND lastname.
- Name cleanup regex/replacement applied after name field priority.
- Called name resolved AFTER the CUCM response is sent (not during the request).

## CIXML

- ToCixml builds the raw CIXML then applies Xacml.Escape to the whole string.
- Values are NOT pre-escaped; the outer escape handles & " < ' for the WriteRaw flow.
- Xacml.Build uses WriteRaw to embed the escaped CIXML as text in the AttributeValue.

## Database

- LookupAsync returns (Name, Error) tuple; errors are logged and propagated, not swallowed.
- Errors shown on the record; not cached; current call fallback preserved.

## Tests

- 43 tests: normalization, DID mapping, AXL linked/unlinked DN, UDS single match/ambiguous, CIXML escaping, settings compatibility, CUCM offline, name cleanup.
- Moq 4.20.70; value tuples returned via `new ValueTuple<string?, string?>(...)`.

## Branch

- `feature/caller-called-names` — never commit to main.
