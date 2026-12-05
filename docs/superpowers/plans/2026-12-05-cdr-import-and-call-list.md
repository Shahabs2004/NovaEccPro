# NOVA CDR Reports, Plan 1: Import and Call List

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** CDR files dropped into a folder are imported into SQL Server, and an admin can list and filter one number's calls by Jalali or Gregorian date range.

**Architecture:** A platform-neutral library `NovaCdr.Core` holds parsing, time, numbering and SQL access. `NovaCdr` is a Kestrel Windows service hosting the importer and a small dashboard. NovaEccPro is not modified.

**Tech Stack:** .NET 8, Microsoft.Data.SqlClient 5.2.2, xunit 2.5.3, plain HTML/JS dashboard.

**Spec:** `docs/superpowers/specs/2026-12-05-cdr-reporting-design.md`

## Later plans (not in this one)
2. Names, departments, shortcut directory, sites, mobile shortcuts, AXL (introduces `NovaEcc.Shared`).
3. Rankings, usage reports, Excel export.
4. Persian language and RTL, first-run setup page, loss detection, retention, service installer.

## Global Constraints
- `NovaCdr.Core` and its tests target `net8.0`; `NovaCdr` targets `net8.0-windows`.
- Existing NovaEccPro build and tests keep passing.
- No organization-specific defaults: system numbers and devices empty, calendar `Gregorian`, time zone = server's, internal max digits `5`, outside prefixes empty.
- Times stored as UTC.
- No default password. Every data endpoint requires the admin session.
- Duplicate key: (`globalCallId_ClusterID`, `pkid`). Database name `NovaCdr`.
- Test data is invented: no real numbers, names or CDR rows in the repo.

## Review Focus
1. A file still being uploaded: it is left alone until its size is unchanged for the settle time (Task 5).
2. The same file delivered twice: zero new rows, no failure (Task 4).
3. A truncated or non-CDR file: moved to `failed`, nothing partially imported (Task 5).
4. Persian names or quoted commas in fields: parsed intact (Task 1).
5. A search ending on the last day of a Jalali leap year (30 Esfand): includes that whole day (Task 2).

---

### Task 1: Core project and CDR parser
**Files:** Create `NovaCdr.Core/NovaCdr.Core.csproj`, `NovaCdr.Core/Cdr/CdrRecord.cs`, `NovaCdr.Core/Cdr/CdrParser.cs`, `NovaCdr.Tests/NovaCdr.Tests.csproj`, `NovaCdr.Tests/CdrParserTests.cs`, `NovaCdr.Tests/Sample.cs`

**Produces:**
- `record CdrRecord(string ClusterId, string Pkid, int CallManagerId, long CallId, DateTime OriginationUtc, DateTime? ConnectUtc, DateTime DisconnectUtc, int DurationSeconds, string Calling, string OriginalCalled, string FinalCalled, string LastRedirect, string CallingUser, string CalledUser, string OrigDevice, string DestDevice, int OrigCause, int DestCause, int LastRedirectReason, string HuntPilot)`
- `static IReadOnlyList<CdrRecord> CdrParser.Parse(TextReader reader)`; throws `CdrFormatException(int line, string message)`.
- `static string Sample.Csv(params Dictionary<string,string>[] rows)`: header plus rows with invented defaults.

- [ ] **Step 1: Write failing tests**
  - `ReadsColumnsByName_InAnyOrder`: shuffled header gives the same record.
  - `SkipsDataTypeRow`: second line starting `INTEGER,INTEGER` yields no record.
  - `ConnectZeroMeansUnanswered`: `dateTimeConnect=0` gives `ConnectUtc == null`.
  - `EpochIsUtc`: `dateTimeOrigination=1796439660` gives `2026-12-05 03:01:00Z`.
  - `BackslashSpaceUserIsEmpty`: user `\ ` gives `""`.
  - `QuotedCommaAndPersianSurvive`: `"رضایی, علی"` is returned exactly.
  - `IgnoresNonCdrRows`: `cdrRecordType=2` is skipped.
  - `ShortRow_Throws` with the line number; `MissingRequiredColumn_Throws` (no `pkid`).
- [ ] **Step 2:** `dotnet test NovaCdr.Tests`; expect build failure.
- [ ] **Step 3:** Implement. Use `Microsoft.VisualBasic.FileIO.TextFieldParser` for quoting.
- [ ] **Step 4:** `dotnet test NovaCdr.Tests`; all pass.
- [ ] **Step 5:** Commit `feat(cdr): parse CUCM CDR files`.

### Task 2: Time zone and calendar
**Files:** Create `NovaCdr.Core/Time/ReportClock.cs`, `NovaCdr.Tests/ReportClockTests.cs`

**Produces:** `enum CalendarKind { Gregorian, Jalali }`; `ReportClock(TimeZoneInfo zone, CalendarKind calendar)` with `string Format(DateTime utc)` (`yyyy/MM/dd HH:mm:ss`) and `(DateTime FromUtc, DateTime ToUtcExclusive) DayRange(string from, string to)`; invalid input throws `FormatException`.

- [ ] **Step 1: Failing tests** (zone `Asia/Tehran`)
  - `FormatsJalali`: `2026-12-05 03:01:00Z` gives `1405/09/14 06:31:00`.
  - `DayRangeIsLocalMidnight`: `1405/09/14` to same gives `2026-12-04 20:30Z`, `2026-12-05 20:30Z`.
  - `IncludesLeapDay`: `1403/12/30` is accepted and its range spans 24 hours.
  - `RejectsInvalidDay`: `1404/12/30` throws.
  - `AcceptsPersianDigits`: `۱۴۰۵/۰۹/۱۴` equals the Latin form.
  - `HandlesDaylightSaving`: Gregorian, `Europe/London`, `2026/03/29` spans 23 hours.
  - `RejectsReversedRange`.
- [ ] **Step 2:** Run; expect failure.
- [ ] **Step 3:** Implement with `PersianCalendar` / `GregorianCalendar`; if local midnight does not exist, use the first valid time after it.
- [ ] **Step 4:** Run; pass.
- [ ] **Step 5:** Commit `feat(cdr): time zone and calendar support`.

### Task 3: Numbering and classification
**Files:** Create `NovaCdr.Core/Numbering/NumberingSettings.cs`, `NovaCdr.Core/Numbering/CallClassifier.cs`, `NovaCdr.Tests/CallClassifierTests.cs`

**Consumes:** `CdrRecord`.
**Produces:** `class NumberingSettings { int InternalMaxDigits = 5; List<string> OutsidePrefixes; List<string> SystemNumbers; List<string> SystemDevicePatterns; }`; `enum Direction { Internal, Incoming, Outgoing, Other }`; `Direction CallClassifier.GetDirection(string calling, string finalCalled)`; `bool IsSystemAttempt(CdrRecord r)`; `bool IsForwarded(CdrRecord r)`; `bool IsConference(CdrRecord r)`; `IReadOnlyList<string> SearchForms(string typed)`.

- [ ] **Step 1: Failing tests** (invented numbers)
  - `301→302` Internal; `301→09120000000` Outgoing; `09120000000→301` Incoming; two long numbers Other.
  - `SystemAttempt`: calling in `SystemNumbers` and `ConnectUtc == null` or duration 0 is true; same with empty settings is false.
  - `Forwarded`: original differs from final and `LastRedirectReason != 0`.
  - `Conference`: final starts with `b` followed by digits.
  - `SearchForms_StripsPrefix`: prefixes `["0"]`, typed `009120000000` returns it and `09120000000`.
  - `InternalNumberIsNeverStripped`: typed `0301` with max 5 stays `0301` only.
- [ ] **Step 2:** Run; fail.
- [ ] **Step 3:** Implement; device patterns support a trailing `*`; strip prefixes only when the result is longer than `InternalMaxDigits`.
- [ ] **Step 4:** Run; pass.
- [ ] **Step 5:** Commit `feat(cdr): call classification`.

### Task 4: Database and idempotent import
**Files:** Create `NovaCdr.Core/Data/Schema.sql` (embedded), `NovaCdr.Core/Data/CdrStore.cs`, `NovaCdr.Tests/SqlFactAttribute.cs`, `NovaCdr.Tests/CdrStoreTests.cs`

**Produces:** `CdrStore(string connectionString)`; `Task EnsureSchemaAsync(CancellationToken)`; `Task<ImportResult> ImportAsync(string fileName, IReadOnlyList<CdrRecord> records, CancellationToken)`; `record ImportResult(int Inserted, int Duplicates)`.

Tables: `dbo.Call` (all `CdrRecord` fields, `ImportFileId`, unique index on `ClusterId, Pkid`; indexes on `OriginationUtc`, and on `Calling`, `OriginalCalled`, `FinalCalled`, `LastRedirect` each with `OriginationUtc`); `dbo.ImportFile` (`Id, Name, ImportedUtc, Inserted, Duplicates`).

- [ ] **Step 1: Failing tests.** `SqlFact` skips unless `NOVACDR_TEST_SQL` is set; each test uses a new database and drops it.
  - `ImportsRows`: 3 records give `(3,0)`.
  - `SameFileTwice_AddsNothing`: second gives `(0,3)`, count stays 3.
  - `DuplicateInsideOneFile_CountedOnce`.
  - `FailureRollsBack`: an over-length field in row 2 throws and the count stays 0.
  - `EnsureSchemaTwice_Succeeds`.
- [ ] **Step 2:** Run with a SQL Server; fail.
- [ ] **Step 3:** Implement: `SqlBulkCopy` into a temp table, then insert non-existing, all in one transaction.
- [ ] **Step 4:** Run; pass, none skipped.
- [ ] **Step 5:** Commit `feat(cdr): SQL storage`.

### Task 5: Folder importer
**Files:** Create `NovaCdr.Core/Import/FolderImporter.cs`, `NovaCdr.Tests/FolderImporterTests.cs`

**Consumes:** `CdrParser.Parse`, `CdrStore.ImportAsync`.
**Produces:** `record ImportFolders(string Incoming, string Archive, string Failed)`; `FolderImporter(ImportFolders folders, Func<string, IReadOnlyList<CdrRecord>, CancellationToken, Task<ImportResult>> save, TimeSpan settle, TimeProvider clock)`; `Task<ScanResult> ScanOnceAsync(CancellationToken)`; `record ScanResult(int Imported, int Failed, int Waiting)`.

- [ ] **Step 1: Failing tests** (temporary folders, fake `save` and clock)
  - `GrowingFileWaits`; `SettledFileImportedAndArchived` (under `Archive/yyyy-MM-dd/`).
  - `BadFileMovesToFailed_WithErrorTextFile`; `save` is not called.
  - `DatabaseDown_LeavesFileInIncoming` (`save` throws `SqlException`-like `DbException`).
  - `CmrFileArchivedNotParsed` (name starts `cmr_`).
  - `SameNameInArchive_IsNotOverwritten`.
  - `LockedFile_Waits`.
- [ ] **Step 2:** Run; fail.
- [ ] **Step 3:** Implement; open with `FileShare.None` to detect writers.
- [ ] **Step 4:** Run; pass.
- [ ] **Step 5:** Commit `feat(cdr): folder importer`.

### Task 6: Call search
**Files:** Create `NovaCdr.Core/Data/CallQuery.cs`; modify `CdrStore.cs`; create `NovaCdr.Tests/CallSearchTests.cs`

**Consumes:** Tasks 2 to 4.
**Produces:** `record CallQuery(DateTime FromUtc, DateTime ToUtcExclusive, IReadOnlyList<string> Numbers, IReadOnlyList<string> OtherNumbers, Direction? Direction, bool? Answered, int? MinSeconds, int? MaxSeconds, bool IncludeSystemAttempts, int Page, int PageSize)`; `Task<CallPage> SearchAsync(CallQuery q, NumberingSettings n, CancellationToken)`; `record CallPage(int Total, IReadOnlyList<CdrRecord> Rows)`.

- [ ] **Step 1: Failing SQL tests**
  - `FindsMadeReceivedAndForwarded`: number matches `Calling`, `OriginalCalled`, `FinalCalled` or `LastRedirect`.
  - `RangeEndIsExclusive`.
  - `UnansweredMeansNoConnectTime`: a connected 0-second call is answered.
  - `SystemAttemptsHiddenByDefault`.
  - `DirectionFilterAppliesBeforePaging`: `Total` counts all matches.
  - `NumberWithQuoteCharacter_IsTreatedAsText`.
  - `PageSizeCappedAt500`.
- [ ] **Step 2:** Run; fail.
- [ ] **Step 3:** Implement with parameterised SQL, newest first; direction is computed in SQL from lengths so settings changes apply to old rows.
- [ ] **Step 4:** Run; pass.
- [ ] **Step 5:** Commit `feat(cdr): call search`.

### Task 7: Service, login and call list page
**Files:** Create `NovaCdr/NovaCdr.csproj`, `Program.cs`, `AppSettings.cs`, `AdminAuth.cs`, `ImportService.cs`, `Api.cs`, `wwwroot/{index.html,app.js,styles.css}`; `NovaCdr.WebTests/NovaCdr.WebTests.csproj` (`net8.0-windows`), `ApiTests.cs`

**Consumes:** everything above. Copy the PBKDF2 and cookie approach of `NovaEccPro/Web/DashboardAuth.cs`, without `DefaultPassword`.
**Produces:** settings in `%ProgramData%\NovaCdr\settings.json` (SQL connection, folders, port `8090`, time zone, calendar, `NumberingSettings`, password hash; the connection string protected with DPAPI). Endpoints: `POST /api/setup` (only while no hash, loopback only, password at least 10 characters), `POST /api/login`, `POST /api/logout`, `GET /api/calls`, `GET /api/status` (last files, failures).

- [ ] **Step 1: Failing tests** with `WebApplicationFactory`
  - `CallsWithoutSession_401`; `StatusWithoutSession_401`.
  - `SetupRejectedOnceSet_409`; `SetupFromRemoteAddress_403`; `ShortPassword_400`.
  - `BadDate_400` with a readable message.
  - `FiveWrongLogins_429`.
- [ ] **Step 2:** Run on Windows; fail.
- [ ] **Step 3:** Implement. `ImportService` calls `ScanOnceAsync` every 15 s (settle 30 s) and logs errors without stopping. Page: number, from, to, filters, paged table (date, from, dialled, final, direction, duration, answered, forwarded/conference marks), rows of one call ID grouped. Insert text with `textContent` only.
- [ ] **Step 4:** Run; pass. Start the app, drop an invented sample file into `Incoming`, and confirm it appears in the list.
- [ ] **Step 5:** Commit `feat(cdr): service and call list dashboard`.

### Task 8: CI and setup guide
**Files:** Modify `.github/workflows/ci.yml`; create `NovaCdr/README.md`

- [ ] **Step 1:** Add steps `dotnet test NovaCdr.Tests -c Release` and `dotnet test NovaCdr.WebTests -c Release`, with LocalDB started and `NOVACDR_TEST_SQL` set to it.
- [ ] **Step 2:** Write the guide: CUCM parameters "CDR Enabled Flag" and "CDR Log Calls With Zero Duration Flag"; adding the billing application server; Windows OpenSSH SFTP setup and how to confirm CUCM delivers; folder permissions.
- [ ] **Step 3:** Run all three test projects; all pass, no SQL tests skipped.
- [ ] **Step 4:** Commit `ci: test NOVA CDR`.
