\set ON_ERROR_STOP on
-- Synthetic disposable database BEFORE establishing the 02500 baseline.
BEGIN;
DO $$ BEGIN IF current_database()<>'cafe_qualification' OR current_user<>'cafe' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolsuper) OR to_regclass('public.platform_historical_mutation') IS NOT NULL THEN RAISE EXCEPTION 'Disposable pre-02600 owner required'; END IF; END $$;
REVOKE CREATE,TEMPORARY ON DATABASE cafe_qualification FROM PUBLIC;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
COMMIT;
