-- NOVA IVR Engine - minimum SQL Server permissions.
-- Replace the placeholder account names with the real service accounts before running.
-- Placeholders: [DOMAIN\EngineServiceAccount] (runtime engine) and [DOMAIN\IvrAdmin] (import/admin).
-- The engine never creates or changes the schema; run docs/sql/ivr-schema.sql first.

-- Runtime engine account: read the published workflow and schema check, check the blacklist,
-- and write call data (call row, its variables and its step events).
GRANT SELECT ON dbo.Workflow TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.WorkflowVersion TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.Blacklist TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.EntryPoint TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.__EFMigrationsHistory TO [DOMAIN\EngineServiceAccount];

-- The engine reads the Call row before it updates it (FinishCallAsync), so it needs SELECT,
-- INSERT and UPDATE on Call.
-- CallVariable and CallEvent are inserted only, but EF Core inserts them with
-- OUTPUT INSERTED.Id (they have identity keys). SQL Server requires SELECT on a table for the
-- OUTPUT clause, so the engine needs SELECT and INSERT on both tables. Without SELECT, every
-- call save fails with SQL error 229: The SELECT permission was denied.
GRANT SELECT, INSERT, UPDATE ON dbo.Call TO [DOMAIN\EngineServiceAccount];
GRANT SELECT, INSERT ON dbo.CallVariable TO [DOMAIN\EngineServiceAccount];
GRANT SELECT, INSERT ON dbo.CallEvent TO [DOMAIN\EngineServiceAccount];

-- Import/admin account: rights derived from the store code (import: list/create workflow,
-- save draft, publish; blacklist: list, add, remove). No schema changes.
GRANT SELECT, INSERT, UPDATE ON dbo.Workflow TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT, UPDATE ON dbo.WorkflowDraft TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT ON dbo.WorkflowVersion TO [DOMAIN\IvrAdmin];
GRANT SELECT ON dbo.Blacklist TO [DOMAIN\IvrAdmin];
GRANT INSERT ON dbo.Blacklist TO [DOMAIN\IvrAdmin];
GRANT DELETE ON dbo.Blacklist TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.EntryPoint TO [DOMAIN\IvrAdmin];
GRANT SELECT ON dbo.__EFMigrationsHistory TO [DOMAIN\IvrAdmin];

-- Note: sp_getapplock is a system stored procedure. Every database user can execute it, so no
-- GRANT EXECUTE line is needed (and a GRANT EXECUTE line would fail).
--
-- Note: publishing inserts a new WorkflowVersion row and updates Workflow.UpdatedUtc. It does not
-- update or delete WorkflowVersion rows. Publishing does not delete the draft; the draft stays in
-- WorkflowDraft and is overwritten by the next save. No DELETE right is needed on WorkflowDraft.
--
-- Note: the engine reads the Call row first (FinishCallAsync), so the runtime account needs SELECT
-- on Call in addition to INSERT and UPDATE. CallVariable and CallEvent rows are inserted only
-- (no UPDATE or DELETE), but the identity key INSERT uses OUTPUT INSERTED.Id, and the OUTPUT
-- clause needs SELECT on the table. That is why the runtime account also has SELECT on both.
--
-- Note: the admin account has SELECT, INSERT and DELETE on Blacklist for the blacklist commands.
-- It has no rights on Call, CallVariable or CallEvent; those belong to the runtime engine account.
--
-- Note: importing a workflow and the blacklist commands are ADMIN actions. They use the same
-- connection-string sources (NOVAIVR_CONNECTION_STRING or appsettings.local.json), but the runtime
-- engine account has only the rights listed above. Run admin commands with an admin connection
-- string, never the runtime one.
