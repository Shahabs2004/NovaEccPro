# NOVA ECC Pro — Installation Guide

CUCM External Call Control route server (caller name, permit / deny / divert).
Version 1.0.0 · Programmer: Shahab Sadeghi

---

## 1. What is in the package

```
NovaEccPro.exe              the application (console + Windows Service, one file to start)
wwwroot\                    dashboard UI, logo, sample CSV   (REQUIRED — copy it)
app.ico                     application icon
*.dll, *.json               runtime files — copy all of them
INSTALL.md                  this guide
```

Do not rename or move `wwwroot`; the dashboard and its logo come from there.

Two packages are possible, ask whoever published:

| Package | Needs on the target server |
|---|---|
| **Self-contained** (`-r win-x64 --self-contained`) | nothing — .NET is inside the folder |
| **Framework-dependent** | .NET 10 **ASP.NET Core Hosting Bundle** (or Desktop Runtime 10.x) |

---

## 2. Requirements

- Windows Server 2016/2019/2022 or Windows 10/11, **64-bit**
- SQL Server 2016 or newer (Express is fine), reachable from this server
- A free TCP port for the app (default **8080**)
- **Administrator** rights only for installing the service and opening the firewall
- CUCM 10.x – 15.0.x with External Call Control (its External Call Control Profile will point here)

---

## 3. Install the files

1. Create the folder `C:\NovaEccPro` on the target server.
2. Copy **everything** from the package into it.
3. Unblock the files if they came from another machine (PowerShell, in that folder):

```powershell
Get-ChildItem -Recurse | Unblock-File
```

---

## 4. Open the firewall

Run in an elevated PowerShell (change the port if you use another one):

```powershell
New-NetFirewallRule -DisplayName "NOVA ECC Pro (CUCM ECC)" -Direction Inbound `
  -Protocol TCP -LocalPort 8080 -Action Allow
```

---

## 5. First run (console) and first configuration

1. Open a Command Prompt in `C:\NovaEccPro` and run:

```
NovaEccPro.exe
```

The window prints the URLs it is serving, for example:

```
NOVA ECC Pro 1.0.0  -  CUCM External Call Control
Programmer: Shahab Sadeghi
------------------------------------------------------------------------
  Mode          : SQL
  SQL Server    : localhost / PhoneBook
  Listening     : http://192.0.2.10:8080;http://127.0.0.1:8080
  Dashboard     : http://localhost:8080/
  CUCM endpoint : http://<server-name>:8080/ecc
```

2. Open the dashboard in a browser **on that server**: `http://localhost:8080/`

3. **SQL & Settings → SQL Server** — fill in:
   - **Server**: `SQLHOST` or `SQLHOST\INSTANCE`
   - **Database**: e.g. `PhoneBook`
   - Windows authentication, or a SQL login + password
   - press **Test connection**, then **Create / verify database**

   On first use the app creates the database (if missing) and the tables
   `dbo.PhoneBook` (numbers) and `dbo.CallRule` (routing rules).
   The SQL login needs `CREATE DATABASE` once (dbcreator), or create the database yourself
   in advance and the app will only create the tables.

4. **Listening port & endpoint** — set the port and CUCM path. The listen address comes from the
   registration code, not from the bind address field. ECC also listens on `127.0.0.1` for the
   Nova portal. Save, then restart the app for a port change to take effect.

5. **Numbers DB** — add contacts, or **Import & Test → Import** a CSV with two columns
   `Number,Name` (a header row is optional; `Name,Number` is detected too).
   Importing updates existing numbers and inserts new ones.

6. **Routing Rules** — optional. Rules are evaluated by priority (lowest first):
   - **Permit** → route normally (optional announcement id, optional calling-number rewrite)
   - **Deny** → reject the call (optional announcement id and reason)
   - **Divert** → send to a number / `voicemail` (optional reason, call-history reset)

   If no rule matches, **Routing defaults → When no rule matches** decides (Permit by default).
   **Show the name from the phone book** controls whether the caller name is written into the response.

7. Test before touching CUCM: **Import & Test → Simulate**, enter a caller (and called) number,
   and check the decision and the XML shown.

8. Close the console window (Ctrl+C) before installing the service.

---

## 6. Install as a Windows Service

Open **Command Prompt as Administrator** in `C:\NovaEccPro`:

```
NovaEccPro.exe --install
```

This creates the service **NovaEccPro** (display name *NOVA ECC Pro (CUCM Caller ID)*) with
automatic start and restart-on-failure, then starts it.

Useful commands (all in an elevated prompt):

```
NovaEccPro.exe --status      show installed state
NovaEccPro.exe --start
NovaEccPro.exe --stop
NovaEccPro.exe --uninstall   stop and remove
```

The dashboard stays available on the same port while the service runs.

> The service runs as **LocalSystem**. If you use Windows authentication for SQL, grant the
> server's machine account (`DOMAIN\SERVER$`) access to the database, or simply use a SQL login.

---

## 7. Configure Unified CM

On CUCM Administration:

1. **Call Routing → External Call Control Profile → Add New**
2. **Name**: `NOVA ECC`
3. **Primary URI**: `http://<server-ip>:8080/ecc`
   **Secondary URI**: a second server running the same app, if you have one (redundancy)
4. **Routing Request Timeout**: 2000–3000 ms is typical
5. **Call Treatment on Failure**: your choice; *continue* keeps calls working if the server is down
6. **Save**, then assign the profile to the translation pattern / route pattern / directory number
   that should be controlled.

CUCM sends an XACML request per call and expects an immediate XML answer.
Health checks use HTTP `HEAD`, which the app answers with `200 OK`.

---

## 8. Verify end to end

1. Dashboard → **Live Requests** shows every call: caller, name, decision (Permit/Deny/Divert),
   matched rule, timing and the full request/response XML.
2. From any machine, test without a phone:

```bash
curl -s -X POST http://SERVER-IP:8080/ecc -d "<Request><Subject><Attribute AttributeId=\"urn:Cisco:uc:1.0:callingnumber\"><AttributeValue>9121234567</AttributeValue></Attribute></Subject></Request>"
```

Expect `<Decision>Permit</Decision>` and, when the number is in the phone book,
`<modify callingname="..."/>`.
3. Make a real call through the pattern that has the profile assigned.

---

## 9. Files, settings and logs

| What | Where |
|---|---|
| Settings (SQL, port, rules defaults, security) | `%ProgramData%\NovaEccPro\settings.json` |
| Daily log files (30 days kept) | `%ProgramData%\NovaEccPro\logs\app-YYYYMMDD.log` |
| Application | `C:\NovaEccPro\` |
| Data | your SQL Server (`dbo.PhoneBook`, `dbo.CallRule`) |

The SQL password is stored protected with Windows DPAPI (machine scope) — it is readable only on
the same machine, and it is never sent to the browser.

**Backup:** the SQL database is the important part (`dbo.PhoneBook`, `dbo.CallRule`).
Copy `settings.json` if you want to keep the configuration.

---

## 10. Upgrade to a newer version

```
NovaEccPro.exe --stop
:: replace the files in C:\NovaEccPro with the new package
NovaEccPro.exe --install        (re-points the service at the new exe and starts it)
```

Settings and data are untouched (they live outside the application folder).

---

## 11. Uninstall

```
NovaEccPro.exe --uninstall
```

Then optionally delete `C:\NovaEccPro`, the firewall rule, `%ProgramData%\NovaEccPro`,
and drop the database.

---

## 12. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| Dashboard shows SQL **offline** | Wrong server/instance name, SQL not running, or wrong credentials. Use **Test connection**; for a named instance use `host\INSTANCE`. |
| "Could not reach SQL Server" on create | Login lacks `CREATE DATABASE` (dbcreator). Create the database manually, then press **Create / verify database** again. |
| Calls still show no name | Number format differs from the stored one (leading `0`, `+98`, spaces). Rules/imports are exact strings — store numbers exactly as CUCM sends them (CUCM's `transformedcgpn` is usually the globalized form). |
| CUCM shows a routing error | Check the profile URI path (`/ecc`), the firewall, and that the service is running (`--status`). Look at **Live Requests** — if the call never appears there, traffic is not arriving. |
| Service will not start | Run `NovaEccPro.exe` in a console once to see the error; check `logs\app-*.log`; verify the port is free (`netstat -ano | findstr :8080`). |
| Port busy / change port | Settings → Listening port → save → restart the service (`--stop`, `--start`). |
| Dashboard not loading but API works | `wwwroot` was not copied next to the exe. Copy the whole package. |
| Need HTTPS | Put IIS/nginx in front as a TLS reverse proxy and use the HTTPS URL in the ECC profile; import that certificate into the CUCM trusted store. |
