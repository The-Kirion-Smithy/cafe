#!/usr/bin/env bash
# CI-only known synthetic credentials. Never source this from a production machine.
set -euo pipefail
[[ "${PGDATABASE:-}" == cafe_test ]] || exit 1
runtime(){ PGUSER=cafe_runtime PGPASSWORD=synthetic_runtime_only psql -XqAt -v ON_ERROR_STOP=1 "$@"; }
backup(){ PGUSER=cafe_backup PGPASSWORD=synthetic_backup_only psql -XqAt -v ON_ERROR_STOP=1 "$@"; }
deny(){ local label=$1 sql=$2; shift 2; if "$@" -c "$sql" >/dev/null 2>&1; then echo "Unexpected success: $label" >&2; exit 1; fi; echo "$label: denied"; }
test "$(runtime -c 'SELECT current_user')" = cafe_runtime
test "$(backup -c 'SELECT current_user')" = cafe_backup
runtime -c 'SELECT count(*) FROM "__EFMigrationsHistory"' >/dev/null
backup -c 'SELECT count(*) FROM erp_journal' >/dev/null
deny runtime-DDL 'CREATE TABLE public.forbidden(id int)' runtime
deny runtime-temp 'CREATE TEMP TABLE forbidden(id int)' runtime
deny runtime-trigger-bypass 'ALTER TABLE audit_entries DISABLE TRIGGER ALL' runtime
deny runtime-audit-update 'UPDATE audit_entries SET "Reason"="Reason"' runtime
deny runtime-audit-delete 'DELETE FROM audit_entries' runtime
deny runtime-audit-truncate 'TRUNCATE audit_entries' runtime
deny runtime-journal-write 'DELETE FROM erp_journal' runtime
deny runtime-migration-write 'DELETE FROM "__EFMigrationsHistory"' runtime
deny runtime-role-escalation 'SET ROLE cafe_migrator' runtime
deny runtime-recovery-hold 'DELETE FROM platform_recovery_hold' runtime
deny backup-write 'DELETE FROM sessions' backup
deny backup-DDL 'CREATE TABLE public.forbidden(id int)' backup
deny backup-role-escalation 'SET ROLE cafe_migrator' backup
echo 'Separate runtime/migration/backup privilege negatives PASS'
