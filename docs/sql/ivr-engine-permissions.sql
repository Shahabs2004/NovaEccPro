-- NOVA IVR Engine - minimum SQL Server permissions.
-- Replace the placeholder account names with the real service accounts before running.
-- Placeholders: [DOMAIN\EngineServiceAccount] (runtime engine) and [DOMAIN\IvrAdmin] (import/admin).
-- The engine never creates or changes the schema; run docs/sql/ivr-schema.sql first.

-- Runtime engine account: read-only access to the published workflow.
GRANT SELECT ON dbo.Workflow TO [DOMAIN\EngineServiceAccount];
GRANT SELECT ON dbo.WorkflowVersion TO [DOMAIN\EngineServiceAccount];

-- Extra permission needed for the startup schema version check (optional but recommended).
GRANT SELECT ON dbo.__EFMigrationsHistory TO [DOMAIN\EngineServiceAccount];

-- Import/admin account: may create workflows, save drafts and publish versions.
GRANT SELECT, INSERT, UPDATE ON dbo.Workflow TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT, UPDATE ON dbo.WorkflowDraft TO [DOMAIN\IvrAdmin];
GRANT SELECT, INSERT, UPDATE ON dbo.WorkflowVersion TO [DOMAIN\IvrAdmin];
GRANT EXECUTE ON dbo.sp_getapplock TO [DOMAIN\IvrAdmin];

-- Note: importing a workflow is an ADMIN action. It uses the same connection-string sources
-- (NOVAIVR_CONNECTION_STRING or appsettings.local.json), but the runtime engine account only
-- has SELECT. Run the import command with an admin connection string, never the runtime one.
