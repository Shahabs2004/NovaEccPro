# NOVA ECC Pro — Administrator Guide

This guide is for the Cisco Unified Communications Manager (CUCM) administrator who installs,
configures and troubleshoots NOVA ECC Pro. It describes only behavior the application actually
has. Machine-specific values (passwords, credentials, addresses) are deliberately absent: use your
own.

---

## 1. What NOVA ECC Pro does

NOVA sits between CUCM and your phones:

1. CUCM sends a route request to `http://<nova-server>:<port>/ecc` for a call.
2. NOVA applies routing rules, then looks up a display name for the calling number.
3. It answers `Permit` (with a `callingname` modification), `Deny`, or `Divert`.
4. The dashboard shows every request, the resolved name, the source of that name and the timing.

Names come from:

| Source | What it is | Used when |
|---|---|---|
| **PhoneBook** | The `dbo.PhoneBook` table in your SQL Server database | Always, on the call itself |
| **AXL** | A directory snapshot loaded from CUCM over the AXL Web Service | From memory, on the call; loaded by the background refresh |
| **UDS** | CUCM User Directory Service (`/cucm-uds/users`) | From memory, on the call; looked up in the background |

CUCM never waits for AXL or UDS. While a route request is being answered, NOVA reads only its
in-memory caches and runs the PhoneBook SQL lookup. A name that is not known yet is resolved in the
background and written into the dashboard record afterwards.

---

## 2. Before you start

- CUCM 10.x–15.x reachable from the NOVA server on HTTPS (AXL and UDS both use 8443 by default).
- A SQL Server database NOVA can write to, or permission for NOVA to create it.
- The NOVA executable running as a service or console app, with its dashboard reachable.
- Administrative access to CUCM Administration to create an application user.

Ports used by NOVA itself: the dashboard/ECC port (default 8080). NOVA makes outbound HTTPS
connections to CUCM; nothing needs to be opened inbound on CUCM for NOVA.

---

## 3. CUCM setup

### 3.1 Activate the AXL Web Service

On the CUCM **publisher**:

1. Open **Cisco Unified Serviceability** → **Tools** → **Service Activation**.
2. Select the publisher server.
3. Activate **Cisco AXL Web Service**.
4. Confirm it shows as **Activated** / **Started** under **Tools** → **Control Center – Feature Services**.

Without this service, every AXL call fails (typically HTTP 401 or a connection error).

### 3.2 Create an application user for NOVA

1. In **Cisco Unified CM Administration** → **User Management** → **Application User**, add a user.
2. Set a password and note it — you will paste it into NOVA.
3. Under **Permissions Information**, add the role **Standard AXL API Access**.
4. Save.

If your cluster restricts SQL access, the AXL role above is what grants `executeSQLQuery`. A user
without it answers with a SOAP fault, which NOVA shows verbatim in the AXL Test box.

### 3.3 What NOVA sends to AXL

You do not need to configure any of this, but it explains what you will see in CUCM logs and in the
Test output:

- URL: `https://<host>:<port>/axl/` (the AXL root — not a per-operation path).
- SOAPAction: `CUCM:DB ver=<version> executeSQLQuery`.
- Namespace: `http://www.cisco.com/AXL/API/<version>`, taken from the **AXL version** setting.
- Authentication: HTTP Basic with the application user and password.
- The query must be a **single SELECT** statement, and NOVA refuses any query containing `;`.
- Rows are read by column name, so a query must return columns named `dnorpattern`,
  `alertingname`, `alertingnameascii`, `description`, `display`, `displayascii`, `label`,
  `firstname`, `lastname` to feed every name field.

The **AXL Test** button runs the configured query once and shows the HTTP status plus, on failure,
the CUCM `faultstring` (for example an SQL error or a permission error). It never changes the
directory snapshot.

---

## 4. Linking a user to a DN

NOVA reads first and last name from the end user record that is associated with the DN:

```sql
FROM numplan n
LEFT OUTER JOIN endusernumplanmap um ON um.fknumplan = n.pkid
LEFT OUTER JOIN enduser e ON e.pkid = um.fkenduser
```

So a DN only produces a `firstname`/`lastname` pair when the end user is associated with it.

1. **User Management → End User**: open the user. The user's **First name** and **Last name** are
   what NOVA displays. Fill both.
2. Associate the device the user actually uses with that user — the **Device Association** /
   **Controlled Devices** entry of the end user. Tick the phone and save.
3. Make sure the line the user answers is the user's **Primary Extension** where your CUCM release
   offers that field, and that the DN itself lists the user under its associated users.
4. Verify in NOVA: run **AXL Test** (rows should return), then **Resolve a number** with the DN.
   - Both names present → the phone shows `First Last` (formatted by **Name format**).
   - Only the alerting name comes back → the DN has no linked end user, or the user has no
     first/last name. Fix the association, then refresh.

A DN with no associated user still resolves through **Alerting name**, **Display** or
**Description**, in the order set by **Name field priority**.

---

## 5. Configuring NOVA

All settings are on the **SQL & Settings** page of the dashboard. Saving applies immediately
(port and ECC path need a restart). The bind address field is saved but does not change the
listen address: the listen address comes from the registration code, and ECC also listens on
`127.0.0.1` for the Nova portal.

### 5.1 SQL Server

Server, database, Windows or SQL authentication, and the PhoneBook lookup statement. The statement
must contain the `@number` parameter. A missing statement or a missing `@number` is reported as an
error on the dashboard record, never as a silent empty result.

### 5.2 AXL

| Setting | Meaning |
|---|---|
| Enable AXL | Turns the AXL directory snapshot on |
| Host / Port / Version | The CUCM publisher and its AXL version (e.g. `15.0`) |
| User / Password | The application user from section 3.2 |
| Timeout | Per-request timeout, 1–120 seconds |
| Refresh seconds | How often the snapshot is reloaded in the background (minimum 10) |
| Query | The single SELECT that returns the directory rows |

The snapshot is loaded once at startup, then on the refresh interval, immediately after settings
are saved, and whenever you press **Refresh**. A refresh that returns no rows, fails, or times out
keeps the previous snapshot — the directory never goes empty between refreshes.

### 5.3 UDS

Optional. UDS resolves a number to a single user through `/cucm-uds/users`. Only a **single exact
match** is accepted: if two users share the number, the result is discarded rather than guessed.
Both the requested number and the user's numbers are normalized before comparing, so a user stored
as `+98 912 123 4567` matches a call from `09121234567`. The **UDS Test** button reports the HTTP
status, the connection error, or the matched user.

### 5.4 Name resolution

| Setting | Default | Meaning |
|---|---|---|
| Source priority | `PhoneBook,Axl,Uds` | First source in this list that returns a name wins |
| Name field priority | `FirstLast,AlertingName,Display,Description` | First field in this list that has a value wins |
| Name format | `{FirstName} {LastName}` | Applied when the winning field is first + last |
| Name cleanup regex / replacement | empty | Applied after the field is chosen; empty disables cleanup |
| Cache seconds | 300 | How long a resolved **UDS** or PhoneBook name is kept; the AXL snapshot is not affected |
| Negative cache seconds | 60 | How long a known miss is remembered in the UDS cache |
| DID mappings | empty | `fullDID=extension` per line, for numbers that are not extension DNs |
| Send AXL/UDS names to phones | off | Off: phones only ever receive PhoneBook names |

`FirstLast` requires **both** first and last name. With only one of them the next configured field
is used, so a half-filled user record falls back to the alerting name instead of showing a partial
name.

**Send AXL/UDS names to phones** is off by default. When it is off, a name resolved by AXL or UDS
is shown on the dashboard but is never written into the call response; only PhoneBook names reach
the phone. When it is on, cached AXL/UDS caller names are also sent, following source priority.
Turning it on does not make CUCM wait for CUCM queries — the name must already be in the snapshot.

**DID mappings** let a number that CUCM presents as a DID resolve to the extension that owns it,
e.g. `7132921400=400`. The mapped extension is then resolved through the normal source priority,
and the dashboard reports the source that actually answered (`Axl`, `PhoneBook`, …).

### 5.5 TLS

- **Validate TLS certificates**: normal chain validation against the server certificate.
- **Trusted thumbprint**: when set, only that certificate is accepted. This is how a self-signed
  CUCM certificate is allowed: paste its SHA-1 thumbprint (without spaces or colons, case does not
  matter). A certificate with a different thumbprint is rejected even if it chains to a trusted CA.
- With validation disabled, every certificate is accepted. Use this only on a closed network.

The same rules apply to AXL and UDS.

---

## 6. Name resolution in practice

For an incoming call, NOVA resolves the **calling** number in this order:

1. **PhoneBook** from memory, then the SQL statement (always allowed on the call).
2. Cached **AXL** and **UDS** names in source priority order, only when
   **Send AXL/UDS names to phones** is on.

If the call is answered without a name, NOVA queues the number for background resolution and
updates the dashboard record when it completes. Both the caller and the called number are resolved
this way; the called name appears on the record a moment after the call.

Caches are invalidated automatically:

- Saving settings clears the CUCM directory snapshot and triggers a refresh.
- Adding, editing, importing or deleting phone book entries invalidates the phone book cache.

### 6.1 How long names are kept

Names loaded by an AXL refresh are held in a **directory snapshot** that does not expire with a
timer. A name stays until the next **successful** refresh replaces the whole snapshot, or until the
settings are saved (which clears it and starts a refresh). A refresh that fails, or returns no
rows, keeps the previous snapshot, so names are never lost because a refresh was late or CUCM was
unreachable for a while.

The snapshot is also authoritative over the other sources: when a successful refresh has a name for
a number, a later UDS or PhoneBook result for that number does not overwrite it. UDS names live for
**Cache seconds** and known misses for **Negative cache seconds**, and both are cleared when the
settings are saved. Changing **Cache seconds** therefore affects UDS lookups, never how long AXL
names stay visible.

---

## 7. Test checklist

Run these in order on a new installation. Each step states what a healthy result looks like.

1. **Service running** — the dashboard loads and the Overview counters move when CUCM sends calls.
2. **SQL connection** — **SQL & Settings → Test connection** reports success; **Create / verify
   database** confirms `dbo.PhoneBook`.
3. **PhoneBook lookup** — add a number and name, then **Resolve a number** with that number. The
   result shows `PhoneBook` as the source.
4. **AXL Test** — shows an HTTP status and a row count of 1 or more (a `200` with `0 row(s)` means
   the query ran but matched nothing).
5. **AXL names** — **Resolve a number** with a DN that has a linked user. Source `Axl`, name
   formatted by **Name format**.
6. **Background refresh** — press **Refresh**; the message reports how many rows were loaded. Now
   resolve a DN that was missing before; it should resolve from `Axl`.
7. **UDS Test** (if enabled) — reports the HTTP status and either the matched user or "no single
   user matches".
8. **CUCM reachability** — `HEAD` to the ECC path returns `200 OK` (CUCM uses this as a health
   check).
9. **Live call** — call from an internal phone to another. The caller's name appears on the
   answering phone when the number is in the PhoneBook (or when AXL/UDS names are enabled and
   cached), and the request appears on **Live Requests** with the right caller, called, decision and
   duration.
10. **Routing** — add a rule that diverts or rejects a test number and confirm the decision on the
    dashboard and on the phone.
11. **Restart** — restart the service; settings and the phone book are unchanged, and the AXL
    snapshot reloads at startup.

---

## 8. Common situations

| Situation | What happens | What to do |
|---|---|---|
| DN has no linked end user | First + last are empty; alerting name is used | Link the user (section 4) |
| Several users on one line (shared line) | One name is chosen deterministically, regardless of row order | Nothing; the choice is stable between refreshes |
| Number is a DID, not an extension | No AXL row matches the DID itself | Add a DID mapping `did=extension` |
| Number arrives formatted (`+98…`, `00…`, `0…`) | All common forms are normalized before matching | Check the country code / prefix settings |
| User typed a number with spaces in UDS | Both sides are normalized | Nothing |
| Name resolved but phone shows the number | **Send AXL/UDS names to phones** is off, or the name was not cached yet | Turn the option on and let the snapshot load |
| Called name appears a moment late | Called names are resolved after the response is sent | Expected |
| Name updated in CUCM but phone is unchanged | Snapshot is refreshed on the interval | Press **Refresh**, or wait for the next refresh |
| AXL name still shown after hours with CUCM unreachable | The snapshot has no timer and is kept until a refresh succeeds | Expected; fix the AXL connection and press **Refresh** |
| Cleanup regex no longer wanted | Clearing the field disables cleanup | Save the page with the field empty |

---

## 9. Troubleshooting

### AXL Test shows HTTP 401

The application user or password is wrong, or the user lacks **Standard AXL API Access**. Recheck
section 3.2 and re-enter the password (leaving the password field blank keeps the saved one).

### AXL Test shows HTTP 500 or a faultstring

The query failed on CUCM. Typical causes: a column or table the user cannot read, a malformed
query, or a query containing `;`. NOVA shows CUCM's own message, so read it literally. Restore the
default query with **Reset query** and test again.

### AXL Test says the host is not configured or AXL is disabled

Tick **Enable AXL** and fill host, port, version, user and password before testing.

### "AXL refresh returned no rows"

The query ran but matched nothing. Check that the DNs you expect satisfy the query's filter
(`n.tkpatternusage = 2`) and that the user is linked to the DN.

### Names stay as numbers

1. **Resolve a number** for the caller: is the source `Number`?
2. Is the number in the PhoneBook?
3. For AXL/UDS names: is **Send AXL/UDS names to phones** on, and does **Resolve a number** return
   `Axl`/`Uds` from the snapshot?

### UDS Test fails

The message now carries the real reason: an HTTP status (wrong host/port, service not running) or a
connection error (DNS, firewall, TLS). Fix TLS by pinning the thumbprint (section 5.5).

### Calls are slow or time out on the CUCM side

NOVA never queries AXL or UDS while a call is waiting, so a slow CUCM directory cannot delay a
decision. If calls are slow, check the SQL lookup (statement, indexes, timeout) and the routing
rules.

### A record jumps around the Live Requests list

It should not: records are updated in place when a late name arrives. If you see reordering, note
the version you are running.

---

## 10. Security notes

- The dashboard password is stored as a salted PBKDF2 hash, never in plain text. Changing it signs
  out other browsers.
- PhoneBook and application passwords are protected with Windows DPAPI on the machine that saved
  them.
- Optionally require the `X-Api-Key` header from CUCM (**Security** settings) and restrict the
  CUCM address allow list.
- Settings live in `%ProgramData%\NovaEccPro\settings.json`; logs in
  `%ProgramData%\NovaEccPro\logs\` (kept 30 days).
- NOVA does not terminate HTTPS. Keep it on the management network or place it behind a reverse
  proxy.
