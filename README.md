# NOVA ECC Pro

A professional, self-hosted **CUCM External Call Control (ECC) caller-name provider** for Windows.

It replaces the old PHP/IIIS approach: one .NET executable that runs either as a **Windows Service** or as a console app, serves its own HTTP endpoint through Kestrel, reads names from **SQL Server** and shows a live dashboard of every request and answer it produced.

---

## What it does

1. CUCM posts an XACML request to `http://<server>:<port>/ecc` for each call.
2. The app extracts the calling number (`urn:Cisco:uc:1.0:transformedcgpn`, falling back to `urn:Cisco:uc:1.0:callingnumber`).
3. It resolves the display name from SQL Server (or from TEST values).
4. It answers with `Decision=Permit` and a `<modify callingname="..."/>` obligation, so the phone shows the name. When no name is found it answers `Permit` with a plain `continue`: calls are never blocked.
5. Every request, its answer, timing and source address appear in the dashboard.

---

## CUCM compatibility

Built on the Cisco Unified Routing Rules Interface (CURRI), which is unchanged in Unified CM 15.0(1): XACML 2.0 route requests (`urn:oasis:names:tc:xacml:2.0:context:schema:os`) carrying `urn:Cisco:uc:1.0:callingnumber` / `transformedcgpn`, answered with `Permit` plus the `Policy:simplecontinue` obligation.

- Works with Unified CM 10.x, 11.5, 12.5, 14 and 15.0.x — including **15.0.1.14901-2** and its SU releases.
- CUCM sends `Content-type: text/xml; charset=ISO-8859-1`; the app replies in UTF-8 with an explicit XML declaration, so Persian/Arabic display names arrive intact.
- Element and attribute names are matched case-insensitively, as Cisco's CURRI samples and real CUCM payloads differ in casing.
- The External Call Control Profile accepts two URIs (active/standby) — point one at each server for redundancy.
- `HEAD` is answered with `200 OK` for CUCM health checks; `POST` is the route request.

---

## Listening address and port

The listen address comes from the registration code, not from the **Bind address** field. ECC checks each local IPv4 address against the code (MD5 of the address with the `NovaEccPro` salt) and listens on the matching address. When no address matches, it listens on `127.0.0.1`. When the matching address is not loopback, ECC also listens on `127.0.0.1` on the same port, so the Nova portal can reach ECC over loopback. The **Bind address** field in **SQL & Settings → Listening port & endpoint** and the `--bind` console option are saved, but they do not change the listen address.

Set the port in **SQL & Settings → Listening port & endpoint** (port, CUCM path), or override a console run with `--port 8443`. Saving a new port shows "restart required": restart the service (`--stop`, `--start`) or close and reopen the console app to apply it. The dashboard header always shows the port the process is actually bound to.

---

## Requirements

- Windows 10/11 or Windows Server 2016+
- .NET 10 runtime (or publish self-contained, see below)
- SQL Server 2016+ (Express / Standard / Enterprise), reachable from the app server
- Administrator rights only for **installing/uninstalling the service**

---

## Build and run

```bash
dotnet build -c Release
cd bin/Release/net10.0-windows
NovaEccPro.exe
```

Console mode prints the CUCM endpoint(s) it is serving and keeps the dashboard on `http://localhost:8080/`. Use `--port` to override the port for one run. `--bind` is accepted and saved, but it does not change the listen address.

Publish a self-contained, dependency-free folder:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -o publish
```

---

## Install as a Windows Service

```bash
NovaEccPro.exe --install      # create + start (elevated prompt required)
NovaEccPro.exe --uninstall    # stop + remove
NovaEccPro.exe --status       # show service state
```

You can also use the **Service** tab in the dashboard (start the app elevated). Service name `NovaEccPro`, display name `NOVA ECC Pro (CUCM Caller ID)`, automatic start, `LocalSystem` account, automatic restart on failure.

---

## Configuration

Settings live in `%ProgramData%\NovaEccPro\settings.json` (the folder falls back to `%LOCALAPPDATA%` when ProgramData is not writable). The SQL password is stored protected with Windows DPAPI (machine scope), never in plain text. All settings can be edited from the dashboard.

| Area | Settings |
|---|---|
| SQL Server | server, database, Windows/SQL auth, user, password, encrypt, trust certificate, connect timeout |
| Lookup | parameterised statement (`@number`), cache seconds, command timeout, SQL/TEST mode |
| Endpoint | HTTP port, bind address (saved only, does not set the listen address), ECC path |
| Security | ECC API key (`X-Api-Key`), dashboard token, CUCM address allow list (`10.7.7.*` supported) |
| TEST mode | test caller ID + display name |

`Port` and `EccPath` changes need a restart; everything else applies immediately. The listen address comes from the registration code, and ECC also listens on `127.0.0.1` for the Nova portal.

---

## Shared suite settings

NOVA ECC Pro reads a shared, non-secret file `suite.json` from the NOVA suite folder as a **fallback default** on first run only. The file is never required.

- Location: `%ProgramData%\NovaSuite\suite.json` (override with `NOVASUITE_DIR`).
- Keys used by ECC: `sqlServer`, `eccDatabase`, `encrypt`, `trustServerCertificate`.
- Precedence: the app's own saved `settings.json` > `suite.json` > built-in defaults (server `localhost`, database `PhoneBook`, encrypt `false`, trust certificate `true`).
- If `settings.json` already exists, `suite.json` is ignored completely.
- If a value is missing from `suite.json`, ECC keeps its own default. `trustServerCertificate` is applied only when the key is present.
- `suite.json` must not contain secrets. Passwords and SQL logins stay in the app's own protected storage.
- A missing, invalid or secret-containing file is ignored. The app keeps its old behaviour.
- On first run the chosen values are saved into `settings.json`. Later changes to `suite.json` do not change an already saved `settings.json`.
- When values are taken from `suite.json`, the console banner / log shows `Defaults from suite.json (<path>)`.

Example file:

```json
{
  "sqlServer": "SQL01",
  "eccDatabase": "PhoneBook",
  "encrypt": true,
  "trustServerCertificate": false
}
```

---

## First run: database creation

On startup (and from the **Create / verify database** button) the app:

1. connects to `master` and runs `CREATE DATABASE` when the configured database is missing,
2. creates `dbo.PhoneBook` with a unique index on `CallerNumber` when the table is missing.

```sql
dbo.PhoneBook
    Id            INT IDENTITY PRIMARY KEY
    CallerNumber  NVARCHAR(64)   NOT NULL   -- unique
    PhoneName     NVARCHAR(256)  NOT NULL
    UpdatedAt     DATETIME2(0)   NOT NULL   -- UTC
```

The SQL login therefore needs `dbcreator` (or `CREATE DATABASE`) once. If the app is not allowed to create databases, create it in advance and the app only adds the table.

---

## Routing decisions (full CURRI support)

The app implements every route-response option Unified CM supports:

| Decision | CIXML directive | What Unified CM does |
|---|---|---|
| **Permit** | `<continue>` | routes the call normally |
| **Permit** | `<continue><greeting identification="id"/><modify callingname="..." callingnumber="..." callednumber="..."/></continue>` | plays an announcement, rewrites caller name / numbers |
| **Permit** | `<divert><destination>2000</destination><reason>...</reason><resetCallHistory>resetLastHop</resetCallHistory><modify .../></divert>` | redirects to a number, hunt pilot, route pattern or `voicemail` |
| **Deny** | `<reject><announce identification="id"/><reason>...</reason></reject>` | rejects the call (fast busy), optional announcement + logged reason |

`Reset call history` supports `resetLastHop` and `resetAllHops`; `reason=chaperone` marks a divert target as a chaperone line. The obligation envelope uses `ObligationId="urn:cisco:xacml:policy-attribute"` with `AttributeId` `Policy:simplecontinue`, `Policy:divert` or `Policy:reject`, and `FulfillOn` matching the decision (Unified CM obeys the decision if a directive disagrees with it).

### Rules

Rules live in `dbo.CallRule` and are managed on the **Routing Rules** tab:

- **Match on**: calling number or called number.
- **Match type**: exact, prefix, wildcard (`*`, `?`) or regular expression.
- **Priority**: lowest number is evaluated first; the first enabled match wins.
- **Action**: permit, deny or divert (+ destination, reason, announcement id, call-history reset, optional calling-number rewrite).

When no rule matches, **Routing defaults → When no rule matches** decides (Permit or Deny). `Modify calling name` controls whether the phone book name is applied on permitted calls. Rules are cached for 15 seconds and invalidated on every rule change. A database or rule error never blocks a call: the app falls back to the configured default action.

Use **Import & Test → Simulate** to see the exact decision and XML for any caller/called pair before touching CUCM.

---

## Numbers database (CRUD)

The dashboard **Numbers DB** tab lists `dbo.PhoneBook` with search, paging (25 per page), add, edit and delete. Every change invalidates the in-memory name cache, so a renamed or deleted contact is reflected on the very next call. Validation: number ≤ 64 chars, name ≤ 256 chars, number must be unique (a duplicate answers "That caller number already exists in the phone book").

API: `GET /api/contacts?search=&page=1&pageSize=25`, `POST /api/contacts`, `PUT /api/contacts/{id}`, `DELETE /api/contacts/{id}`.

---

## Import

- **Dashboard → Import & Test**: choose a `.csv`/`.tsv`, click Import.
- **Command line**: `NovaEccPro.exe --import contacts.csv`

Format is two columns, `Number,Name`; a header row is optional and `Name,Number` is detected too. Existing numbers are updated, new ones inserted. A sample file is served at `/sample-contacts.csv`.

---

## CUCM configuration

1. **CallManager → Call Routing → External Call Control Profile** → Add New.
2. Primary URI: `http://<app-server>:8080/ecc` (any of the URLs shown on the dashboard).
3. Secondary URI: optional second server.
4. Routing Request Calling Search Space: as required by your dial plan.
5. Apply, then assign the profile to the relevant DN/translation pattern.

CUCM health checks use HTTP `HEAD`, which the app answers with `200 OK`. If you protect the endpoint with an API key, CUCM cannot send a header — use the IP allow list instead.

---

## CUCM Directory

NOVA ECC Pro can resolve called names from Cisco Unified Communications Manager (CUCM) directory sources in addition to the SQL phone book. This is configured under **SQL & Settings → CUCM Directory**.

### Sources

| Source | Protocol | Notes |
|---|---|---|
| PhoneBook (SQL) | SQL query | Existing phone book lookup |
| AXL | SOAP over HTTPS | Cisco AXL Web Service `executeSQLQuery` |
| UDS | HTTPS GET | Cisco User Directory API `/cucm-uds/users` |

Source priority is configurable: the first source that returns a name wins. Within a source, **Name field priority** determines which field to use (first non-empty wins).

### AXL

- POST to `https://{host}:{port}/axl/axl/{version}/executeSQLQuery`
- SOAPAction: `CUCM:DB ver={version} executeSQLQuery`
- Namespace: `http://www.cisco.com/AXL/API/{version}`
- The default query targets Unified CM 15 `numplan` joined with `devicenumplanmap`, `endusernumplanmap`, and `enduser`. Verified against live CUCM 15: DN 400 linked to enduser Shahab Sadeghi returns firstname="Shahab", lastname="Sadeghi".
- TLS validation: when a trusted thumbprint is configured, a certificate matching that thumbprint is accepted even if chain validation fails.
- AXL queries run only in the background (periodic refresh) or on demand via "Refresh now" / "Test AXL". Lookups always read the in-memory cache.
- The "Test AXL" button uses the freshly typed password and reports the real CUCM error.
- "Reset to default" restores the default AXL query.

### UDS

- GET `https://{host}:{port}/cucm-uds/users?number={URL-encoded}`
- UDS has its own port setting (falls back to AXL port if not configured).
- Matches all normalized forms on both sides (PhoneNormalizer.NormalizeCandidates).
- Single exact match only (phoneNumber/homeNumber/mobileNumber); ambiguous results rejected.
- JSON parsed first, then XML as fallback. First+last preferred, displayName fallback.
- "Test UDS" uses the freshly typed password and reports real errors.

### Name resolution

1. TransformedCalledNumber is used first (if present and different from CalledNumber).
2. PhoneBook checked for the original DID.
3. DID mappings applied (full DID → extension, normalized on both sides).
4. Remaining sources checked in `SourcePriority` order.
5. Within a source, `NameFieldPriority` determines the field.

### Name cleanup

An optional regex/replacement pair cleans resolved names after name field priority. Default: empty (no cleanup). Example: pattern `\s*@.*$` turns "Sadeghi @ IT(400)" into "Sadeghi". The "Resolve a number" tool shows both raw and cleaned values.

### Called name in the dashboard

The Overview and Live Requests tables show **CallingName → CalledName**. Called names are resolved after the CUCM response is sent (outside the request lock) via a bounded queue and a hosted background service. The column includes the called name in filters, `/api/lookup`, and Import & Test results.

### Send names to phones

When enabled, AXL/UDS names resolved for the called number are sent to phones as the caller name. Names come from the cache only; they never delay the CUCM response.

---

## Settings

| Setting | Description |
|---|---|
| AXL host/port/version/user/password | AXL Web Service connection |
| AXL query | Editable SQL SELECT (default provided) |
| AXL refresh interval | Seconds between background refreshes |
| UDS host/port/user/password | UDS API connection |
| TLS validate / trusted thumbprint | Certificate validation |
| Source priority | Comma-separated: PhoneBook, Axl, Uds |
| Name field priority | Comma-separated: FirstLast, AlertingName, Display, Description |
| Name format | `{FirstName} {LastName}` template |
| Name cleanup regex / replacement | Optional regex cleanup |
| DID mappings | `fullDID=extension` per line |
| Send called name to phone | When on, AXL/UDS names sent as caller name |

Passwords (AXL, UDS) are stored with Windows DPAPI (machine scope).

---

## Project layout

```
NovaEccPro/
  NovaEccPro.csproj      .NET 10 web app (Kestrel), exe icon
  Program.cs                 console / service / install / import entry points
  AppSettings.cs             settings model
  SettingsStore.cs           settings.json + DPAPI password protection
  ServiceManager.cs          sc.exe based install/uninstall/status
  FileLogger.cs              rolling file log
  Data/Database.cs           DB + schema creation, lookup, import, connection test
  Data/ContactsCsv.cs        tolerant CSV/TSV parser
  Web/EccHandler.cs          the CUCM endpoint, caching, security, request recording
  Web/Xacml.cs               XACML parsing + response builder
  Web/RequestLog.cs          rolling in-memory request history
  Web/SettingsDto.cs         dashboard settings model
  Web/ApiEndpoints.cs        dashboard API
  Web/CucmAxlClient.cs       AXL Web Service client
  Web/CucmUdsClient.cs       UDS API client
  Web/CucmDirectoryCache.cs  in-memory directory cache
  Web/CucmCalledNameResolver.cs  called/caller name resolution
  Web/CucmBackgroundService.cs   hosted background refresh + queue processor
  Web/CalledNameResolutionQueue.cs  bounded queue for post-response resolution
  wwwroot/                   dashboard UI + logo + sample CSV
  app.ico                    application icon
```

Logs: `%ProgramData%\NovaEccPro\logs\app-YYYYMMDD.log` (kept 30 days).

---

## Notes

- The app targets `net10.0-windows` because it uses DPAPI and the Windows Service host.
- HTTPS is not terminated by the app; keep the ECC endpoint on the management network, use the address allow list / API key, and place it behind a reverse proxy if TLS is required.
- `decision` is always `Permit` by design — this is a caller-name service, not a call blocker.
- AXL query tables/columns verified against live CUCM 15 for the linked-DN case. Unlinked DNs fall back to alertingname/display/description.

---

## Recent Changes

The following changes have been recently implemented and are reflected in the `main` branch:

- **UDS Timeout Increased**: Default UDS timeout raised from 10s to 30s to prevent resolution timeouts on CUCM directory lookups
- **Called Name Resolution**: Dashboard tables now display `CallerName → CalledName` format with "Unknown" fallback when resolution returns null
- **API Name Field**: API now returns raw `name` field instead of `DisplayName` fallback, enabling proper null display
- **Called Name Storage**: Called-name resolution stores null instead of number when no directory entry matches
- **UDS Warning Fix**: Fixed misleading "UDS response was neither JSON nor XML" warning — only logs when response is truly not JSON/XML
- **Background Service**: Called-name resolution queue processes post-response names via bounded queue and hosted background service

---

## Donate

If you find this project helpful and would like to support its development, you can donate via:

### USDT (Tether)

| Field | Value |
|---|---|
| Cryptocurrency | USDT / Tether |
| Network | BEP20 (BSC) |
| Address | `0xe67ba4827fbd92e160f8aec8ee18f1dc63443fbc` |
| Minimum deposit | 0.01 |

### TRX (Tron)

| Field | Value |
|---|---|
| Cryptocurrency | TRX (Tron) |
| Network | TRC20 |
| Address | `TSRrvhGgAdE2K3hyCvV4RqTgxjPLiJGz1c` |
| Minimum deposit | 0.03 |

*Donations are greatly appreciated and help cover hosting, domains, and ongoing development.*

---

_This project is not affiliated with Cisco Systems, Inc._

## License

Private project — all rights reserved by Shahab Sadeghi.