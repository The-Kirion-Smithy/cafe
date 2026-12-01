#!/usr/bin/env bash
# Synthetic CI only; backup contents never uploaded. Source has actual named HTTP business data.
set -euo pipefail
umask 077
[[ "${PGDATABASE:-}" == cafe_qualification ]] || exit 1
export PGHOST=127.0.0.1 PGUSER=cafe PGPASSWORD=synthetic_ci_only
evidence=${1:?evidence directory}
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
psql -X -v ON_ERROR_STOP=1 <<'SQL'
CREATE ROLE cafe_migrator LOGIN NOINHERIT PASSWORD 'synthetic_migrator_only';
CREATE ROLE cafe_runtime LOGIN NOINHERIT PASSWORD 'synthetic_runtime_only';
CREATE ROLE cafe_backup LOGIN NOINHERIT PASSWORD 'synthetic_backup_only';
GRANT USAGE ON SCHEMA public TO cafe_backup;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO cafe_backup;
CREATE DATABASE cafe_recovery_ci;
SQL
PGDATABASE=cafe_recovery_ci psql -X -v ON_ERROR_STOP=1 -f deploy/database-roles-prepare.sql
archive="$scratch/cafe.dump"
# Match server major using disposable client image; no production secrets.
client(){ docker run --rm --network host --user "$(id -u):$(id -g)" -e PGHOST -e PGDATABASE -e PGUSER -e PGPASSWORD -e CAFE_RESTORE_ACK -v "$scratch:$scratch" -v "$PWD/deploy:/scripts:ro" postgres:17 bash /scripts/database-recovery.sh "$@"; }
PGUSER=cafe_backup PGPASSWORD=synthetic_backup_only client backup "$archive"
cp "$archive.sha256" "$evidence/backup-sha256.txt"
# Negative: refuse source overwrite and tampered archive.
if PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$archive"; then exit 1; fi
cp "$archive" "$scratch/tampered.dump"
cp "$archive.sha256" "$scratch/tampered.dump.sha256"
cp "$archive.source" "$scratch/tampered.dump.source"
printf X >> "$scratch/tampered.dump"
if PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$scratch/tampered.dump"; then exit 1; fi
PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only CAFE_RESTORE_ACK=isolated-new-database client restore "$archive"
PGDATABASE=cafe_recovery_ci PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only psql -X -v ON_ERROR_STOP=1 -f deploy/database-roles-grant.sql
python3 deploy/qualification-recovery-continuation.py restored fresh-canonical "${2:?state file required}" | tee "$evidence/fresh-restore-row-hashes.txt"
