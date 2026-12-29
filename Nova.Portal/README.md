# NOVA Portal

The new web front end of the NOVA suite. In this step it has a shell page and the Access page.
The ECC, CDR and IVR pages are not moved here yet.

- Windows service name: `NovaPortal`
- Data folder: `%ProgramData%\NovaPortal` (override with `NOVAPORTAL_DATA_DIR`)
- Default port: `8443`
- Sign-in: Windows (Negotiate). The portal stores no passwords.
- Access: group membership, checked with the group SIDs in the Windows token. No domain
  controller call is made at check time.

## Access rules

1. **Domain**: the user is a member of a group in `AllowedDomainGroups`.
2. **Emergency**: the user is a member of the local emergency group (default
   `NovaPortalAdmins`) and the request comes from the server itself. Works when the domain is
   down.
3. **Bootstrap**: while no allowed domain group is set, a member of the local
   `Administrators` group (`S-1-5-32-544`) may sign in from the server itself and set the first
   group.

"From the server itself" means the socket peer is loopback, or it is the address the
connection was made to. Forwarded headers are never trusted.

Everyone else gets 403 with the message `You are not a member of an allowed group.` Browsers
see the denied page. API calls get JSON.

## Windows sign-in (Negotiate challenge)

An unauthenticated request gets `401 Unauthorized` with `WWW-Authenticate: Negotiate`. The
browser answers with the user's Windows token. Authenticated users who are not members of an
allowed group get `403` and are never challenged again. Public pages (`login.html`,
`denied.html`, `portal.css`, `portal.js`) are never challenged.

The emergency account must be a **local** account on the server. A domain account may need a
domain controller, so it is not reliable when the domain is down.

## Emergency sign-in

1. Create a local group on the server (default `NovaPortalAdmins`): `net localgroup NovaPortalAdmins /add`.
2. Create a dedicated local account and add it to the group:
   `net user <emergency-account> * /add` and `net localgroup NovaPortalAdmins <emergency-account> /add`.
3. Set the account to never expire and keep the password in a password safe.
4. Sign in to the portal and SAVE the group under Global Settings > Emergency group. This
   stores the group SID. Until then the emergency path is inactive.
5. Use it by logging on to the server itself in a real session (console or RDP) and open
   `http://localhost:<Port>`. A browser started with `runas` may not send Windows credentials
   and is not a valid test.

## Settings

`%ProgramData%\NovaPortal\settings.json`. No secrets are stored in it. Writes use a temporary
file and then replace, so a crash never leaves a half-written file. All keys have defaults in
code; the file may be missing.

| Key | Default | Meaning |
| --- | --- | --- |
| `Port` | `8443` | TCP port |
| `ListenAddress` | `""` | empty means all addresses when HTTPS is used |
| `CertificateThumbprint` | `""` | certificate from `LocalMachine\My`; empty means HTTP on `127.0.0.1` only |
| `EmergencyGroupName` | `NovaPortalAdmins` | local group name |
| `EmergencyGroupSid` | `""` | SID of that group, set when the Access page is saved |
| `AllowedDomainGroups` | `[]` | list of `{ "Name": "...", "Sid": "..." }` |
| `EccBaseUrl` | `http://127.0.0.1:8080` | ECC base URL (http, loopback host only) |
| `CdrBaseUrl` | `http://127.0.0.1:8090` | CDR base URL (http, loopback host only) |

If `settings.json` is invalid, the portal logs a clear error and uses bootstrap-only access. It
never opens access.

## HTTPS

Set `CertificateThumbprint` to a certificate in `LocalMachine\My` that has a private key. The
service account needs read access to that private key (see `scripts/Install.ps1`).

With no thumbprint the portal listens on `127.0.0.1` over HTTP only and logs a warning. It
refuses to listen on a non-loopback address without a certificate. TLS validation is never
disabled.

The portal speaks HTTP/1.1 only: Windows sign-in cannot send its challenge over HTTP/2.

## Audit log

`%ProgramData%\NovaPortal\logs\audit-YYYYMMDD.log`, one JSON object per line, kept 90 days.

Fields: `timeUtc`, `event` (`signin`, `refused`, `access-changed`, `signout`, `ecc-key-generated`,
`ecc-settings-changed`, `ecc-request`, `cdr-key-generated`, `cdr-settings-changed`, `cdr-request`), `user`, `kind`
(`domain`, `emergency`, `bootstrap`, `none`), `remote`, and for `access-changed` the
`oldGroups` and `newGroups` names. Refusals from one user and address are written at most once
per minute; the number of suppressed repeats goes into the next line as `suppressed`. No
tokens, cookies or passwords are written.

## Sessions

An opaque random token in cookie `nova.portal`: HttpOnly, SameSite=Strict, Secure on HTTPS.
It lives in memory, with an 8 hour absolute limit and a 30 minute idle limit. A service restart
signs everyone out.

## Install

Run `scripts/Install.ps1 -WhatIf` first, then run it as Administrator. The default service
account is `NETWORK SERVICE`, the start type is delayed automatic, and recovery restarts the
service.

Steps the script does not do:

1. Add the firewall rule by hand:
   ```
   netsh advfirewall firewall add rule name="NovaPortal-HTTPS" dir=in action=allow protocol=TCP localport=8443
   ```
2. Create the local group and the local emergency account:
   ```
   net localgroup NovaPortalAdmins /add
   net user <emergency-account> * /add
   net localgroup NovaPortalAdmins <emergency-account> /add
   ```
3. Give the service account read access to the certificate private key (the script prints the
   command; run it with the real service account name).

### Service Principal Name

Windows registers the HTTP service principal name for the plain computer name (the machine
account) automatically. You need `setspn` only when the portal is reached by a DNS alias.

Check it:
```
setspn -Q HTTP/<portal-fqdn>
setspn -Q HTTP/<computer-name>
```

Add an alias SPN on the service account only if a record is missing:
```
setspn -A HTTP/<alias> <service-account>
```

Do not add an SPN for a name that another service already uses.

## ECC connection

The portal proxies ECC at `/ecc-ui/`. Generate a key under Global Settings, then paste it into the ECC page (Settings tab, Portal key). Sign in is Windows sign-in; the ECC key is stored with machine-scope DPAPI and protected by the data folder ACL; anyone who can read that folder as an administrator can use the key.

ECC pages contain inline scripts, so the ECC area uses `script-src 'self' 'unsafe-inline'`. The rest of the portal keeps the strict policy (`frame-ancestors 'none'`). Moving ECC scripts into app.js is a possible later ECC change.

When ECC does not answer, the ECC area shows "ECC did not answer" and retries every 10 seconds.

## CDR connection

The portal proxies CDR at `/cdr-ui/`. Use the same steps as for ECC: generate a key under Global
Settings (CDR connection card), then paste it into the CDR page (Import status tab, Portal key).
The key is kept in a separate file, `cdr.key`, protected with machine-scope DPAPI. The ECC key and
the CDR key are not the same: each product needs its own key.

The CDR page has no inline scripts or styles, so the CDR area keeps a strict policy
(`script-src 'self'`, `frame-ancestors 'self'`, no `unsafe-inline`). CDR sends `X-Frame-Options:
DENY`; the portal replaces that header so the page can sit in the portal frame.

These CDR paths are never proxied, with any method, and never answer a portal-authenticated
request: `/api/setup`, `/api/portal/key`, `/api/connection`. They exist only on the CDR page
itself.

A request body over 1 MB is refused, except the CSV import `/api/extensions/import`, which
allows up to 32 MB. Downloads (`/api/calls/export.xlsx`, `/api/extensions.csv`) are streamed, and
their `Content-Type` and `Content-Disposition` are kept.

When CDR does not answer, the CDR area shows "CDR did not answer" and retries every 10 seconds.

## First run

With no certificate the portal listens on `http://localhost:<Port>` (loopback only). The default `Port` is `8443`. If the port is taken (for example by HTTP.sys), set `{ "Port": 8444 }` in `%ProgramData%\NovaPortal\settings.json` and restart the service.

1. On the server console, sign in as a local administrator at `http://localhost:8443` (`https://localhost:8443` when a certificate is configured).
2. The portal uses bootstrap access. Add the first allowed domain group and the emergency
   group, then save.
3. Bootstrap access closes as soon as one group exists.

## Update to a new package

1. Stop the service: `sc.exe stop NovaPortal`.
2. Wait until the service is stopped (`sc.exe query NovaPortal`).
3. Copy the new package: `robocopy <package> <install folder> /E`. Never use `/MIR`.
4. Start the service: `sc.exe start NovaPortal`.

Settings in `%ProgramData%` are kept. In PowerShell use `sc.exe`, not `sc`.

## Uninstall

`scripts/Uninstall.ps1`. It stops and deletes the service. It leaves files, settings and audit
logs in place.
