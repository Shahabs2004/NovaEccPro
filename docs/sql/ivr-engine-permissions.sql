-- NOVA IVR Engine - minimum SQL Server permissions.
-- Replace the placeholder account names with the real service accounts before running.
-- Placeholders: [DOMAIN\EngineServiceAccount] (runtime engine) and [DOMAIN\IvrAdmin] (import/admin).
-- The engine never creates or changes the schema; run docs/sql/ivr-schema.sql first.

-- Runtime engine account: read-only access to the published workflow and schema check.
GRANT SELECT ON dbo.Workflow TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.WorkflowVersion TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.__EFMigrationsHistory TO [DOMAIN\EngineServiceAccount];

-- Import/admin account: rights derived from the store code (import: list/create workflow,
-- save draft, publish). No schema changes and no DELETE.
GRANT SELECT, INSERT, UPDATE ON dbo.Workflow TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT, UPDATE ON dbo.WorkflowDraft TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT ON dbo.WorkflowVersion TO [DOMAIN\IvrAdmin];
GRANT SELECT ON dbo.__EFMigrationsHistory TO [DOMAIN\IvrAdmin];

-- Note: sp_getapplock is a system stored procedure. Every database user can execute it, so no
-- GRANT EXECUTE line is needed (and a GRANT EXECUTE line would fail).
--
-- Note: publishing inserts a new WorkflowVersion row and updates Workflow.UpdatedUtc. It does not
-- update or delete WorkflowVersion rows. Publishing does not delete the draft; the draft stays in
-- WorkflowDraft and is overwritten by the next save. No DELETE right is needed.
--
-- Note: importing a workflow is an ADMIN action. It uses the same connection-string sources
-- (NOVAIVR_CONNECTION_STRING or appsettings.local.json), but the runtime engine account only
-- has SELECT. Run the import command with an admin connection string, never the runtime one.
