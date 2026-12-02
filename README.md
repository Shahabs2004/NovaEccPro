# NOVA ECC Pro

> **Self-hosted CUCM External Call Control (ECC) caller-name provider for Windows.**
> One .NET 8 executable. Runs as a Windows Service or console app. Serves its own HTTP endpoint
> through Kestrel. Reads names from SQL Server. Shows a live dashboard of every request and answer.

**Programmer: Shahab Sadeghi** · Shiraz, Iran

![NOVA ECC Pro dashboard — Live Requests](./screenshot-requests.png)

---

## What is this project?

NOVA ECC Pro is a complete replacement for the old PHP/IIS-based CUCM External Call Control
caller-name solution. It is a single, self-contained Windows executable that:

- Receives CUCM route requests (XACML/CURRI) over HTTP.
- Resolves the calling number to a display name from SQL Server (or TEST values).
- Answers `Permit` with a `<modify callingname="…"/>` obligation so the phone shows the name.
- Applies full routing decisions — **Permit / Deny / Divert** with announcements, number rewrites,
  and call-history resets.
- Exposes a live, dark-themed dashboard (Overview, Live Requests, Numbers DB, Routing Rules,
  SQL & Settings, Import & Test, Service).
- Installs and runs as a **Windows Service** (auto-start, auto-restart on failure) or as a console app.

It targets .NET 8 (`net8.0-windows`) because it uses Windows DPAPI and the Windows Service host.

---

## Who can use it

- **Cisco Unified Communications (CUCM) administrators** running Unified CM 10.x, 11.5, 12.5, 14, or 15.x
  (including 15.0.1.14901-2 and SU releases) who want caller names on phones without buying a
  third-party service.
- **IT teams** that prefer self-hosted, on-prem, no-IIS solutions with a single executable and a
  SQL Server backend they already own.
- **Developers/integrators** who need a CURRI/XACML test harness or a caller-name middleware they
  can extend (routing rules, normalization, DPAPI-protected settings).

## Who benefits

- **End users / phone users** see the real caller name on every incoming call instead of a raw number.
- **Helpdesk & operators** get a live request log with caller → called path, resolved name, result,
  timing, and source IP — invaluable for troubleshooting.
- **Administrators** get CRUD over the phone book, CSV import/export, routing rules with priorities,
  and a connection tester — no SQL scripting required.
- **Security teams** get an address allow list, optional ECC API key, dashboard token, and a
  registration lock that binds the app to a specific network adapter.

---

## Key abilities (advertised)

### Caller name resolution
- Extracts the calling number from `urn:Cisco:uc:1.0:transformedcgpn`, falling back to
  `urn:Cisco:uc:1.0:callingnumber`.
- Configurable phone-number normalization: country code, trunk prefix, international prefix,
  with bulk normalize and per-number cache invalidation.
- SQL Server backend (Express/Standard/Enterprise), auto-creates database + `dbo.PhoneBook` on first run.
- In-memory name cache with configurable TTL; changes apply on the very next call.

### Full CURRI routing (Permit / Deny / Divert)
- **Permit** → `<continue>` (optionally with greeting, caller-name/number rewrite, called-number rewrite).
- **Deny** → `<reject>` with announcement + logged reason (fast busy).
- **Divert** → `<divert>` to a number, hunt pilot, route pattern, or `voicemail`, with reason,
  call-history reset (`resetLastHop` / `resetAllHops`), and optional caller rewrite.
- Rules: match on calling/called number, match type exact/prefix/wildcard/regex, priority, enabled flag.
- Default action when no rule matches (Permit or Deny). Rules cached 15s, invalidated on change.
- Lookup/rule errors never block a call — falls back to the configured default.

### Live dashboard
- Overview stats: requests served, names resolved, cache hits, average response time.
- **Live Requests** table: `# · Time · Call path (caller → called) · Name · Result · ms · Source`,
  with row expansion to inspect the exact XACML request and answer.
- Health-check counter (HEAD requests) tracked separately.
- Numbers DB: search, paging (25/page), add/edit/delete, CSV export.
- Import & Test: simulate any caller/called pair, import CSV/TSV (header optional, order auto-detected).
- Routing Rules: full CRUD with priority.
- SQL & Settings: every setting editable from the UI; port/bind/path changes flagged "restart required".
- Service tab: install/uninstall/start/stop/status with elevation.

### Security & deployment
- ECC API key (`X-Api-Key`), dashboard token, CUCM address allow list (`10.7.7.*` supported).
- Dashboard password (salted PBKDF2 hash, never plain text) is set from SQL & Settings; a fresh
  install uses the built-in default `P@ssw0rd` until it is changed.
- Registration lock: code is validated against all local IPs; app binds to the matching adapter,
  otherwise localhost only.
- SQL password stored with Windows DPAPI (machine scope), never plain text.
- Shared settings root `%ProgramData%\NovaEccPro\settings.json` (migrates legacy `%LocalAppData%`).
- Console and Windows Service modes share the same settings file and password.
- HTTPS not terminated by the app; keep on management network, use allow list / API key,
  or place behind a reverse proxy.

### CUCM compatibility
- CURRI XACML 2.0 route requests; element/attribute names matched case-insensitively.
- Handles `Content-type: text/xml; charset=ISO-8859-1`; replies UTF-8 with explicit XML declaration
  (Persian/Arabic names arrive intact).
- `HEAD` → `200 OK` for CUCM health checks; `POST` → route request.
- Two URIs (active/standby) supported for redundancy.

---

## Screenshots

| Live Requests | (more coming) |
|---|---|
| ![Live Requests](./screenshot-requests.png) | — |

---

## Requirements

- Windows 10/11 or Windows Server 2016+
- .NET 8 runtime (or publish self-contained)
- SQL Server 2016+ (Express / Standard / Enterprise), reachable from the app server
- Administrator rights only for installing/uninstalling the service

## Build and run

```bash
dotnet build -c Release
cd bin/Release/net8.0-windows
NovaEccPro.exe
```

Console mode prints the CUCM endpoint(s) and keeps the dashboard on `http://localhost:8080/`.
Use `--port` and `--bind` to override for one run.

Publish a self-contained, dependency-free folder:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -o publish
```

## Install as a Windows Service

```bash
NovaEccPro.exe --install      # create + start (elevated prompt required)
NovaEccPro.exe --uninstall    # stop + remove
NovaEccPro.exe --status       # show service state
```

Service name `NovaEccPro`, display name `NOVA ECC Pro (CUCM Caller ID)`,
automatic start, `LocalSystem` account, automatic restart on failure.

## Configuration

Settings live in `%ProgramData%\NovaEccPro\settings.json`.

| Area | Settings |
|---|---|
| SQL Server | server, database, Windows/SQL auth, user, password, encrypt, trust certificate, connect timeout |
| Lookup | parameterised statement (`@number`), cache seconds, command timeout, SQL/TEST mode |
| Endpoint | HTTP port, bind address, ECC path |
| Security | ECC API key (`X-Api-Key`), dashboard token, CUCM address allow list (`10.7.7.*` supported), dashboard password |
| TEST mode | test caller ID + display name |

`Port`, `BindAddress` and `EccPath` changes need a restart; everything else applies immediately.

## First run: database creation

On startup (and from the **Create / verify database** button) the app:

1. connects to `master` and runs `CREATE DATABASE` when missing,
2. creates `dbo.PhoneBook` with a unique index on `CallerNumber` when missing.

```sql
dbo.PhoneBook
    Id            INT IDENTITY PRIMARY KEY
    CallerNumber  NVARCHAR(64)   NOT NULL   -- unique
    PhoneName     NVARCHAR(256)  NOT NULL
    UpdatedAt     DATETIME2(0)   NOT NULL   -- UTC
```

## CUCM configuration

1. **CallManager → Call Routing → External Call Control Profile** → Add New.
2. Primary URI: `http://<app-server>:8080/ecc`.
3. Secondary URI: optional second server.
4. Routing Request Calling Search Space: as required by your dial plan.
5. Apply, then assign the profile to the relevant DN/translation pattern.

CUCM health checks use HTTP `HEAD`, answered with `200 OK`.

## Project layout

```
NovaEccPro/
  NovaEccPro.csproj      .NET 8 web app (Kestrel), exe icon
  Program.cs             console / service / install / import entry points
  AppSettings.cs         settings model
  SettingsStore.cs       settings.json + DPAPI password protection
  ServiceManager.cs      sc.exe based install/uninstall/status
  FileLogger.cs          rolling file log
  Data/Database.cs       DB + schema creation, lookup, import, connection test
  Data/ContactsCsv.cs    tolerant CSV/TSV parser
  Web/EccHandler.cs      the CUCM endpoint, caching, security, request recording
  Web/Xacml.cs           XACML parsing + response builder
  Web/RequestLog.cs      rolling in-memory request history
  Web/SettingsDto.cs     dashboard settings model
  Web/ApiEndpoints.cs    dashboard API
  wwwroot/               dashboard UI + logo + sample CSV
  app.ico                application icon
```

Logs: `%ProgramData%\NovaEccPro\logs\app-YYYYMMDD.log` (kept 30 days).

## Releases

Pre-built self-contained releases are published via GitHub Actions on every version tag
(`v*`). Download the latest `NovaEccPro-<version>-win-x64.zip`, extract, and run `NovaEccPro.exe`.

## License

Private project — all rights reserved by Shahab Sadeghi.
"