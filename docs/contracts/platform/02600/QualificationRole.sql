\set ON_ERROR_STOP on
-- Synthetic qualification ONLY, AFTER reviewed 02600 Up. Never packaged or
-- sourced by ordinary deployment. Run in a disposable cafe_qualification DB.
BEGIN;
DO $$
BEGIN
 IF current_database()<>'cafe_qualification' OR current_user<>'cafe' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolsuper) THEN RAISE EXCEPTION 'Synthetic qualification owner required'; END IF;
 IF to_regclass('public.platform_historical_mutation') IS NULL THEN RAISE EXCEPTION 'Reviewed migration must be applied first'; END IF;
 IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_historical_qualification') THEN RAISE EXCEPTION 'Fresh disposable role required'; END IF;
 CREATE ROLE cafe_historical_qualification NOLOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
END $$;
GRANT USAGE ON SCHEMA public TO cafe_historical_qualification;
GRANT EXECUTE ON FUNCTION
 public.historical_fence_begin(),
 public.historical_check_scope(uuid,uuid,uuid,text),
 public.historical_has_mapping(uuid,uuid,uuid,uuid),
 public.historical_read_mapping(uuid,uuid,uuid,text,uuid),
 public.historical_capture(uuid,uuid,uuid,uuid,uuid,bigint,text,text,text,text),
 public.historical_capture_replay(uuid,uuid,uuid,uuid,text,text,text,text,text),
 public.historical_preview(uuid,uuid,uuid,text,uuid,uuid,uuid,uuid,bigint),
 public.historical_issue(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,bigint,text,text),
 public.historical_validate(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text),
 public.historical_consume(uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint,text,text),
 public.historical_stage(uuid,uuid,uuid,uuid,uuid,bigint),
 public.historical_post(uuid,uuid,uuid,uuid,uuid,uuid,bigint,uuid,uuid,bigint,text,text),
 public.historical_seal(uuid,uuid,uuid,uuid,uuid,uuid,uuid,uuid,bigint),
 public.historical_bind_receipt(uuid,text,uuid,uuid,uuid,text,text,text,text,text),
 public.historical_replay(uuid,text,uuid,uuid,uuid,text,text,text,text,text)
 TO cafe_historical_qualification;
DO $$
DECLARE role_name text:='cafe_historical_qualification'; bad integer;
BEGIN
 SELECT count(*) INTO bad FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname=role_name) OR roleid=(SELECT oid FROM pg_roles WHERE rolname=role_name);
 IF bad<>0 OR EXISTS(SELECT 1 FROM pg_roles WHERE rolname=role_name AND (rolcanlogin OR rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)) THEN RAISE EXCEPTION 'Role isolation violated'; END IF;
 IF EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND
 (has_any_column_privilege(role_name,c.oid,'INSERT') OR has_any_column_privilege(role_name,c.oid,'UPDATE') OR has_table_privilege(role_name,c.oid,'DELETE') OR has_table_privilege(role_name,c.oid,'TRUNCATE') OR has_table_privilege(role_name,c.oid,'TRIGGER'))) THEN RAISE EXCEPTION 'Direct DML forbidden'; END IF;
 IF EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname NOT IN ('historical_fence_begin','historical_check_scope','historical_has_mapping','historical_read_mapping','historical_capture','historical_capture_replay','historical_preview','historical_issue','historical_validate','historical_consume','historical_stage','historical_post','historical_seal','historical_bind_receipt','historical_replay') AND has_function_privilege(role_name,p.oid,'EXECUTE')) THEN RAISE EXCEPTION 'Unlisted historical capability'; END IF;
 IF EXISTS(SELECT 1 FROM pg_roles r CROSS JOIN pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE r.rolname='cafe_runtime' AND n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname<>'historical_fence_begin' AND has_function_privilege(r.rolname,p.oid,'EXECUTE')) THEN RAISE EXCEPTION 'Ordinary runtime historical capability'; END IF;
END $$;
SET LOCAL ROLE cafe_historical_qualification;
SELECT current_user AS qualification_effective_role;
SELECT public.historical_check_scope(NULL,NULL,NULL,NULL)=false AS null_scope_refused;
RESET ROLE;
COMMIT;
