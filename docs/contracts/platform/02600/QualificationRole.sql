\set ON_ERROR_STOP on
-- Synthetic qualification ONLY, AFTER reviewed 02600 Up. Never packaged or
-- sourced by ordinary deployment. Run in a disposable cafe_qualification DB.
\getenv historical_password CAFE_HISTORICAL_QUALIFICATION_PASSWORD
\if :{?historical_password}
\else
SELECT 1/0 AS missing_ephemeral_credential;
\endif
SELECT length(:'historical_password')>=32 AS historical_password_valid \gset
\if :historical_password_valid
\else
SELECT 1/0 AS invalid_ephemeral_credential;
\endif
BEGIN;
DO $$
BEGIN
 IF current_database()<>'cafe_qualification' OR current_user<>'cafe' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolsuper) THEN RAISE EXCEPTION 'Synthetic qualification owner required'; END IF;
 IF to_regclass('public.platform_historical_mutation') IS NULL THEN RAISE EXCEPTION 'Reviewed migration must be applied first'; END IF;
 IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_historical_qualification') THEN RAISE EXCEPTION 'Fresh disposable role required'; END IF;
END $$;
SELECT format('CREATE ROLE cafe_historical_qualification LOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD %L', :'historical_password') \gexec
-- Prepare disposable PUBLIC ACLs before the 02500 baseline; no PUBLIC privilege changes here.
REVOKE CREATE,TEMPORARY ON DATABASE cafe_qualification FROM cafe_historical_qualification;
REVOKE CREATE ON SCHEMA public FROM cafe_historical_qualification;
GRANT CONNECT ON DATABASE cafe_qualification TO cafe_historical_qualification;
GRANT USAGE ON SCHEMA public TO cafe_historical_qualification;
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM cafe_historical_qualification;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM cafe_historical_qualification;
-- Exact pre-existing platform/ordinary drawer substrate; no IAM/ERP map/period/account
-- mutation and no direct private historical or journal/line/movement writes.
GRANT SELECT ON public.branches,public.branch_members,public.branch_grants,public.branch_features,
 public.named_users,public.sessions,public.role_assignments,public.role_permissions,public.branch_roles,
 public.platform_device,public.platform_recovery_hold,public.mutation_receipts,public.audit_entries,public.outbox,public.branch_sequences,
 public.sales_register,public.sales_shift,public.sales_approval,public.sales_approval_context,
 public.sales_drawer_operation,public.sales_drawer_recovery_review,public.sales_cash_movement,public.sales_exchange,
 public.sales_mixed_intent,public.sales_delivery_recovery_review,public.sales_delivery_recovery_approval,public.sales_delivery_recovery_resolution,
 public.platform_recovery_proof,public.erp_period,public.erp_posting_map,public.erp_account,
 public.erp_journal,public.erp_journal_line TO cafe_historical_qualification;
GRANT UPDATE ("Id") ON public.branches TO cafe_historical_qualification;
GRANT UPDATE (version,state) ON public.sales_shift TO cafe_historical_qualification;
-- Existing FOR UPDATE of intent rows requires an UPDATE column; the ordinary
-- immutable identity trigger rejects actual changes to operation_id.
GRANT UPDATE (operation_id) ON public.sales_drawer_operation TO cafe_historical_qualification;
GRANT UPDATE (consumed_at) ON public.sales_approval TO cafe_historical_qualification;
GRANT INSERT (branch_id,approval_id,shift_id,sale_id,action,request_digest,requested_by,approved_by,approved_session_id,expires_at) ON public.sales_approval TO cafe_historical_qualification;
GRANT INSERT (branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos) ON public.sales_approval_context TO cafe_historical_qualification;
GRANT INSERT (branch_id,operation_id,shift_id,custody_epoch,actor_id,terminal_id,kind,amount_centavos,reason,state,approval_id,created_at,finance_required) ON public.sales_drawer_operation TO cafe_historical_qualification;
GRANT INSERT (branch_id,review_id,operation_id,shift_id,shift_version,drawer_id,terminal_id,custody_epoch,original_actor_id,original_business_date,intent_digest,observer_id,observation,observed_direction,observed_centavos,observed_effect_at,evidence_reference,reason,evidence_digest,created_at) ON public.sales_drawer_recovery_review TO cafe_historical_qualification;
GRANT INSERT (branch_id,action,source_id,actor_id,session_id,resource,key,command_json,command_digest,evidence_json,intent_json,result_json) ON public.platform_recovery_proof TO cafe_historical_qualification;
GRANT INSERT ("BranchId","Operation","Key","Digest","Result","ActorId","Resource","SourceId") ON public.mutation_receipts TO cafe_historical_qualification;
GRANT INSERT ("Id","ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation","OccurredAt") ON public.audit_entries TO cafe_historical_qualification;
GRANT INSERT ("Id","BranchId","Sequence","Type","Payload","OccurredAt") ON public.outbox TO cafe_historical_qualification;
GRANT INSERT (branch_id,last_sequence),UPDATE(last_sequence) ON public.branch_sequences TO cafe_historical_qualification;
GRANT EXECUTE ON FUNCTION
 public.historical_fence_begin(),
 public.historical_check_scope(uuid,uuid,uuid,text),
 public.historical_has_mapping(uuid,uuid,uuid,uuid),
 public.historical_read_mapping(uuid,uuid,uuid,text,uuid),
 public.historical_preflight_capture(uuid,uuid,uuid,uuid,bigint,text),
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
 IF bad<>0 OR EXISTS(SELECT 1 FROM pg_roles WHERE rolname=role_name AND (NOT rolcanlogin OR rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)) THEN RAISE EXCEPTION 'Role isolation violated'; END IF;
 IF has_database_privilege(role_name,current_database(),'CREATE') OR has_database_privilege(role_name,current_database(),'TEMP') OR has_schema_privilege(role_name,'public','CREATE') THEN RAISE EXCEPTION 'Qualification login may not create objects'; END IF;
 IF EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND
 (has_table_privilege(role_name,c.oid,'DELETE') OR has_table_privilege(role_name,c.oid,'TRUNCATE') OR has_table_privilege(role_name,c.oid,'TRIGGER')
 OR c.relowner=(SELECT oid FROM pg_roles WHERE rolname=role_name)
 OR (c.relname NOT IN ('sales_approval','sales_approval_context','sales_drawer_operation','sales_drawer_recovery_review','platform_recovery_proof','mutation_receipts','audit_entries','outbox','branch_sequences') AND has_any_column_privilege(role_name,c.oid,'INSERT'))
 OR (c.relname NOT IN ('branches','sales_shift','sales_drawer_operation','sales_approval','branch_sequences') AND has_any_column_privilege(role_name,c.oid,'UPDATE')))) THEN RAISE EXCEPTION 'Unexpected effective DML/ownership'; END IF;
 IF EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relname IN ('platform_historical_fence','erp_drawer_mapping_evidence','sales_drawer_recovery_approval','sales_drawer_recovery_resolution','platform_historical_mutation') AND has_any_column_privilege(role_name,c.oid,'SELECT')) THEN RAISE EXCEPTION 'Direct private evidence read forbidden'; END IF;
 IF EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname NOT IN ('historical_fence_begin','historical_check_scope','historical_has_mapping','historical_read_mapping','historical_preflight_capture','historical_capture','historical_capture_replay','historical_preview','historical_issue','historical_validate','historical_consume','historical_stage','historical_post','historical_seal','historical_bind_receipt','historical_replay') AND has_function_privilege(role_name,p.oid,'EXECUTE')) THEN RAISE EXCEPTION 'Unlisted historical capability'; END IF;
 IF EXISTS(SELECT 1 FROM pg_roles r CROSS JOIN pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE r.rolname='cafe_runtime' AND n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname<>'historical_fence_begin' AND has_function_privilege(r.rolname,p.oid,'EXECUTE')) THEN RAISE EXCEPTION 'Ordinary runtime historical capability'; END IF;
END $$;
COMMIT;
-- Harness MUST open a new authenticated connection as the login (not SET ROLE).
-- QualificationRoleVerify.sql exercises effective connection and direct denials.
\unset historical_password
