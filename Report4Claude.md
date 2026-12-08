# Report for Claude - .NET 10 migration and root solution

Branch: `feature/net10`
Commit: `build: move to .NET 10 and add a root solution`

## Branch base (please read first)

The prompt said "start from the latest `main`". `main` (`bed39f6`) still contains only
`NovaEccPro` and `NovaEccPro.Tests`: the four CDR projects live in the 40 commits on
`feature/cdr-reports` (`86995a6`), which is `main` plus that unmerged work and has no
divergence. Branching from bare `main` would not have six `.csproj` files to change, and
would have thrown away the CDR work in this working copy. I therefore branched `feature/net10`
from `feature/cdr-reports` (`86995a6`). Nothing was merged into `main`.

## Step 1 - Baseline (before any change)

`NOVACDR_TEST_SQL` was set to the LocalDB instance exactly as `ci.yml` does
(`Server=(localdb)\NovaCdrTest;Integrated Security=true;TrustServerCertificate=true`,
instance created with `sqllocaldb create NovaCdrTest -s`).

| Suite | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| `NovaEccPro.Tests` | 97 | 0 | 0 | 97 |
| `NovaCdr.Tests` | 182 | 0 | 0 | 182 |
| `NovaCdr.WebTests` | 118 | 0 | 0 | 118 |

Builds: `NovaEccPro` 0 errors / 2 warnings; `NovaCdr` 0 errors / 0 warnings.

Note: `dotnet build NovaCdr` initially failed with MSB3027/MSB3021 because a running
`NovaCdr.exe` (PID 40248, yours) had `bin\Release\net8.0-windows\NovaCdr.Core.dll` locked.
I did not stop that process; the baseline and every later build/test used
`--artifacts-path <temp dir>` so the locked files were never touched.

## Step 2-6 - Changes made

- `TargetFramework`: `net8.0` -> `net10.0` (NovaCdr.Core, NovaCdr.Tests) and
  `net8.0-windows` -> `net10.0-windows` (NovaCdr, NovaCdr.WebTests, NovaEccPro,
  NovaEccPro.Tests). All six projects.
- Package moves, only the two named ones:
  - `Microsoft.Extensions.Hosting.WindowsServices` 8.0.1 -> **10.0.15** (NovaCdr, NovaEccPro)
  - `System.Security.Cryptography.ProtectedData` 8.0.0 -> **10.0.15** (NovaCdr, NovaEccPro)
  - 10.0.15 is the highest stable 10.0.x on nuget.org at the time of the change.
  - Every other package is unchanged (`Microsoft.Data.SqlClient` 5.2.2, xunit 2.5.3,
    Microsoft.NET.Test.Sdk 17.8.0, coverlet.collector 6.0.0, Moq 4.20.70). Neither moved
    package blocked the build or the tests, so no further upgrade was needed.
- Added `NovaSuite.slnx` at the repository root with all six projects.
  `NovaEccPro/NovaEccPro.slnx` is unchanged.
- `.github/workflows/ci.yml` and `release.yml`: `dotnet-version` `8.0.x` -> `10.0.x`.
- Docs: .NET 8 wording updated to .NET 10 in `README.md`, `NovaEccPro/README.md` (same
  content as the root README), `NovaCdr/README.md`, and the project overview line of
  `AGENTS.md` and `CLAUDE.md` (they had no explicit version, only ".NET application").

Two other .NET 8 leftovers were fixed in a follow-up commit on the same branch:
`NovaEccPro/INSTALL.md` now says ".NET 10 ASP.NET Core Hosting Bundle (or Desktop Runtime
10.x)", and `NovaEccPro/Properties/PublishProfiles/FolderProfile.pubxml` now publishes into
`bin\Release\net10.0-windows\publish\`. The publish profile was not executed (its
`LaunchSiteAfterPublish` is `true`, so running it would start the app); the file was checked
by reading it back. Historical records were left alone on purpose: the dated design/plan
documents under `docs/superpowers/` describe the stack as it was when they were written.

## Step 7 - Final build and tests

`dotnet build NovaSuite.slnx -c Release` -> **0 errors, 17 warnings**.
The same 17 warnings exist on the baseline and in the same projects: 2 `CS8602` in
`NovaEccPro`, 6 `CS8625` in `NovaEccPro.Tests`, 2 `xUnit2009` and 7 `xUnit2013` in the two
test projects - **no new warnings**. `NovaCdr`, `NovaCdr.Core` and `NovaCdr.WebTests` are
warning-free, as before.

| Suite | Passed | Failed | Skipped | Total | vs baseline |
|---|---|---|---|---|---|
| `NovaEccPro.Tests` (net10.0) | 97 | 0 | 0 | 97 | equal |
| `NovaCdr.Tests` (net10.0) | 182 | 0 | 0 | 182 | equal |
| `NovaCdr.WebTests` (net10.0) | 118 | 0 | 0 | 118 | equal |

397 tests, 0 failed, 0 skipped - identical to the baseline.

Local SDKs available: 11.0.100 (used) and 10.0.100-rc.1; the .NET 10 runtime 10.0.15 is
installed. CI installs 10.0.x, which is what the project now targets.

## Step 8 - Publish and run ECC

Exactly the release.yml shape, published to a temp folder to keep the repo clean:

```
dotnet publish NovaEccPro/NovaEccPro.csproj -c Release -r win-x64 --self-contained true -o <temp>
```

Publish succeeded (`NovaEccPro -> .../ecc-publish/`, exit 0, the two known `CS8602`
warnings only). The `PersistVersion` target bumped `NovaEccPro/version.txt` from 15 to 16
on publish; I restored it to 15 so the migration commit does not carry a version bump.

Started the published exe with `--port 8585 --bind 127.0.0.1`:

- Log: `NOVA ECC Pro 1.0.15 is listening on http://127.0.0.1:8585`, `Now listening on:
  http://127.0.0.1:8585`, `Database 'NovaEccProDemo' verified, dbo.PhoneBook is ready.`
- `GET /` -> `302` to `/login.html`; `GET /login.html` -> `200`, 2930 bytes. The dashboard
  is served and the admin-password gate is active (a password is already configured on
  this machine), so I did not sign in and did not see the dashboard page behind the login.
- `POST /ecc` with
  `<Request><Subject><Attribute AttributeId="urn:Cisco:uc:1.0:callingnumber"><AttributeValue>9121234567</AttributeValue></Attribute></Subject></Request>`
  -> `200 OK`, `text/xml; charset=utf-8`, `Decision=Permit` with `Policy:simplecontinue`
  and `<modify callingname="Shahab Sadeghi"/>`. The live SQL name lookup answered exactly
  as before the migration.
- The exe was then stopped. The old running `NovaCdr.exe` and your other processes were
  left alone.

## Could not verify / open items

- **CI is not green yet** - I did not push, so no CI run exists. The local equivalent of
  every ci.yml step passed on .NET 10.
- Dashboard content behind `/login.html` was not inspected (no password supplied).
- The CDR service and portal were built and tested but not started as published exes; only
  ECC got the step-8 runtime check.
- `feature/net10` is `main` + the CDR work + this migration, not a branch of `main` alone
  (see "Branch base"). Merging `feature/cdr-reports` to `main` first, per the roadmap,
  would make the final merge straightforward.
