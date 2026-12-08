# NOVA CDR Reports: design

## Intent
A call reporting application for CUCM 15, used to see staff call activity: who called whom and when, who made the most calls, who had the longest call time. Jalali dates are essential to the owner. The app may be used by many organizations worldwide, so nothing organization- or country-specific is hard-coded.

## Goals
- Import CUCM CDR files automatically, with no manual export.
- List all of a person's or extension's calls for a chosen Jalali date or range, and filter them.
- Rankings and usage reports.
- Excel export.
- Usable by any organization through settings: language, calendar, time zone and numbering.

## Non-goals (first version)
Billing, tariffs and cost (postponed by the owner), Call recording, live monitoring, CMR call-quality reports, scheduled/emailed reports, charts, reconciliation with carrier invoices.

## Anti-goals
Failure if: reporting disturbs live call routing; calls are silently lost or counted twice.

## Constraints
- .NET 8, Windows, SQL Server, same repository as NovaEccPro.
- The existing ECC service and its tests keep working.
- Call data is private: a single admin password, as in NovaEccPro; no roles. No built-in default password (my call).
- SQL Server Enterprise.

## Approaches
- **A. Separate app in the same repo (chosen by the owner):** own Windows service and web dashboard; shares name lookup. More setup, isolated from call routing.
- B. Reports tab inside NovaEccPro: quickest, but shares resources and restarts with call routing.
- C. Separate repository: cleanest split, but duplicates name lookup and login code.

## Design (approved)
**Projects:** `NovaCdr` (service + dashboard), `NovaEcc.Shared` (CUCM directory lookup moved out of NovaEccPro), `NovaCdr.Tests`. Separate database `NovaCdr`.

**Ingestion:** CUCM sends files by SFTP to an incoming folder on the server (SFTP server such as Windows OpenSSH, installed by the administrator; compatibility to be verified against CUCM). The importer waits until a file is complete, reads columns by header name (skipping a data-type row if present; the sample has none), imports in one transaction, then archives it. Duplicates are prevented by a unique key on cluster ID and `pkid` (unique across the 100-row sample). Bad files move to a failed folder and show on the dashboard. CMR files are archived, not imported.

**Data:** keep the raw fields: calling, original called, final called, last redirect numbers and partitions, user IDs, device names, origination/connect/disconnect times (UTC), duration in seconds, cause values. Each CDR row describes a call segment with two legs; transfers and conferences can create several rows, grouped by cluster ID, call manager ID and call ID within a time window.

**Names and departments (my call, owner unsure):** names from the CUCM directory (AXL), kept in an extension table in the app that also holds department and name corrections, with CSV import. Names are looked up when calls are shown, not stored with each call, so a correction applies to past calls at once and no re-apply button is needed (changed in the names plan). Department is optional; blank shows as unknown. Filling it from CUCM is added only if the directory proves to have it.

**Direction (my call, numbering unknown):** a number is internal if it is a known directory extension or has at most N digits (setting, default 5). A configured outside-line prefix is stripped from numbers a user types in search. Both internal = internal; only caller internal = outgoing; only called internal = incoming; otherwise "other". Computed so it can be recalculated after settings change. Original numbers are always shown.

**Sites (branches), optional and off by default:** the admin defines DN rules: total length, how many leading digits are the site code, and what the remaining digits mean (digit to role). Site list (code, name) and role table import from CSV; single-DN overrides handle exceptions. Example: 4-digit site code + 1 contact digit. A rule applies only to DNs of its exact length, so shorter DNs are never read as branches. A call whose original called number matches a rule and was forwarded outside is shown as "site, role" with the final outside number, as outgoing and forwarded. Reports by site and role: calls, who called, talk time, unanswered.

**Mobile shortcuts, optional:** internal DNs that forward to a person's mobile. Two ways to define them: a prefix rule (prefix + DN = that DN owner's mobile; example: prefix 8, so 8301 is the mobile of DN 301) and manual DN-to-person entries, importable from CSV. Manual entries win over rules; a prefix rule applies only if the remaining digits are a known DN. Such calls show as "name, mobile" with the final number, count as outgoing forwarded calls to that person, and can be filtered or included with the person's other calls. DNs seen forwarding outside with no match are listed for the admin to assign.

**Forwarding-only DNs (the general case):** many DNs have no phone and always forward elsewhere. Branch DNs and mobile shortcuts are examples. The app keeps one "shortcut directory": DN, label, type (site, mobile, other), owner or site, current destination. Names come from, in order of precedence: manual/CSV entries, then CUCM through the existing AXL connection (DNs with no associated device and a forward destination, with their description, refreshed on a schedule; the query must be verified on CUCM 15), then the naming rules above. DNs only observed forwarding in CDRs are listed for the admin to name. They are not counted as staff phones; the outcome of a call is that of the forwarded call. Reports: most used shortcuts, unused shortcuts, who calls them, talk time. History uses the final number stored in each CDR.

**Localization:** time stored in UTC. Settings: time zone, calendar (Gregorian default, Jalali; others can be added), language (English and Persian at first, text in resource files, right-to-left for Persian, in pages and Excel). Wherever this document says "Jalali" or "Asia/Tehran", it means the owner's chosen settings.

**Numbering and system numbers:** internal DN length, outside-line prefixes, and voicemail/attendant/busy numbers and devices are settings, shown in a first-run setup page.

**Call list:** pick person or extension and Jalali date/time range. Includes calls made, received and forwarded. Filters: direction (incoming, outgoing, internal), other number, name, department, duration range, answered/unanswered (unanswered means connect time 0). Paged, sortable, exportable.
Unanswered calls require the CUCM service parameter "CDR Log Calls With Zero Duration Flag"; "CDR Enabled Flag" must be on.

**Reports:** most calls; longest single call; highest total talk time; usage by user, department, hour and day. A call counts once per grouped call; forwarded calls appear for each internal party involved; talk time is the sum of the segments that party was on.

**Dates:** shown, filtered and grouped in the configured time zone and calendar (`PersianCalendar` for Jalali).

**Volume:** plan for at least a few thousand rows per day, millions over several years. Index by time and numbers.

**Retention:** keep everything by default; optional purge age.

**Testing:** unit tests for parsing, duplicates, calendar boundaries in several time zones (including daylight saving), site rules and direction, using sample CDR files with invented numbers.

**Loss detection (builder-check call):** the dashboard warns about gaps in file sequence numbers per node and when no file arrives for a configurable period.

## Behaviour seen in real CDR data
- Voicemail/auto-attendant transfers create several rows per call. Show the whole path under one call.
- Rows originated by voicemail ports are transfer attempts. They are excluded from staff call counts and unanswered figures by a configurable "system numbers and devices" list.
- Conference bridge numbers start with `b`; show them as "conference".
- The original called number may be a forwarding-only DN. Use the final called number as the destination.
- Some exports have no data-type row; `pkid` is unique per row.

## To verify first
1. SFTP from CUCM 15 to the Windows server.
2. Parser, duplicate key and direction rule against a full day of data, including how files delivered by SFTP differ from this export.

## Left to the builder
Page layout, table indexes, Excel library, internal class structure.
