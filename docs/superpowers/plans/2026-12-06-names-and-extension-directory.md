# Names and Extension Directory Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Show names and departments next to numbers in the call list, let the admin filter by name or department, and fill the extension directory from CSV, by hand, and from CUCM (AXL).

**Architecture:** One SQL table `dbo.Extension` is the directory (person, shortcut, site, mobile, system). Names are looked up when calls are displayed, not stored in each call, so a correction shows on old calls at once and no re-apply button is needed. A name or department filter becomes a list of numbers that feeds the existing number filter. A separate AXL client in `NovaCdr.Core` fills the table on a schedule, below manual and CSV entries in precedence.

**Tech Stack:** .NET 8, Microsoft.Data.SqlClient 5.2.2, xunit 2.5.3. No new packages.

**Spec:** `docs/superpowers/specs/2026-12-05-cdr-reporting-design.md` (sections "Names and departments", "Forwarding-only DNs", "Mobile shortcuts"). Follows `docs/superpowers/plans/2026-12-05-cdr-import-and-call-list.md`, which is complete.

## Global Constraints

- Real names, numbers and CUCM addresses never go into the repository: tests use invented values only (numbers `301`, `302`, `400`, names such as "Test Person").
- Nothing organisation-specific as a default: no preset departments, kinds beyond the fixed list, hosts or numbers.
- Kinds are exactly: `person`, `shortcut`, `site`, `mobile`, `system`, `other`.
- Source rank: `manual` (3) > `csv` (2) > `axl` (1). A write never replaces a row of higher rank.
- SQL values travel as parameters; AXL password is protected like the connection string (`ISecretProtector`) and never returned by any endpoint.
- SQL tests use `SqlFact` and the `NovaCdrTest` LocalDB instance only. The AXL query on CUCM 15 is **unverified** until run on a real CUCM; tests use canned XML.
- Only `NovaCdr/`, `NovaCdr.Core/`, `NovaCdr.Tests/`, `NovaCdr.WebTests/` change. NovaEccPro is not touched or referenced.
- `Where` cap `CallQuery.MaxNumbers` rises from 200 to 1000 (a department can be large; SQL Server allows 2100 parameters).

## Review Focus

- A name or department filter that matches no extension returns an empty result, never all calls (an empty number list means "no filter" in `CallQuery`).
- CSV cells starting with `=`, `+`, `-`, `@` become formulas when the export is opened in Excel; the export neutralises them.
- A CSV with Persian digits, a BOM, a different column order, blank lines or a wrong header is accepted or rejected with a line number, never half-applied.
- A manual correction survives the next AXL sync and the next CSV import of lower rank.
- AXL returns the same DN many times (one row per device or user link); the directory gets one row per DN with a sensible name.
- A DN with no device and a forward-all destination becomes a `shortcut` with its destination, not a staff phone.
- An unreachable CUCM, a wrong password or a self-signed certificate gives a readable status message and leaves the directory unchanged.
- A name lookup for 500 rows with 4 numbers each stays within SQL parameter limits (chunked).

---

### Task 1: Extension table and store

**Files:**
- Modify: `NovaCdr.Core/Data/Schema.sql` (add `dbo.Extension`, idempotent like the existing tables)
- Create: `NovaCdr.Core/Data/Extension.cs` (the record, `ExtensionSource`, `ExtensionKinds`, `ExtensionRules`), `NovaCdr.Core/Data/SqlHelper.cs`, `NovaCdr.Core/Data/ExtensionStore.cs`, `NovaCdr.Tests/ExtensionStoreTests.cs`
- Modify: `NovaCdr.Core/Data/CallQuery.cs` (`MaxNumbers = 1000`)

**Interfaces:**
- Produces:
  - `enum ExtensionSource { Axl = 1, Csv = 2, Manual = 3 }`
  - `record Extension(string Dn, string Name, string Department, string Kind, string Label, string Destination, ExtensionSource Source)`; blank strings mean unknown. `Dn` ≤ 64, `Name` ≤ 200, `Department` ≤ 100, `Label` ≤ 200, `Destination` ≤ 64.
  - `record ExtensionFilter(string? Text, string? Department, string? Kind, int Page, int PageSize)`; `record ExtensionPage(int Total, IReadOnlyList<Extension> Rows)`
  - `class ExtensionStore(string connectionString)` with  
    `Task<int> UpsertAsync(IReadOnlyList<Extension> rows, CancellationToken ct)` (returns rows written; one transaction; applies the rank rule; over-long values throw `InvalidDataException`),  
    `Task<ExtensionPage> ListAsync(ExtensionFilter f, CancellationToken ct)` (ordered by Dn; `Text` matches Dn, Name or Label containing it; page size capped at 500),  
    `Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct)` (chunks of 500),  
    `Task<IReadOnlyList<string>> FindDnsAsync(string? nameContains, string? department, int max, CancellationToken ct)`,  
    `Task<bool> DeleteAsync(string dn, CancellationToken ct)`,  
    `Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct)` (distinct, non-blank, sorted).

- [ ] **Step 1: Write failing SQL tests** in `ExtensionStoreTests` (class fixture style of `CdrStoreTests`, own database per run):
  - `UpsertInsertsAndUpdates`: write `301` "Test Person"; write again with a new name at the same rank; `GetAsync(["301"])` shows the new name; count is 1.
  - `LowerRankNeverOverwrites`: manual `301` "Kept", then csv and axl writes for `301` → name still "Kept"; then a manual write replaces it.
  - `EqualRankReplaces` for csv over csv.
  - `GetChunksLargeRequests`: insert 1200 DNs, `GetAsync` of all 1200 returns 1200.
  - `FindByNameAndDepartment`: name contains "per" (case-insensitive) finds `301`; department "Sales" finds only its members; both given means both must match; none matches returns empty list; `max` caps the list.
  - `ListFiltersAndPages`; `DeleteRemovesRow`; `DepartmentsAreDistinctAndSorted`.
  - `OverLongValueThrowsAndStoresNothing`.
- [ ] **Step 2:** Run `dotnet test NovaCdr.Tests -c Release --filter ExtensionStoreTests`. Expected: fail to compile.
- [ ] **Step 3:** Add the table to `Schema.sql` (primary key `Dn`, `Source TINYINT`, `UpdatedUtc DATETIME2(0)`; index on `Department`) and implement `ExtensionStore`. Upsert through a `#temp` table and `MERGE`-free `UPDATE ... WHERE Source <= @rank` plus `INSERT ... WHERE NOT EXISTS`, inside one transaction with `UPDLOCK, HOLDLOCK` like `CdrStore.ImportAsync`.
- [ ] **Step 4:** Run the filter; expected all pass. Run the whole `NovaCdr.Tests`; expected no regressions (96 + new).
- [ ] **Step 5:** Commit `feat(cdr): extension directory store`.

### Task 2: CSV import and export

**Files:**
- Create: `NovaCdr.Core/Data/ExtensionCsv.cs` (namespace `NovaCdr.Core.Data`; a namespace or folder called `Directory` would hide `System.IO.Directory`), `NovaCdr.Tests/ExtensionCsvTests.cs`

**Interfaces:**
- Consumes: `Extension`, `ExtensionSource` from Task 1.
- Produces:
  - `static class ExtensionCsv`
  - `IReadOnlyList<Extension> Parse(TextReader reader, ExtensionSource source)` — header row by name, case-insensitive, columns `dn,name,department,kind,label,destination`; only `dn` required; unknown columns ignored; throws `CsvFormatException(int line, string message)` (a `FormatException`, message starts with `Line N: `).
  - `void Write(TextWriter writer, IEnumerable<Extension> rows)` — header `dn,name,department,kind,label,destination`, RFC 4180 quoting.

- [ ] **Step 1: Write failing tests** (no SQL):
  - `ParsesBasicFile`; `ColumnOrderDoesNotMatter`; `SkipsBlankLines`; `BomIsIgnored` (parse text starting with `﻿`).
  - `PersianAndArabicDigitsInDnBecomeLatin` (`۴۰۰` → `400`); `DnIsTrimmed`.
  - `MissingDnColumnThrowsWithLineOne`; `EmptyDnThrowsWithItsLine`; `UnknownKindThrowsWithItsLine`; `DuplicateDnThrowsWithBothLines`; `TooLongValueThrows`.
  - `KindIsLowerCasedAndBlankMeansOther`.
  - `QuotedCommasAndNewlinesRoundTrip`: `Write` then `Parse` returns equal rows.
  - `ExportNeutralisesFormulas`: a name `=SUM(A1)` is written as `'=SUM(A1)`; the same for `+`, `-`, `@`; a normal name is unchanged; `Parse` of the exported text strips one leading `'` only when the next character is one of `= + - @`.
  - `NothingIsReturnedWhenAnyLineIsBad`.
- [ ] **Step 2:** Run `--filter ExtensionCsvTests`; expected compile failure.
- [ ] **Step 3:** Implement with `Microsoft.VisualBasic.FileIO.TextFieldParser` as `CdrParser` does; rows are collected and returned only when all lines are valid.
- [ ] **Step 4:** Run; expected pass.
- [ ] **Step 5:** Commit `feat(cdr): extension CSV import and export`.

### Task 3: Names and filters in the call list

**Files:**
- Modify: `NovaCdr/Backend.cs` (add `IExtensionSource`, `SqlExtensionSource`), `NovaCdr/Api.cs`, `NovaCdr/CallRequest.cs`, `NovaCdr/wwwroot/{index.html,app.js}`, `NovaCdr.WebTests/TestHost.cs`
- Test: `NovaCdr.WebTests/ApiTests.cs`

**Interfaces:**
- Consumes: `ExtensionStore` (Task 1).
- Produces:
  - `interface IExtensionSource { Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct); Task<IReadOnlyList<string>> FindDnsAsync(string? name, string? department, int max, CancellationToken ct); Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct); }` with `SqlExtensionSource(StoreProvider)` (add `StoreProvider.GetExtensionsAsync` returning an `ExtensionStore` for the same connection) and a `FakeExtensions` in `TestHost`.
  - `AppServices` gains `IExtensionSource Extensions` (after `Calls`); every place that builds it is updated.
  - `/api/calls` accepts `name` and `department`; rows gain `callingName`, `callingDepartment`, `calledName`, `calledDepartment`, `originalCalledName`, `redirectName`, `kind` of the final called number (blank when unknown).
  - `GET /api/departments` (session required) → `["Sales", ...]`.

- [ ] **Step 1: Write failing tests** in `ApiTests`:
  - `RowsCarryNamesAndDepartments`: fake knows `301` = "Test Person"/"Sales"; the row for `301 → 302` shows calling name and department, called blank.
  - `NameFilterBecomesNumbers`: `name=per` with fake matching `301` and `305` → `LastQuery.Numbers` is `["301","305"]`.
  - `DepartmentAndNumberCombineAsEither`: `department=Sales&number=400` → numbers are the union.
  - `NoMatchingExtensionGivesEmptyResultWithoutSearching`: `name=nobody` → `rows` empty, `total` 0, `Calls.LastQuery` is null.
  - `MoreThanThousandMatchesIs400WithMessage` (fake returns 1001 DNs; message tells to narrow the filter).
  - `DepartmentsEndpointNeedsSession_401` and returns the list.
  - `NamesAreLookedUpOnceForAllRows`: the fake counts calls to `GetAsync`; one call per page.
- [ ] **Step 2:** Run `dotnet test NovaCdr.WebTests -c Release`; expected failures.
- [ ] **Step 3:** Implement. In the calls endpoint, resolve `name`/`department` first (`FindDnsAsync(..., CallQuery.MaxNumbers + 1)`), return the empty page when nothing matches, 400 when the cap is exceeded; merge the DNs into `Numbers` (distinct). After the search, `GetAsync` for the distinct calling/original/final/redirect numbers on the page. Page: two new inputs (name, department as a `<select>` filled from `/api/departments`) and name text in smaller type under the number in the From and Final columns (`textContent` only).
- [ ] **Step 4:** Run WebTests; expected all pass (60 + new). Check the page in a browser with the fake host.
- [ ] **Step 5:** Commit `feat(cdr): names and departments in the call list`.

### Task 4: Extensions API and page

**Files:**
- Modify: `NovaCdr/Api.cs`, `NovaCdr/Backend.cs`, `NovaCdr/wwwroot/{index.html,app.js,styles.css}`, `NovaCdr.WebTests/TestHost.cs`
- Test: `NovaCdr.WebTests/ExtensionApiTests.cs`

**Interfaces:**
- Consumes: `ExtensionStore`, `ExtensionCsv`.
- Produces: `IExtensionSource` gains `ListAsync(ExtensionFilter, ct)`, `UpsertAsync(rows, ct)`, `DeleteAsync(dn, ct)`. Endpoints (all need a session, state-changing ones need JSON or CSV content type):
  - `GET /api/extensions?text=&department=&kind=&page=&pageSize=` → `{total, page, pageSize, rows:[Extension]}`
  - `PUT /api/extensions/{dn}` body `{name, department, kind, label, destination}` → stored with source `manual`
  - `DELETE /api/extensions/{dn}` → 204 (404 when absent)
  - `POST /api/extensions/import` body = CSV text (`text/csv`), up to 5 MB → `{imported}`; stored with source `csv`; a bad file gives 400 with the line number and stores nothing
  - `GET /api/extensions.csv` → the full directory as a download

- [ ] **Step 1: Write failing tests** (`ExtensionApiTests`, fake source holding rows in memory):
  - each endpoint without a session is 401; `PUT` with an unknown kind is 400; `PUT` with `dn` longer than 64 is 400.
  - `PutStoresAsManual`; `DeleteMissingIs404`.
  - `ImportAppliesGoodFileAsCsv`; `ImportRejectsBadFileWith400AndLineNumber` (nothing stored); `ImportWithWrongContentTypeIs415`; `ImportAbove5MbIs413`.
  - `ExportDownloadsCsvWithAttachmentHeader` and `ExportNeutralisesFormulas`.
  - `OrdinaryPostsStillLimitedTo64Kb` (login with a 100 KB body is rejected).
- [ ] **Step 2:** Run; expected failures.
- [ ] **Step 3:** Implement. Raise the body limit only for the import route with `IHttpMaxRequestBodySizeFeature`. Page: an "Extensions" tab with a filter row, a table with Edit/Delete, an add/edit form, "Import CSV" (file input read with `FileReader` as text and posted) and "Export CSV" link. All text via `textContent`.
- [ ] **Step 4:** Run WebTests; expected pass. Look at the page in a browser.
- [ ] **Step 5:** Commit `feat(cdr): extension directory page`.

### Task 5: AXL client and directory mapping

**Files:**
- Create: `NovaCdr.Core/Cucm/AxlClient.cs`, `NovaCdr.Core/Cucm/DirectoryMapper.cs` (namespace `NovaCdr.Core.Cucm`), `NovaCdr.Tests/AxlTests.cs`

**Interfaces:**
- Produces:
  - `record AxlSettings(string Host, int Port, string Version, string User, string Password, string TrustedThumbprint)`; defaults `Port 8443`, `Version "15.0"`.
  - `record AxlDirectoryRow(string Dn, string AlertingName, string Description, string Display, string Label, string FirstName, string LastName, bool HasDevice, string ForwardAll)`
  - `static class AxlRequest { string Sql; string Build(string version, string sql); }` — the SOAP envelope for `executeSQLQuery`.
  - `static class AxlResponse { IReadOnlyList<AxlDirectoryRow> Parse(string xml); string? FaultOf(string xml); }`
  - `class AxlClient(HttpMessageHandler? handler = null)` with `Task<IReadOnlyList<AxlDirectoryRow>> QueryDirectoryAsync(AxlSettings s, CancellationToken ct)` and `Task<string> TestAsync(AxlSettings s, CancellationToken ct)` (a readable message); throws `AxlException(string message)` for faults and network errors.
  - `static class DirectoryMapper { IReadOnlyList<Extension> ToExtensions(IEnumerable<AxlDirectoryRow> rows); }`

- [ ] **Step 1: Write failing tests** (no SQL, canned XML, a fake `HttpMessageHandler`):
  - `BuildsEnvelopeWithVersionAndEscapedSql` (the SQL contains `<` and `&`).
  - `ParsesRowsAndEmptyElements`; `ParsesFaultString` (AXL error, and a body that is not XML).
  - `ClientSendsSoapActionBasicAuthAndUrl` (`https://host:8443/axl/`, header `SOAPAction: CUCM:DB ver=15.0 executeSQLQuery`).
  - `HttpErrorBecomesReadableAxlException` (401 → message mentions the user name or password, never the password itself); `ConnectionFailureBecomesAxlException`.
  - `MapperMergesRowsOfOneDn`: three rows for `301` (one with a device, one with a user "Test"/"Person") → one extension, name "Test Person", kind `person`.
  - `MapperNamePrecedence`: first+last, else display, else alerting name, else description, else blank.
  - `MapperTurnsDeviceLessForwardedDnIntoShortcut`: no device, `ForwardAll` `0912000000` → kind `shortcut`, destination set, name from description or label.
  - `MapperIgnoresBlankDnAndSetsAxlSource`.
- [ ] **Step 2:** Run `--filter AxlTests`; expected compile failure.
- [ ] **Step 3:** Implement. Default SQL (a constant `AxlRequest.DirectorySql`), to be verified on CUCM 15:  
  `SELECT n.dnorpattern, n.alertingname, n.description, m.display, m.label, e.firstname, e.lastname, CASE WHEN m.fkdevice IS NULL THEN 0 ELSE 1 END AS hasdevice, c.cfadestination FROM numplan n LEFT JOIN devicenumplanmap m ON m.fknumplan = n.pkid LEFT JOIN endusernumplanmap um ON um.fknumplan = n.pkid LEFT JOIN enduser e ON e.pkid = um.fkenduser LEFT JOIN callforwarddynamic c ON c.fknumplan = n.pkid WHERE n.tkpatternusage = 2`  
  Certificate rule: when `TrustedThumbprint` is set, accept the server certificate only if its SHA-1 thumbprint matches; otherwise use normal validation. Never accept every certificate. Password only goes into the Authorization header.
- [ ] **Step 4:** Run; expected pass.
- [ ] **Step 5:** Commit `feat(cdr): CUCM AXL directory client`.

### Task 6: Scheduled AXL sync, settings and page

**Files:**
- Modify: `NovaCdr/AppSettings.cs` (`Axl` section), `NovaCdr/Backend.cs` (`DirectorySync`, `DirectorySyncService`), `NovaCdr/Api.cs`, `NovaCdr/Program.cs`, `NovaCdr/wwwroot/{index.html,app.js}`, `NovaCdr/README.md`
- Test: `NovaCdr.WebTests/DirectorySyncTests.cs`

**Interfaces:**
- Consumes: `AxlClient`, `DirectoryMapper`, `ExtensionStore`, `SettingsStore`, `ISecretProtector`.
- Produces:
  - `AxlConfig` in `AppSettings`: `Host, Port, Version, User, PasswordProtected, TrustedThumbprint, SyncMinutes` (0 = off, default 0); password never serialised in clear and never returned by an endpoint.
  - `class DirectorySync(Func<AxlSettings?> settings, Func<CancellationToken, Task<IReadOnlyList<AxlDirectoryRow>>> query, Func<IReadOnlyList<Extension>, CancellationToken, Task<int>> save, TimeProvider clock)` with `Task<SyncOutcome> RunAsync(CancellationToken ct)` (one run at a time; errors recorded, never thrown) and `SyncStatus Status`.
  - Endpoints (session required): `GET /api/axl` (settings without password, plus `hasPassword`, last sync status), `PUT /api/axl` (empty password keeps the stored one), `POST /api/axl/test` (uses typed values, returns `{ok, message}`), `POST /api/axl/sync` (runs now, returns the outcome). `/api/status` gains `directory: {lastSync, rows, error}`.
  - `DirectorySyncService : BackgroundService` runs every `SyncMinutes` when above 0.

- [ ] **Step 1: Write failing tests** (`DirectorySyncTests`, fakes only):
  - `SyncSavesMappedRowsAndRecordsCount`; `FailureIsRecordedAndNothingSaved`; `RunsNeverOverlap`; `NotConfiguredDoesNothingAndSaysSo`.
  - `PutAxlStoresPasswordProtectedAndGetNeverReturnsIt`; `EmptyPasswordKeepsTheOldOne`; `BadPortIs400`; `AxlEndpointsNeedASession`.
  - `TestUsesTypedValues`; `SyncNowReturnsOutcome`.
- [ ] **Step 2:** Run; expected failures.
- [ ] **Step 3:** Implement and add the AXL form (host, port, version, user, password, thumbprint, interval, Test, Save, Sync now) to the Extensions tab. Add a README section: the AXL user needs only the *Standard AXL Read Only API Access* role; how to find the certificate thumbprint; that the sync never overwrites manual or CSV entries.
- [ ] **Step 4:** Run all three test projects. Expected: NovaCdr.Tests all pass with 0 skipped, NovaCdr.WebTests all pass, NovaEccPro.Tests 97.
- [ ] **Step 5:** Commit `feat(cdr): scheduled CUCM directory sync`.

### Task 7: Check on a real CUCM (owner, no code)

- [ ] **Step 1:** In the page, enter the AXL details, press **Test**. Expected: a readable success message.
- [ ] **Step 2:** Press **Sync now**. Expected: a row count; the Extensions tab shows people and, for device-less forwarded DNs, `shortcut` rows with destinations.
- [ ] **Step 3:** If the query is refused (a table or column name differs on this CUCM version), send the exact error; the SQL constant is the only thing to change.
- [ ] **Step 4:** Open the call list; names and departments appear; filter by a department.
