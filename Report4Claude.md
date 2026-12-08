# Report4Claude.md - CDR Rankings Report

## Branch
- Branch: `feature/cdr-rankings` (from `origin/main`, commit 2f0e74f)
- Not merged into main. Pushed to `origin/feature/cdr-rankings` only.

## What was built
- `GET /api/reports/rankings` behind the same sign-in guard as `/api/calls`.
- Parameters: `from`, `to` (same parsing/calendar as `/api/calls`), `by` (callers|called, required), `metric` (calls|seconds, default calls), `direction` (optional, same values as `/api/calls`), `top` (1-100, default 20).
- SQL in `NovaCdr.Core/Data/RankStore.cs`, endpoint in `NovaCdr/RankingsApi.cs`.
- Reuses `CallSql.Where` (date range, direction, system attempts excluded). Groups and limits in SQL; all inputs are parameters.
- A call is one distinct (ClusterId, CallManagerId, CallId); `talkSeconds` sums row durations; `answeredCalls` counts distinct calls with a connected row.
- callers: Calling, internal only (as CallClassifier defines internal). called: FinalCalled, internal+external, skips empty and conference ids.
- name/department from dbo.Extension at query time, empty when unknown.

## Test counts (full solution, Release, NOVACDR_TEST_SQL set)
- NovaEccPro.Tests: 97 passed, 0 skipped
- NovaCdr.Tests: 191 passed, 0 skipped (was 182; +9 ranking tests)
- NovaCdr.WebTests: 125 passed, 0 skipped (was 118; +7 ranking tests)
- Total: 413 passed, 0 skipped

## New tests
- NovaCdr.Tests/RankingTests.cs (9): one call with three rows counts once and seconds summed; system attempts excluded; external caller not under callers; ties ordered by key; called skips empty/conference; direction filter; metric seconds ordering; top limit; name/department from Extension.
- NovaCdr.WebTests/RankingsApiTests.cs (7 cases): no session 401; top=0/top=101/by=xyz/missing params/metric invalid give 400.

## Measurement (isolated, scratch DB dropped afterwards)
- by=callers over one month of imported data (Dec 2026): 20 ranking rows returned, ~379 ms. No real numbers or names included.

## Not verified
- Browser/UI: no page or UI was added (API and tests only, per spec).
- Excel export of rankings: not in scope.
- Person/department grouping and longest calls: not in scope.
- Real CUCM sync: not run (no credentials).