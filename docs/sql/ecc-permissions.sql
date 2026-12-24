-- NOVA ECC Pro - minimum SQL Server permissions for the runtime login.
-- Replace the placeholder account name with the real Windows login before running.
-- Placeholder: DOMAIN\EccServiceAccount (runtime account for the PhoneBook database).
--
-- One-time preparation (run as a database administrator, connected to PhoneBook):
-- 1. Create the PhoneBook database and its tables dbo.PhoneBook and dbo.CallRule first.
--    Start the app once with an admin login, or use the "Create / verify database" button.
-- 2. The Windows login must already exist on the SQL Server. Example (run in master):
--    CREATE LOGIN [DOMAIN\EccServiceAccount] FROM WINDOWS;
--    The login is not created here. No password is stored in this script.
-- 3. Run this script while connected to PhoneBook.
--
-- This script is safe to run again. It creates the database user only when missing and
-- repeats the same GRANT statements.

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'DOMAIN\EccServiceAccount')
BEGIN
    CREATE USER [DOMAIN\EccServiceAccount] FOR LOGIN [DOMAIN\EccServiceAccount];
END

-- PhoneBook: lookup and normalization read rows; MERGE imports insert and update rows;
-- contact add, edit and delete need INSERT, UPDATE and DELETE.
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.PhoneBook TO [DOMAIN\EccServiceAccount];

-- CallRule: rules are listed, added, updated and deleted from the dashboard.
GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.CallRule TO [DOMAIN\EccServiceAccount];

-- Checks: the database user, its roles and its object permissions.
-- The role result must be empty. The permission result must list only the table rights above.
SELECT dp.name AS DatabaseUser,
       sp.name AS LoginName
FROM sys.database_principals AS dp
LEFT JOIN sys.server_principals AS sp ON sp.sid = dp.sid
WHERE dp.name = N'DOMAIN\EccServiceAccount';

SELECT r.name AS DatabaseRole
FROM sys.database_role_members AS rm
JOIN sys.database_principals AS r ON r.principal_id = rm.role_principal_id
JOIN sys.database_principals AS m ON m.principal_id = rm.member_principal_id
WHERE m.name = N'DOMAIN\EccServiceAccount'
ORDER BY r.name;

SELECT OBJECT_SCHEMA_NAME(p.major_id) AS SchemaName,
       OBJECT_NAME(p.major_id) AS ObjectName,
       p.permission_name,
       p.state_desc
FROM sys.database_permissions AS p
JOIN sys.database_principals AS dp ON dp.principal_id = p.grantee_principal_id
WHERE dp.name = N'DOMAIN\EccServiceAccount'
  AND p.class = 1
ORDER BY ObjectName, p.permission_name;

-- ROLLBACK (run as a database administrator, connected to PhoneBook, after you switch the
-- app back to its previous login):
-- REVOKE SELECT, INSERT, UPDATE, DELETE ON dbo.PhoneBook FROM [DOMAIN\EccServiceAccount];
-- REVOKE SELECT, INSERT, UPDATE, DELETE ON dbo.CallRule FROM [DOMAIN\EccServiceAccount];
-- DROP USER [DOMAIN\EccServiceAccount];
-- Drop the SQL login only when no other database uses it.
