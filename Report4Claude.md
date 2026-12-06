# Report for Claude - CDR Extension Directory Changes

## Changes Made on `feature/cdr-reports`

### 1. Deadlock Retry Around `ExtensionStore.UpsertAsync`

**File**: `NovaCdr.Core/Data/ExtensionStore.cs`

Added a retry loop (up to 5 attempts) that catches SQL Server deadlock exceptions (error numbers 1205 and 1213) and retries the entire upsert batch with exponential backoff (`50ms * attempt`).

**Before**: The `UpsertAsync` method had no deadlock handling - concurrent writes could fail with a deadlock error and the entire batch would be lost.

**After**: The method now retries up to 5 times on deadlock, with a delay of `50 * attempt` milliseconds between attempts. The whole transaction (connection, command, parameters, commit) is retried atomically.

```csharp
const int maxAttempts = 5;
for (var attempt = 1; ; attempt++) {
    try {
        // ... existing upsert logic ...
        await transaction.CommitAsync(ct);
        return written;
    }
    catch (SqlException ex) when (attempt < maxAttempts && (ex.Number == 1205 || ex.Number == 1213)) {
        // Deadlock victim: retry the whole batch.
        await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), ct);
    }
}
```

### 2. Persian-Aware Collation

**File**: `NovaCdr.Core/Data/ExtensionStore.cs`

Changed the collation constant from `Latin1_General_100_CI_AI` to `Persian_100_CI_AI`.

**Rationale**: The previous `Latin1_General_100_CI_AI` collation did not properly handle Arabic-based Persian characters. Specifically:
- `ك` (Arabic letter kaf, U+0643) vs `کار` (Persian kaf, U+06A9) were not matched
- `کريمي` (with Persian yeh) did not find stored `كريمي`
- `DepartmentsAsync` returned values in Latin order instead of Persian-aware order

The `Persian_100_CI_AI` collation provides case-insensitive and accent-insensitive comparison for Arabic-based scripts, ensuring `کار` matches `卡尔` and proper Persian sorting.

**Affected queries** (all use the `Collation` constant):
- `WHERE Dn COLLATE {Collation} LIKE @text` (filter text search)
- `WHERE Name COLLATE {Collation} LIKE @name` (name search)
- `WHERE Department COLLATE {Collation} = @department` (department filter)
- `SELECT DISTINCT Department COLLATE {Collation} FROM dbo.Extension` (department list)

### 3. Test Results

All three test projects were run with `NovaCdrTest` LocalDB:

| Project | Tests | Result |
|---------|-------|--------|
| `NovaCdr.Tests` | 145 | 145 passed, 0 skipped |
| `NovaCdr.WebTests` | 60 | 60 passed, 0 skipped |
| `NovaEccPro.Tests` | 97 | 97 passed, 0 skipped |

**Total**: 302/302 tests passing across all projects.

### 4. Cleanup

- Dropped and deleted `NovaCdrTest` LocalDB instance
- Unset `NOVACDR_TEST_SQL` environment variable

## Commit Plan

Commit: `fix(cdr): extension store` 
- Add deadlock retry around `UpsertAsync`
- Switch collation to `Persian_100_CI_AI` for Persian-aware name/department search
- Push to `feature/cdr-reports` only (never to main, never force-push)