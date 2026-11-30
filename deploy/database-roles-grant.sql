\set ON_ERROR_STOP on
DO $$ BEGIN IF current_user<>'cafe_migrator' THEN RAISE EXCEPTION 'Migration owner required'; END IF; END $$;
BEGIN;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC,cafe_runtime,cafe_backup;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC,cafe_runtime,cafe_backup;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO cafe_backup;
-- Ordinary runtime only, business mutation privileges remain unavailable.
GRANT SELECT ON "__EFMigrationsHistory",branches,branch_members,branch_grants,branch_features,sessions,named_users,branch_profiles,
 branch_roles,role_permissions,role_assignments,audit_entries,outbox,platform_device,sales_register,sales_shift,platform_recovery_hold TO cafe_runtime;
GRANT INSERT ON sessions,named_users,branch_members,branch_features,branch_roles,role_permissions,role_assignments,audit_entries,platform_device TO cafe_runtime;
GRANT UPDATE ("Id") ON branches TO cafe_runtime;
GRANT UPDATE ("Revoked") ON sessions TO cafe_runtime;
GRANT UPDATE ("Enabled") ON branch_features TO cafe_runtime;
GRANT UPDATE ("Name") ON branch_roles TO cafe_runtime;
GRANT UPDATE ("RoleId") ON role_assignments TO cafe_runtime;
GRANT UPDATE (credential_digest,paired_at,paired_session_id,revoked_at,revoked_by) ON platform_device TO cafe_runtime;
GRANT DELETE ON role_permissions TO cafe_runtime;
COMMIT;
