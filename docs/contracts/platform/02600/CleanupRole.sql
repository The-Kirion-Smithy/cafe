\set ON_ERROR_STOP on
-- Only after synthetic qualification, as the disposable owner. Run before
-- destructive clean Down or remove the disposable cluster.
BEGIN;
DO $$ BEGIN IF current_database()<>'cafe_qualification' OR current_user<>'cafe' OR NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolsuper) THEN RAISE EXCEPTION 'Synthetic owner required'; END IF; END $$;
DROP OWNED BY cafe_historical_qualification;
DROP ROLE cafe_historical_qualification;
COMMIT;
