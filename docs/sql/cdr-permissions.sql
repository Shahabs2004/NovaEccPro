-- NOVA CDR - minimum SQL Server permissions for the runtime login.
-- Replace the placeholder account name with the real Windows login before running.
-- Placeholder: DOMAIN\CdrServiceAccount (runtime account for the NovaCdr database).
--
-- One-time preparation (run as a database administrator, connected to NovaCdr):
-- 1. Create the NovaCdr database and its tables dbo.ImportFile, dbo.[Call] and dbo.Extension first.
--    Start the app once with an admin login so EnsureSchemaAsync creates the schema.
-- 2. The Windows login must already exist on the SQL Server. Example (run in master):
--    CREATE LOGIN [DOMAIN\CdrServiceAccount] FROM WINDOWS;
--    The login is not created here. No password is stored in this script.
-- 3. Run this script while connected to NovaCdr.
--
-- This script is safe to run again. It creates the database user only when missing and
-- repeats the same GRANT statements.

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'DOMAIN\CdrServiceAccount')
BEGIN
    CREATE USER [DOMAIN\CdrServiceAccount] FOR LOGIN [DOMAIN\CdrServiceAccount];
END

-- Call: search, count, stream and import duplicate checks read rows; import inserts rows.
-- Call rows are never updated or deleted by the app.
GRANT SELECT, INSERT ON dbo.[Call] TO [DOMAIN\CdrServiceAccount];

-- ImportFile: INSERT ... OUTPUT INSERTED.Id needs SELECT on the table. The import then
-- updates Inserted and Duplicates. Rows are never deleted.
GRANT SELECT, INSERT, UPDATE ON dbo.ImportFile TO [DOMAIN\CdrServiceAccount];

-- Extension: the directory lists and reads rows, upserts insert/update rows, and delete removes rows.
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.Extension TO [DOMAIN\CdrServiceAccount];

-- Checks: the database user, its roles and its object permissions.
-- The role result must be empty. The permission result must list only the table rights above.
SELECT dp.name AS DatabaseUser,
       sp.name AS LoginName
FROM sys.database_principals AS dp
LEFT JOIN sys.server_principals AS sp ON sp.sid = dp.sid
WHERE dp.name = N'DOMAIN\CdrServiceAccount';

SELECT r.name AS DatabaseRole
FROM sys.database_role_members AS rm
JOIN sys.database_principals AS r ON r.principal_id = rm.role_principal_id
JOIN sys.database_principals AS m ON m.principal_id = rm.member_principal_id
WHERE m.name = N'DOMAIN\CdrServiceAccount'
ORDER BY r.name;

SELECT OBJECT_SCHEMA_NAME(p.major_id) AS SchemaName,
       OBJECT_NAME(p.major_id) AS ObjectName,
       p.permission_name,
       p.state_desc
FROM sys.database_permissions AS p
JOIN sys.database_principals AS dp ON dp.principal_id = p.grantee_principal_id
WHERE dp.name = N'DOMAIN\CdrServiceAccount'
  AND p.class = 1
ORDER BY ObjectName, p.permission_name;

-- ROLLBACK (run as a database administrator, connected to NovaCdr, after you switch the
-- app back to its previous login):
-- REVOKE SELECT, INSERT ON dbo.[Call] FROM [DOMAIN\CdrServiceAccount];
-- REVOKE SELECT, INSERT, UPDATE ON dbo.ImportFile FROM [DOMAIN\CdrServiceAccount];
-- REVOKE SELECT, INSERT, UPDATE, DELETE ON dbo.Extension FROM [DOMAIN\CdrServiceAccount];
-- DROP USER [DOMAIN\CdrServiceAccount];
-- Drop the SQL login only when no other database uses it.
