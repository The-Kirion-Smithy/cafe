\set ON_ERROR_STOP on
DO $$
BEGIN
 IF current_user<>'cafe_beta_stage_runtime' OR session_user<>current_user OR current_database()<>'cafe_beta_stage' THEN RAISE EXCEPTION 'Wrong effective identity'; END IF;
 IF has_database_privilege(current_user,current_database(),'CREATE') OR has_database_privilege(current_user,current_database(),'TEMP') OR has_schema_privilege(current_user,'public','CREATE') THEN RAISE EXCEPTION 'Unexpected DDL capability'; END IF;
 IF has_column_privilege(current_user,'public.erp_journal','posting_type','UPDATE') OR has_any_column_privilege(current_user,'public.erp_journal_line','UPDATE') OR has_any_column_privilege(current_user,'public.sales_cash_movement','UPDATE') OR has_any_column_privilege(current_user,'public.platform_recovery_hold','UPDATE') OR has_any_column_privilege(current_user,'public.platform_recovery_proof','INSERT') THEN RAISE EXCEPTION 'Forbidden historical/financial privileges'; END IF;
 BEGIN UPDATE public.erp_journal SET posting_type='forged' WHERE false; RAISE EXCEPTION 'Journal edit accepted'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN DELETE FROM public.erp_journal WHERE false; RAISE EXCEPTION 'Delete accepted'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN TRUNCATE public.erp_journal; RAISE EXCEPTION 'Truncate accepted'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN UPDATE public.erp_account SET active=false WHERE false; RAISE EXCEPTION 'Map/account update accepted'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
 BEGIN CREATE TABLE public.stage_forbidden(id int); RAISE EXCEPTION 'DDL accepted'; EXCEPTION WHEN insufficient_privilege THEN NULL; END;
END $$;
SELECT current_user AS effective_login;
