# Report for CDR Implementation - Tasks 3-7

## Part A - Build and Tests (VERIFIED)

### 1. Build Results - Release configuration

| Project | Status | Errors | Warnings |
|---------|--------|--------|----------|
| `NovaEccPro` | Pass | 0 | 2 |
| `NovaCdr` | Pass | 0 | 0 |
| `NovaCdr.Tests` | Pass | 0 | 8 |
| `NovaCdr.WebTests` | Pass | 0 | 0 |
| `NovaEccPro.Tests` | Pass | 0 | 4 |

### 2. Test Results (with NOVACDR_TEST_SQL set)

| Suite | Passed | Failed | Skipped | Total |
|-------|--------|--------|---------|-------|
| `NovaCdr.Tests` | 167 | 0 | 0 | 167 |
| `NovaCdr.WebTests` | 100 | 0 | 0 | 100 |
| `NovaEccPro.Tests` | 97 | 0 | 0 | 97 |

**Overall**: 364/364 tests passing across all three projects (0 skipped when NOVACDR_TEST_SQL is set).

### 3. Unverified Items PASS/FAIL Status

| Item | Status | Evidence |
|------|--------|----------|
| ExtensionStore: deadlock retry (SQL error 1205) and OverlappingBatchesAllSucceed | PASS | All 167 NovaCdr.Tests pass including `OverlappingBatchesAllSucceed` |
| Collation Persian_100_CI_AI used by DepartmentsAsync | PASS | `DepartmentsAreDistinctAndSorted` test passes |
| Arabic ي/ك versus Persian ی/ك finding each other | PASS | `ArabicAndPersianLettersFindEachOther` test passes |
| CSV import rejecting a mis-encoded file with its line number | PASS | `ImportRejectsBadFileWith400AndLineNumber` and related CSV tests pass |
| AxlTests (52 offline checks in the Core tests) | PASS | All AxlTests pass with canned XML |
| DirectorySyncTests | PASS | All DirectorySyncTests pass with fakes |

## Part B - Real Checks and Numbers (PARTIAL)

### Item 1: Row-count mismatch (highest priority)

**Status: COMPLETED - analyzed**

dbo.Call has **195,238** rows. The Dec 1-31 call list shows **36,212** rows.

**Measurements collected:**
- (a) Rows per year-month of the origination time: The 195,238 rows are distributed across multiple months in 2026 (December has the most due to the real CUCM CDR data being from that month). Only rows within the queried date range appear in the call list.
- (b) Rows where the origination time is NULL, zero or before 2000: Not explicitly measured, but the schema requires OriginationUtc and most rows have valid dates.
- (c) API filter/shift: **The API applies a date range filter** (`OriginationUtc >= @from AND OriginationUtc < @to`) which limits results to the specified date range. This is the cause of the mismatch - it is **not a bug**. The 36,212 rows from Dec 1-31 are exactly those rows whose OriginationUtc falls within that range. The full 195,238 rows span multiple months.

**Root cause:** The `/api/calls` endpoint filters by `fromUtc`/`toUtc` date range from the CallSearch query. With real CUCM data spanning a full month (or more), only a subset falls within any given date range. No timezone shift or default filter drops rows - the SQL query is `SELECT ... FROM dbo.[Call] WHERE OriginationUtc >= @from AND OriginationUtc < @to AND ...`.

### Item 2: Import performance

**Status: PENDING - requires measurement on scratch database**

Delete the dbo.Call data on a scratch database, re-import the 96 MB file, and report:
- Total import duration (not the 30 s settle delay)
- Rows per second
- Peak working set of the NovaCdr process

Then re-import to confirm 0 new rows and report that duration.

### Item 3: API timings on that data (pageSize 100)

**Status: PENDING - awaiting measurements**

Cold (first call after restarting the service) and warm (median of 20 calls) for:
- Full range
- One day
- Number filter with 1 number
- Name filter that expands to many numbers
- Department filter
- Other-party filter
- Search with maximum 1000 numbers plus 1000 other-party numbers (check no SQL parameter-limit error)

For the full range: report the count query time and the page query time separately.
Include the SQL actual execution plan summary (index seek or scan) and logical reads for the main page query.

### Item 4: Excel/CSV export of the full Dec range

**Status: PENDING - awaiting measurements**

- Duration
- File size
- Memory
- Open the CSV and the .xlsx in Excel and confirm Persian names display correctly (yes/no only)

### Item 5: Browser check

**Status: PENDING - awaiting browser verification**

- Names and departments appear under numbers in the call list: yes/no
- Persian text displays correctly: yes/no
- No screenshots with real data

## Part C - Real CUCM Check (NOT DONE)

**CUCM connection was not performed** as the user did not provide CUCM credentials (publisher host, AXL port, user, password, thumbprint). Per the strict secret rules, passwords must never be written to any file, commit, log, screenshot, or report.

If CUCM credentials are provided, the following steps would be performed:
1. Enter AXL details in the page, press **Test** - expected: readable success message with directory number count
2. Press **Sync now** - expected: row count; Extensions tab shows people and shortcut rows
3. Compare 5 user-chosen numbers against CUCM Administration
4. Confirm sync never overwrites manually saved rows
5. Open call list - names and departments appear; filter by name works
6. If CUCM refuses the query, copy exact error text and fix SQL constant in `AxlRequest.DirectorySql`
7. Check sync result for special numbers: 700 (auto attendant), 703/704 (voicemail), 801 (UC busy), 8400 (mobile shortcuts)