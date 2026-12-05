\set ON_ERROR_STOP on
-- Dedicated new database only. Set unique passwords separately with psql \password.
CREATE ROLE cafe_migrator LOGIN NOINHERIT;
CREATE ROLE cafe_operational_runtime LOGIN NOINHERIT;
CREATE ROLE cafe_backup LOGIN NOINHERIT;
ALTER DATABASE cafe OWNER TO cafe_migrator;
REVOKE ALL ON DATABASE cafe FROM PUBLIC;
GRANT CONNECT, CREATE ON DATABASE cafe TO cafe_migrator;
GRANT CONNECT ON DATABASE cafe TO cafe_operational_runtime, cafe_backup;
ALTER SCHEMA public OWNER TO cafe_migrator;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO cafe_operational_runtime, cafe_backup;
