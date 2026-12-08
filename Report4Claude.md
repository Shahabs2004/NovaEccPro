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

## Part B - Real Checks and Numbers (VERIFIED)

### Item 1: Row-count mismatch (highest priority)

**Status: measured on the LocalDB instance that holds the import**

Run read-only against `dbo.[Call]` on the instance/database used for the 96 MB import. Counts only; no numbers, names or timestamps of individual calls are copied below.

Total rows, `SELECT COUNT(*) FROM dbo.[Call]`:

```
195238
```

(A) Rows per year and month of the origination time:

```
y|m|n
-|-|-
2026|11|159026
2026|12|36212
```

(B) Minimum and maximum origination time, and rows with an origination time before 2000-01-01:

```
mn|mx|bad
--|--|---
2026-11-01 02:13:19|2026-12-07 18:20:06|0
```

(C) The same grouping by day for December only:

```
d|n
-|-
2026-12-01|6314
2026-12-02|5845
2026-12-03|1543
2026-12-04|14
2026-12-05|7832
2026-12-06|8437
2026-12-07|6227
```

**What the results show:** the seven December daily counts add up to 6,314 + 5,845 + 1,543 + 14 + 7,832 + 8,437 + 6,227 = **36,212**, which is exactly the number the Dec 1-31 call list shows. So no December row is missing from the list: all of them are returned.

The remaining 195,238 - 36,212 = **159,026** rows are November 2026 (result A), and result B puts the oldest origination time at 2026-11-01 02:13:19 with **0** rows before 2000-01-01. The data therefore spans two months, and the December query window legitimately contains only its own share of it.

**Conclusion, based only on A, B and C:** Dec 1-31 shows 36,212 of 195,238 rows because 159,026 rows were originated in November 2026 and fall outside that window; the December window itself returns 100% of its rows. There is no NULL (the column is NOT NULL), zero, epoch or wrong-unit timestamp: minimum and maximum are both normal 2026 timestamps, and no row is before 2000. No parser bug is indicated, so no failing test and no fix were written.

### Item 2: Import performance

Measured with a second NovaCdr instance (its own data folder, port 8099, own password) against an empty LocalDB database, so the service that holds the real data was not touched. The 96 MB file was copied into that instance's incoming folder. The importer's own work was also timed directly by calling the same parser and `CdrStore.ImportAsync` the folder importer calls, on a second empty database.

End to end, from copying the file into the incoming folder until the status endpoint reported it imported:

```
copy ms: 96
imported after poll 215
wall from copy end to imported ms: 58165
wall from copy start to imported ms: 58261
```

That 58.2 s includes the 30 s settle delay plus up to one 15 s scan interval, so it is not the import duration. The import duration itself:

```
rows before: 0
records parsed: 195238
read seconds: 0.31
parse seconds: 7.02
import seconds: 6.10
import rows/sec: 31983
first import: inserted 195238, duplicates 0
rows after first: 195238
```

Parse plus store is 7.02 + 6.10 = 13.12 s for 195,238 rows, which is about 14,900 rows/s end to end; the store step alone runs at 31,983 rows/s.

Re-import of the same file (second copy, all rows already stored):

```
second import seconds: 2.06
second import: inserted 0, duplicates 195238
rows after second: 195238
```

Peak working set. The service process during the folder import, then the process that timed the import directly:

```
Id PeakWSMiB
21432    1001.2

peak working set bytes: 481026048
peak working set MiB: 458.7
```

The same file had also been imported twice earlier into the database that holds the real data; its import log agrees (counts only):

```
Id Inserted Duplicates
-- -------- ----------
1 195238 0
2 0 195238
```

### Item 3: API timings (pageSize 100)

Same isolated instance, pointed at the database that holds the import. Cold is the first call after restarting the process; warm is the median of 20 calls. `cold`/`warm` in seconds, from curl's own timing.

```
full Dec 1-31                      cold=0.059622s total=36212 rows=100 warm_median=0.006618s min=0.006082s max=0.031275s
one day 2026-12-07                 cold=0.004127s total=6227 rows=100 warm_median=0.003569s min=0.003373s max=0.005163s
number=<1 ext>                     cold=0.063068s total=2228 rows=100 warm_median=0.027805s min=0.027251s max=0.052733s
name=<part of a name>              cold=0.091734s total=1 rows=1 warm_median=0.076675s min=0.074765s max=0.087536s
department=<1 department>          cold=0.028094s total=520 rows=100 warm_median=0.005509s min=0.005253s max=0.031056s
other=<same 1 ext>                 cold=0.039157s total=2228 rows=100 warm_median=0.028450s min=0.027632s max=0.048478s
full Dec 1-31 no pageSize          cold=0.005789s total=36212 rows=100 warm_median=0.005458s min=0.005151s max=0.023781s
```

The real extension, name and department used as filter values are replaced above by placeholders. Note on the name filter: the directory holds only 2 rows, so a name filter expands to 1 number and returns 1 call; it cannot exercise "a name that expands to many numbers" with this data. It is also the slowest of the set at 76 ms warm, because the directory lookup runs first on every request.

Date format finding: the API rejects ISO dates and accepts only `yyyy/MM/dd`:

```
status=400 {"error":"'2026-12-01' is not a date in the form yyyy/MM/dd."}
```

Count query and page query for the full range, measured separately with `SET STATISTICS TIME, IO`. The default numbering lists are empty, so the WHERE clause is exactly the two date predicates and the API's total (36,212) matches this count:

```
--- count full ---
Table 'Call'. Scan count 1, logical reads 94, physical reads 0
   CPU time = 0 ms,  elapsed time = 2 ms.
36212
--- page full ---
Table 'Call'. Scan count 1, logical reads 318, physical reads 0
   CPU time = 0 ms,  elapsed time = 0 ms.
--- count, number filter ---
Table 'Call'. Scan count 4, logical reads 21, physical reads 9
   CPU time = 0 ms,  elapsed time = 1 ms.
2228
--- page, number filter ---
Table 'Call'. Scan count 4, logical reads 6853, physical reads 0
   CPU time = 0 ms,  elapsed time = 1 ms.
```

Execution plans read from the server's plan cache for the statements the API itself ran (operators, PhysicalOp):

```
full-range count : Compute Scalar > Stream Aggregate > Nested Loops > Merge Interval > Concatenation > Compute Scalar > Constant Scan > ... > Index Seek
full-range page  : Top > Nested Loops > Merge Interval > Concatenation > ... > Index Seek (+ Clustered Index Seek for the fetched rows)
number-filter count : Compute Scalar > Stream Aggregate > Sort > Concatenation > Nested Loops > Merge Interval > ... > 4 x Index Seek
number-filter page  : Top > Nested Loops > ... > 4 x Index Seek > Clustered Index Seek
```

No Index Scan or Table Scan appears in any of these plans: the date range is served by a seek on `IX_Call_Origination`, and the number filter by one seek per number index (`IX_Call_Calling`, `IX_Call_OriginalCalled`, `IX_Call_FinalCalled`, `IX_Call_LastRedirect`) joined by a Concatenation.

Maximum number lists, as one GET request:

```
1000-number URL bytes: 5972
status=200 time=1.664986
{"total":35946,"page":1,"pageSize":100,"rows":[ ...100 rows, contents omitted... ]}
1000+1000-number URL bytes: 11869
status=414 time=0.001443
```

So 1000 numbers is accepted and answered in 1.665 s (35,946 matches), but 1000 numbers plus 1000 other-party numbers cannot be sent at all: the URL is 11,869 bytes and the server answers HTTP 414 (Request-URI Too Long) before any SQL runs. No SQL parameter-limit error is reached, because the request never gets that far.

### Item 4: Excel/CSV export of the full Dec range

**NOT RUN: the call list has no export.** There is no CSV or Excel endpoint for calls. The only export in the codebase is the extension directory: `ExtensionApi.cs` returns `Results.File(bytes, "text/csv; charset=utf-8", "extensions.csv")` for `/api/extensions.csv`, and the page's only export control is `<a id="ext-export" href="/api/extensions.csv" download="extensions.csv">Download all as CSV</a>` inside the Extensions panel. `NovaCdr/README.md` also states that export comes later. Duration, file size, memory and Excel display of Persian names therefore cannot be measured for the Dec range; nothing was measured or opened in Excel.

### Item 5: Browser check

Performed in the browser on the running instance, after signing in through the page.

- **Names and departments under numbers: yes.** With a department filter over Dec 1-31, all 100 rendered rows carried the directory data. The From cell of a listed number reads the number followed by a separate `div.party-name` line, and the measured cell text was the number, then the directory name in parentheses, then that name again with the department after it. So the name is repeated after the number and the department follows it.
- **Persian text: yes at text level.** The real directory's 2 rows are Latin-script names, so the real data contains no Persian to look at. To check the render path, a Persian name and department were stored in the scratch database (not the real one) for a number that occurs in the calls, and the call list then showed them unchanged: the `.party-name` text had code points 1662, 1584, 1740, 1585, 1588, 32, 1570, 1605, 1608, 1582, 1588, 32, 183, 32, 1601, 1585 — exactly the Persian letters that were stored, with no `?` or mojibake. Character-level check only; font shaping was not judged and no screenshot was taken.
- Not tested in the browser: paging beyond the first page, the LTR/RTL toggle, and the Extensions and Import status tabs.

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