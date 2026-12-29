# NOVA CDR Reports

Call reporting for Cisco Unified Communications Manager (CUCM). CUCM pushes its CDR files to this
service by SFTP; the service imports them into SQL Server and shows the calls in a web page, with
Jalali or Gregorian dates.

This first version imports CDR files, lists calls with filters and downloads the result as Excel.
Rankings and usage reports come later.

## What you need

- Windows Server (or Windows 10/11) with .NET 10 and the Windows OpenSSH server
- SQL Server (any edition; LocalDB is fine for trying it out)
- CUCM with CDR enabled (see below)

## 1. Install the service

1. Build or publish: `dotnet publish NovaCdr/NovaCdr.csproj -c Release -o C:\NovaCdr`
2. Run it once from a console to try it: `C:\NovaCdr\NovaCdr.exe`
3. To run it all the time as a Windows service (as an administrator):

   ```powershell
   sc.exe create NovaCdr binPath= "C:\NovaCdr\NovaCdr.exe" start= auto
   sc.exe start NovaCdr
   ```

   The service account needs: write access to the three CDR folders below, and a login on the SQL
   database. With Integrated Security, give a dedicated account those rights and run the service as it.

4. On the server itself, open `http://localhost:8090`. The first-run page asks for:
       - the admin password (at least 8 characters; the built-in default is "P@ssw0rd" until one is chosen during setup), and
   - the SQL Server connection string, for example
     `Server=SQLHOST;Database=NovaCdr;Integrated Security=True;Encrypt=True`.
     The SQL Server certificate must be trusted on this machine; do not use
     `TrustServerCertificate=True` in production. The database is created if the account may
     create databases; otherwise create it first. For a dedicated runtime Windows login, prepare
     the database once with an admin login, then apply `docs/sql/cdr-permissions.sql`. See
     [SQL accounts for NOVA ECC Pro and NOVA CDR](../NovaIvr.Engine/README.md#sql-accounts-for-nova-ecc-pro-and-nova-cdr).

   Setup is refused from any other computer and when a reverse proxy sits in front of it. Later, the
   connection string can be replaced from the **Import status** tab after signing in. The admin password
   can also be changed there. The admin password
   can also be changed there.

The service speaks plain HTTP. If people other than you use it, publish it through an HTTPS reverse proxy.

## 2. Settings

Settings live in `%ProgramData%\NovaCdr\settings.json` (set the environment variable
`NOVACDR_DATA_DIR` to use another folder). The connection string is stored protected for this
machine only. **Restart the service after editing the file by hand.**

| Setting | Meaning |
|---|---|
| `Port` | Web port, default 8090 |
| `IncomingFolder` | Where CUCM delivers files. Default `%ProgramData%\NovaCdr\Incoming` |
| `ArchiveFolder` | Imported files are moved here, into one sub-folder per day |
| `FailedFolder` | Files that cannot be read, each with a `.error.txt` saying why |
| `TimeZoneId` | Time zone for showing and searching dates, for example `UTC` or `Iran Standard Time` |
| `Calendar` | `Gregorian` or `Jalali` |
| `Numbering.InternalMaxDigits` | Longest extension at your site. A number up to this long is internal |
| `Numbering.OutsidePrefixes` | Digits dialled for an outside line, for example `["0"]`. A search for `0912...` also finds `912...` |
| `Numbering.SystemNumbers` | Numbers of the phone system itself (voicemail ports, auto-attendant) |
| `Numbering.SystemDevicePatterns` | Device names of system equipment; end with `*` to match a prefix |
| `Security.PortalKeyHash` | SHA-256 hash of the portal key. Empty means no portal access. Set it from the **Import status** tab |

System calls that never connected (for example a failed voicemail transfer) are hidden from the list
unless "Show system attempts" is ticked. Everything starts empty, so set the numbering to match your site.

Dates are stored in UTC and shown in `TimeZoneId`. Enter search dates in the configured calendar as
`yyyy/MM/dd`.

## 3. CUCM settings

Menu names can differ a little between CUCM versions.

1. **Cisco Unified CM Administration → System → Service Parameters**, server: each call-processing node,
   service: *Cisco CallManager*:
   - **CDR Enabled Flag** = `True`
   - **CDR Log Calls With Zero Duration Flag** = `True`. Without it, calls that were never answered
     are missing from the reports.
2. **Cisco Unified Serviceability → Tools → Control Center - Network Services**: make sure
   **Cisco CDR Repository Manager** and **Cisco CDR Agent** are running.
3. **Cisco Unified Serviceability → Tools → CDR Management → Billing Application Server Parameters →
   Add New**:
   - Host name / IP address: this server
   - User name and password: the SFTP account from step 4
   - Protocol: **SFTP**
   - Directory path: the upload folder as the SFTP user sees it (see step 4)
   - Tick **Resend on failure**, so files that could not be delivered are sent again.

CMR files (call quality data) arrive in the same folder. They are archived and not imported.

## 4. SFTP on Windows (OpenSSH)

> Delivery from CUCM 15 to the Windows OpenSSH server has not been confirmed on a live system yet. The
> directory path and the chroot variant below are the most likely places to need a small adjustment.

Run these in an administrator PowerShell.

1. Install and start the server:

   ```powershell
   Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
   Set-Service sshd -StartupType Automatic
   Start-Service sshd
   ```

2. Let CUCM in, and nobody else: allow TCP 22 only from the CUCM publisher address
   (Windows Firewall → inbound rule, remote address = the CUCM publisher).
3. Create a plain account that can do nothing but upload:

   ```powershell
   $password = Read-Host -AsSecureString "Password for the CDR upload account"
   New-LocalUser -Name cdrupload -Password $password -PasswordNeverExpires
   ```

4. Give it write access to the incoming folder only:

   ```powershell
   New-Item -ItemType Directory C:\NovaCdrData\Incoming -Force
   icacls C:\NovaCdrData\Incoming /grant "cdrupload:(OI)(CI)M"
   ```

   Set `IncomingFolder` in `settings.json` to `C:\NovaCdrData\Incoming` (and give the service account
   modify rights on it and on the Archive and Failed folders).

   Windows OpenSSH starts a new SFTP user in `C:\Users\cdrupload`. In CUCM, use the full path form
   that reaches your folder, for example `/C:/NovaCdrData/Incoming/`. If that path is refused, use the
   troubleshooting below.
5. Optional hardening: confine the account to one folder in `C:\ProgramData\ssh\sshd_config`:

   ```
   Match User cdrupload
       ChrootDirectory C:\NovaCdrData
       ForceCommand internal-sftp
   ```

   Then the CUCM directory path is `/Incoming/`. Windows requires the chroot folder to be owned by an
   administrator and not writable by the upload account, so only the `Incoming` sub-folder may be
   writable. Restart `sshd` after changing the file.

### Check that CUCM delivers

1. From any computer, test the account: `sftp cdrupload@SERVER`, then `put` a small file into the folder.
   Delete it afterwards.
2. In CUCM, save the Billing Application Server entry. Within a few minutes (the CDR file interval is
   one minute by default, plus the import delay below) files named like `cdr_<cluster>_01_<time>_<n>`
   appear in the Incoming folder and then move to Archive.
3. Open the **Import status** tab. It shows the last scan, the files imported or failed, and any file
   waiting more than 10 minutes.
4. If nothing arrives, look at: the `sshd` log in Event Viewer (Applications and Services Logs →
   OpenSSH → Operational), the firewall rule, the account's rights on the folder, and CUCM's
   Real-Time Monitoring Tool alerts for CDR file delivery failures.

Files are imported about 30 seconds after they stop changing, and the service looks for new files every
15 seconds. A file that cannot be read is moved to the Failed folder and shown on the status tab;
nothing is lost when the database is down, because files stay in Incoming until they are stored.

## 5. Names and departments (Extensions tab)

The call list shows a name and department under each number. They come from the **Extensions** tab, which
is filled in three ways. A number is never overwritten by a weaker source: hand-edited rows beat CSV rows,
and CSV rows beat CUCM.

- **By hand**: type a number, name, department and kind (person, shortcut, site, mobile, system, other).
- **CSV**: columns `dn,name,department,kind,label,destination`, saved as CSV UTF-8, up to 5 MB.
  *Download all as CSV* gives you a file to edit in Excel and import again.
- **From CUCM (AXL)**: fill in the *Names from CUCM* form, press **Test**, then **Save** and **Sync now**.
  Set *Sync every* to a number of minutes to repeat it automatically (0 means only on request).

For the AXL account, create an application user in CUCM and give it only the
**Standard AXL Read Only API Access** role. The password is stored protected for this machine and is never
shown again; leave the password box empty to keep the stored one.

CUCM's certificate is usually self-signed. To trust it, copy its SHA-1 thumbprint into
*Certificate thumbprint* (in CUCM: Cisco Unified OS Administration > Security > Certificate Management >
`tomcat.pem` > the SHA-1 fingerprint). Only a certificate with exactly that thumbprint is accepted. Leave the
box empty to use normal certificate checks.

A sync adds and updates numbers; it never deletes numbers that disappeared from CUCM. A directory number
without a phone that forwards all calls (a shortcut) is stored as kind `shortcut` with its destination.
The query that reads the directory has not yet been run against a real CUCM: if it is refused, the error
message says which table or column is wrong.

## 6. Excel export

**Download Excel**, next to **Search** on the Calls tab, saves the calls the current filter matches —
every page of them, not only the page on screen — as `calls-<from>-<to>.xlsx`. The columns are the call
list's columns in the same order, dates are shown in the configured calendar and time zone, durations are
numbers, and names and departments come from the Extensions tab.

The file is written while the calls are read, so a wide date range does not need a lot of memory.
Excel allows 1,048,576 rows; a larger result is refused with a message asking for a narrower range or
fewer filters. A text value that starts like a spreadsheet formula (`=`, `+`, `-`, `@`, tab or a line
break) is stored as text, exactly as the CSV export does. The export uses the same filters as the list:
a name or department that matches no number gives a file with only the header row.

## Nova Portal access

NOVA ECC Pro's portal can show this page in its CDR tab. Generate the portal key on the Nova Portal
page, then paste it into the **Import status** tab under **Portal key** and press **Save**. NOVA CDR
keeps only a SHA-256 hash of the key; the key itself is never shown again. **Clear** removes it and
stops portal access.

A request that carries the portal key is accepted only from the same computer (loopback), and the
forwarded headers of a proxy are never read. A portal-key request gets the same pages and API calls
as a signed-in user, but it cannot run setup (`/api/setup`) and it cannot read, change or clear the
portal key: those need a real sign-in on this page. The password sign-in works the same as before.

## Shared suite settings

NOVA CDR reads a shared, non-secret file `suite.json` from the NOVA suite folder as a **suggestion only** on first run. The file is never required.

- Location: `%ProgramData%\NovaSuite\suite.json` (override with `NOVASUITE_DIR`).
- Keys used by CDR: `sqlServer`, `cdrDatabase`, `encrypt`, `trustServerCertificate`.
- Precedence: the app's own saved `settings.json` > `suite.json` > built-in defaults (database `NovaCdr`, encrypt `true`, trust certificate `false`).
- If `settings.json` already exists, `suite.json` is ignored completely.
- If a value is missing from `suite.json`, CDR keeps its own default. `trustServerCertificate` is used only when the key is present and defaults to `false`.
- `suite.json` must not contain secrets. Passwords stay in the app's own protected storage.
- A missing, invalid or secret-containing file is ignored. The app keeps its old behaviour.
- The suggestion only prefills the first-time setup form. Nothing is saved until the owner saves the form. The app stays not configured until then.
- When values are taken from `suite.json`, the console shows `Defaults from suite.json (<path>)`.

## Housekeeping

- Imported files stay in `Archive`. Delete old day folders when you no longer need the raw files; the
  data is in SQL Server.
- Back up the SQL database. The settings file is protected for this machine, so after moving to a new
  server, enter the connection string again on the **Import status** tab.
- Never put real CDR files in a Git repository: they contain phone numbers and names.

## Tests

```powershell
sqllocaldb create NovaCdrTest -s
$env:NOVACDR_TEST_SQL = "Server=(localdb)\NovaCdrTest;Integrated Security=true;TrustServerCertificate=true"
dotnet test NovaCdr.Tests -c Release
dotnet test NovaCdr.WebTests -c Release
```

Without `NOVACDR_TEST_SQL` the SQL tests are skipped.
