\set ON_ERROR_STOP on
-- DBA: dedicated empty Cafe database; independently provision LOGIN credentials.
DO $$
BEGIN
 IF EXISTS(SELECT 1 FROM (VALUES ('cafe_migrator'),('cafe_runtime'),('cafe_backup')) required(name)
 LEFT JOIN pg_roles r ON r.rolname=required.name
 WHERE r.oid IS NULL OR NOT r.rolcanlogin OR r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls
 OR EXISTS(SELECT 1 FROM pg_auth_members m WHERE m.member=r.oid))
 THEN RAISE EXCEPTION 'Independent unprivileged Cafe LOGIN roles required'; END IF;
 IF EXISTS(SELECT 1 FROM pg_database d JOIN pg_roles r ON r.oid=d.datdba WHERE d.datname=current_database() AND r.rolname IN ('cafe_runtime','cafe_backup'))
 THEN RAISE EXCEPTION 'Runtime/backup cannot own database'; END IF;
END $$;
SELECT format('REVOKE ALL ON DATABASE %I FROM PUBLIC, cafe_runtime, cafe_backup, cafe_migrator',current_database()) \gexec
SELECT format('GRANT CONNECT ON DATABASE %I TO cafe_runtime, cafe_backup, cafe_migrator',current_database()) \gexec
-- Offline migration owner may create trusted extensions/schemas in this dedicated database only.
SELECT format('GRANT CREATE ON DATABASE %I TO cafe_migrator',current_database()) \gexec
REVOKE ALL ON SCHEMA public FROM PUBLIC, cafe_runtime, cafe_backup;
ALTER SCHEMA public OWNER TO cafe_migrator;
GRANT USAGE ON SCHEMA public TO cafe_runtime,cafe_backup;
