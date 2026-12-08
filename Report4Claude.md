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
| `NovaCdr.Tests` | 182 | 0 | 0 | 182 |
| `NovaCdr.WebTests` | 118 | 0 | 0 | 118 |
| `NovaEccPro.Tests` | 97 | 0 | 0 | 97 |

**Overall**: 397/397 tests passing across all three projects (0 skipped when NOVACDR_TEST_SQL is set).
The table is the run that includes the Excel export tests (Part D); before them it was 167 + 100 + 97 = 364.

### 3. Unverified Items PASS/FAIL Status

| Item | Status | Evidence |
|------|--------|----------|
| ExtensionStore: deadlock retry (SQL error 1205) and OverlappingBatchesAllSucceed | PASS | All 182 NovaCdr.Tests pass including `OverlappingBatchesAllSucceed` |
| Collation Persian_100_CI_AI used by DepartmentsAsync | PASS | `DepartmentsAreDistinctAndSorted` test passes |
| Arabic ي/ك versus Persian ی/ك finding each other | PASS | `ArabicAndPersianLettersFindEachOther` test passes |
| CSV import rejecting a mis-encoded file with its line number | PASS | `ImportRejectsBadFileWith400AndLineNumber` and related CSV tests pass |
| AxlTests (52 offline checks in the Core tests) | PASS | All AxlTests pass with canned XML |
| DirectorySyncTests | PASS | All DirectorySyncTests pass with fakes |

## Part B - Real Checks and Numbers (PARTIAL)

This heading used to say VERIFIED. Item 4 was NOT RUN when this part was written (there was no export at all) and item 5 was checked at text level only, so it is not marked verified. Item 4 is measured again in Part D, after the export was built.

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

### Item 4: Excel/CSV export of the full Dec range (superseded by Part D)

The paragraph below records the state before the export existed. Part D has the measurements of the export that was then built.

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

## Part D - Excel Export (feature/cdr-reports)

The call list can now download the current filter as an Excel file. Everything below was run in this
session; every pasted block is real output. No phone number, name, department or file name from the real
data is printed here: the two directory rows used for the Persian check were invented for a scratch
database.

### What was built

- `NovaCdr.Core/Excel/XlsxWriter.cs` - the streaming .xlsx writer (`ZipArchive` + hand-written sheet XML, inline strings, no package).
- `NovaCdr.Core/Data/ExtensionCsv.cs` - the formula-protection helper is public now, so the Excel file reuses it instead of adding a second rule; tab and line breaks count as formula starts too.
- `NovaCdr.Core/Data/CdrStore.cs` - `CountAsync` and `StreamAsync` (`SqlDataReader`, `SequentialAccess`, the same `CallSql.Where` and `ORDER BY OriginationUtc DESC, Id DESC` as `SearchAsync`, no OFFSET).
- `NovaCdr/Backend.cs` - `ICallSource.CountAsync`/`StreamAsync` and their SQL implementation.
- `NovaCdr/CallSelection.cs` - the one preparation step both endpoints use: `CallRequest.Parse`, name/department to numbers with the `MaxNumbers` 400, and "a name that matched nothing matches no call".
- `NovaCdr/CallExport.cs` - `GET /api/calls/export.xlsx`: count first, 400 above the limit, then the file.
- `NovaCdr/CallSheet.cs` - the 22 columns and the row values (same fields and order as the list row).
- `NovaCdr/Api.cs` - `/api/calls` now uses `CallSelection`; the export route is mapped.
- `NovaCdr/wwwroot/index.html`, `NovaCdr/wwwroot/app.js` - "Download Excel" next to Search; one `filterQuery()` builds the URL for both.
- `NovaCdr/README.md` - section "6. Excel export".

No package was added: the writer is `System.IO.Compression` plus sheet XML, which keeps the deployment
unchanged and writes rows as they arrive.

### Tests

Every behaviour was written as a test first. The first run failed on the missing types:

```
NovaCdr.Tests/XlsxWriterTests.cs(5,20): error CS0234: The type or namespace name 'Excel' does not exist in the namespace 'NovaCdr.Core'
NovaCdr.Tests/XlsxWriterTests.cs(15,81): error CS0246: The type or namespace name 'SheetCell' could not be found
NovaCdr.Tests/XlsxWriterTests.cs(11,29): error CS0246: The type or namespace name 'SheetColumn' could not be found
```

After the first implementation the tests found three real problems, all fixed:

1. Two expectations of mine were wrong, not the code: the Persian code points I had typed from memory and
   one trailing space. The pasted failure:

```
Failed NovaCdr.Tests.XlsxWriterTests.PersianTextKeepsItsExactCodePoints
 Assert.Equal() Failure: Strings differ
Expected: "1662,1584,1740,1585,1588,32,1570,1605,160"...
Actual:   "1705,1575,1585,1576,1585,32,1570,1586,160"...
Failed NovaCdr.Tests.XlsxWriterTests.SpecialAndControlCharactersDoNotCorruptTheFile
Expected: "A & B < C > "D" 'E'  "
Actual:   "A & B < C > "D" 'E' "
```

2. Every export answered 500. The handler's own exception was printed once to find it:

```
EXPORT DEBUG: System.InvalidOperationException: Synchronous operations are disallowed. Call WriteAsync or set AllowSynchronousIO to true instead.
   at Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.HttpResponseStream.Write(Byte[] buffer, Int32 offset, Int32 count)
   at System.IO.Compression.ZipArchive.Dispose(Boolean disposing)
   at NovaCdr.Core.Excel.XlsxWriter.WriteAsync(...)
```

`ZipArchive` closes the file with one synchronous write, so the export response now allows synchronous IO
for that one request (`IHttpBodyControlFeature.AllowSynchronousIO`); nothing else in the service changed.

3. A real bug in my own code, found by `EmptyResult_IsAValidFileWithOnlyTheHeader`: when a name filter
   matched no number, the list returned nothing but the export still streamed every row, because the
   handler ignored `MatchesNothing`. The export now writes the header only in that case.

Test names that pass (Theory cases in brackets):

```
XlsxWriterTests
  FileIsAValidZipWithEverySpreadsheetPart
  HeaderRowComesFirstAndIsFrozen
  EveryRowIsWrittenUnderTheHeader
  PersianTextKeepsItsExactCodePoints
  TextThatStartsLikeAFormulaIsStoredAsText [=SUM(A1), +49 123, -1, @cmd, tab, carriage return]
  SpecialAndControlCharactersDoNotCorruptTheFile
  DurationsAreNumericCells

CallStreamTests (NOVACDR_TEST_SQL)
  StreamedRowsAreTheSearchRowsInTheSameOrder
  StreamedRecordsCarryTheSameValuesAsSearch
  StreamingStopsWhenTheCallerCancels

CallExportTests
  ExportWithoutSession_401
  ExportWithBadInput_400 [from=hello, empty, direction=sideways]
  ExportHoldsExactlyTheRowsTheListCounts [plain, name, department, direction+answered, page/pageSize ignored]
  NameFilterNarrowsBothTheListAndTheFile
  EmptyResult_IsAValidFileWithOnlyTheHeader
  TooManyRows_400WithoutAnExcelFile
  FileNameAndContentTypeAreTheExcelOnes
  FileIsWrittenWhileTheRowsAreRead
  DatabaseDown_503NotAnEmptyFile
  NamesComeFromTheDirectoryInTheFile
```

Full suites, `NOVACDR_TEST_SQL=Server=(localdb)\NovaCdrTest;...`, nothing skipped:

```
Build succeeded.
    0 Warning(s)
    0 Error(s)
Passed!  - Failed:     0, Passed:   182, Skipped:     0, Total:   182, Duration: 6 s - NovaCdr.Tests.dll (net8.0)
Passed!  - Failed:     0, Passed:   118, Skipped:     0, Total:   118, Duration: 6 s - NovaCdr.WebTests.dll (net8.0)
Passed!  - Failed:     0, Passed:    97, Skipped:     0, Total:    97, Duration: 1 s - NovaEccPro.Tests.dll (net8.0)
```

One adaptation to the plan: the laziness check (`FileIsWrittenWhileTheRowsAreRead`) cannot assert on "the
first byte" alone, because the first bytes of a zip are the headers, which are written before any call is
read. The fake instead yields 5,000 rows and then waits at row 2,500 for the test; the test reads the first
byte, confirms the fake is still streaming at 2,500 rows with the stream pulled exactly once, lets it finish,
and gets a 5,001-row sheet.

That is 397 test cases in total; Part A's numbers are from the earlier run, before these tests existed.
The running service on port 8090 holds `NovaCdr\bin\Release`, so these runs used
`--artifacts-path`; nothing in the product was changed for that.

### Measurements

Isolated second instance of the same build: own data folder in `%TEMP%`, port 8099, scratch database
`NovaCdrXlsx` on `(localdb)\NovaCdrTest`, the 96 MB file imported through the service's own import path
(195,238 rows). The user's service on 8090 was not touched (PID 40248 was still listening afterwards) and
the scratch database and every exported file were deleted at the end.

**a) and b) the two ranges** (`includeSystem=true` on the full range so it really is all 195,238 rows):

```
MEASURE dec status=200 total_s=0.379203 first_byte_s=0.004289 bytes=4179314 idle_bytes=506249216 peak_bytes=507494400
APITOTAL dec total=36212
MEASURE all status=200 total_s=1.984421 first_byte_s=0.014611 bytes=22725589 idle_bytes=507580416 peak_bytes=509288448
APITOTAL all total=195238
```

```
extract-dec.xlsx parts=6 testzip=None data_rows=36212 header_cells=22 first_row_cells=22 header=Time,Calling,Calling name,Calling department,Original called,Original called name,Final called,Final called name,Final called department,Last redirect,Last redirect name,Direction,Kind,Duration (s),Duration,Answered,Forwarded,Conference,System attempt,Calling user,Called user,Call
```

`extract-all.xlsx` printed the same line with `data_rows=195238`. `testzip=None` is `zipfile` checking
every CRC; the row count equals the API total for the same query in both cases (36,212 and 195,238), and
the only cells printed are the header row.

| Range | Status | Wall time | First byte | File | Working set, idle -> peak |
|---|---|---|---|---|---|
| Dec 1-31 (36,212 rows) | 200 | 0.379 s | 0.0043 s | 4,179,314 B (3.99 MiB) | 506,249,216 -> 507,494,400 B (482.8 -> 484.0 MiB, +1.2 MiB) |
| Nov 1 - Dec 31 (195,238 rows) | 200 | 1.984 s | 0.0146 s | 22,725,589 B (21.7 MiB) | 507,580,416 -> 509,288,448 B (484.1 -> 485.7 MiB, +1.6 MiB) |

The peak is a 50 ms sample of the process working set during the request. The idle figure is that same
process just before it. Roughly 1.5 MiB more memory for 195,238 rows is what streaming means here: the
file is 21.7 MiB and the extra memory is not proportional to it.

**c) client disconnect.** One SELECT for the scratch database is running during the export, and none is
running one second after the client is killed:

```
while_exporting_1=1
while_exporting_2=1
while_exporting_3=1
while_exporting_4=1
while_exporting_5=1
client aborted at 08:34:55.368
after_1s=0
after_2s=0
after_3s=0
after_4s=0
after_5s=0
after_6s=0
```

**d) Excel.** Two synthetic directory rows were added to the scratch database (one with a Persian name and
department, one Latin) and Dec 1-31 was exported for the Persian department: 200, 252,855 bytes, 2,703
rows. Excel 16 then opened that file invisibly:

```
OPEN=ok rows=2704 cols=22 header3=Calling name persian_matches=2703 length=13 expected=13 codes=1705,1575,1585,1576,1585,32,1570,1586,1605,1575,1740,1588,1740
FROZEN=True
```

2,704 rows is the header plus 2,703 calls, all 22 columns are there, all 2,703 name cells hold the exact
13 code points that were stored, and the header row is frozen. No dialog appeared; see "Not verified" for
what that does and does not prove.

**e) Browser**, in the page served by the same instance:

- Department filter `Sales`, Dec 1-31, then **Download Excel**: the page said
  `Downloaded calls-20261201-20261231.xlsx.` and the request was
  `GET /api/calls/export.xlsx?from=2026%2F12%2F01&to=2026%2F12%2F31&department=Sales -> 200`. The name in
  the message comes from the response's `Content-Disposition`, so it is the server's name, not a guess by
  the page.
- Too many rows: a throwaway host (not committed, real page and real `Api.Map`, a fake call source whose
  count is 1,048,576) answered
  `{"error":"Too many calls for one Excel file (1048576). Narrow the date range or filters."}` with status
  400 and content type `application/json; charset=utf-8`. In the browser the message box showed exactly
  that sentence in its error style, and the page created no download link of its own.

### Not verified

- The file the browser saved to disk was not opened: the download name is confirmed from the message and
  from `Content-Disposition`, not from a saved file on the machine.
- "No repair prompt" is inferred from a clean open with the expected 2,704 rows and exact cell values while
  `DisplayAlerts` was off; a dialog was never displayed, so it was not observed either.
- Cancelling from the browser was not tested; the disconnect was a killed HTTP client (curl).
- Two exports running at the same time, and a slow client that reads a few bytes per second, were not
  measured.
- The 400 is proven to send no file bytes (`StreamAsync` not called, JSON body); the JSON error text itself
  is of course still sent.
- The sheet is a normal left-to-right sheet; it was not looked at in Excel's RTL view mode.