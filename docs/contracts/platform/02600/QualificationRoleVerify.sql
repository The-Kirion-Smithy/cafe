\set ON_ERROR_STOP on
-- Execute over a separately authenticated TCP connection as cafe_historical_qualification.
BEGIN;
DO $$
DECLARE t text; col text; denied boolean;
BEGIN
 IF current_database()<>'cafe_qualification' OR current_user<>'cafe_historical_qualification' OR session_user<>current_user THEN RAISE EXCEPTION 'Effective independent qualification login required'; END IF;
 IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolcanlogin AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls) OR EXISTS(SELECT 1 FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname=current_user) OR roleid=(SELECT oid FROM pg_roles WHERE rolname=current_user)) THEN RAISE EXCEPTION 'Qualification role drift'; END IF;
 PERFORM public.historical_fence_begin();
 IF public.historical_check_scope(NULL,NULL,NULL,NULL) IS DISTINCT FROM false THEN RAISE EXCEPTION 'Null scope accepted'; END IF;
 FOREACH t IN ARRAY ARRAY['platform_historical_fence','erp_drawer_mapping_evidence','sales_drawer_recovery_approval','sales_drawer_recovery_resolution','platform_historical_mutation','erp_journal','erp_journal_line','sales_cash_movement'] LOOP
  IF has_any_column_privilege(current_user,'public.'||t,'INSERT') OR has_any_column_privilege(current_user,'public.'||t,'UPDATE') OR has_table_privilege(current_user,'public.'||t,'DELETE') OR has_table_privilege(current_user,'public.'||t,'TRUNCATE') THEN RAISE EXCEPTION 'Effective direct DML allowed: %',t; END IF;
  denied:=false; BEGIN EXECUTE format('INSERT INTO public.%I DEFAULT VALUES',t); EXCEPTION WHEN insufficient_privilege THEN denied:=true; END;
  IF NOT denied THEN RAISE EXCEPTION 'Direct insert not privilege-refused: %',t; END IF;
  SELECT a.attname INTO STRICT col FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relname=t AND a.attnum=1 AND NOT a.attisdropped;
  denied:=false; BEGIN EXECUTE format('UPDATE public.%I SET %I=%I WHERE false',t,col,col); EXCEPTION WHEN insufficient_privilege THEN denied:=true; END;
  IF NOT denied THEN RAISE EXCEPTION 'Direct update not privilege-refused: %',t; END IF;
  denied:=false; BEGIN EXECUTE format('DELETE FROM public.%I WHERE false',t); EXCEPTION WHEN insufficient_privilege THEN denied:=true; END;
  IF NOT denied THEN RAISE EXCEPTION 'Direct delete not privilege-refused: %',t; END IF;
  denied:=false; BEGIN EXECUTE format('TRUNCATE public.%I',t); EXCEPTION WHEN insufficient_privilege THEN denied:=true; END;
  IF NOT denied THEN RAISE EXCEPTION 'Direct truncate not privilege-refused: %',t; END IF;
 END LOOP;
 denied:=false; BEGIN PERFORM public.historical_hash(''::bytea); EXCEPTION WHEN insufficient_privilege THEN denied:=true; END;
 IF NOT denied THEN RAISE EXCEPTION 'Private canonical helper directly executable'; END IF;
END $$;
ROLLBACK;
