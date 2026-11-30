#!/usr/bin/env bash
set -euo pipefail
umask 077
: "${PGDATABASE:?Explicit target/source database required}"
: "${PGUSER:?Explicit dedicated database role required}"
mode=${1:-}
archive=${2:?Archive path required}
case "$mode" in
 backup)
  [[ "$PGUSER" == cafe_backup ]] || { echo 'Backup role required' >&2; exit 1; }
  [[ ! -e "$archive" && ! -e "$archive.sha256" && ! -e "$archive.source" ]] || { echo 'Archive path already exists' >&2; exit 1; }
  tmp=$(mktemp "${archive}.tmp.XXXXXX")
  trap 'rm -f "$tmp"' EXIT
  pg_dump --format=custom --no-owner --no-privileges --file="$tmp"
  pg_restore --list "$tmp" >/dev/null
  mv "$tmp" "$archive"
  sha256sum "$archive" | cut -d' ' -f1 > "$archive.sha256"
  printf '%s\n' "$PGDATABASE" > "$archive.source"
  echo 'Backup archive verified readable; secure archive and external integrity record required'
 ;;
 restore)
  [[ "$PGUSER" == cafe_migrator && "${CAFE_RESTORE_ACK:-}" == isolated-new-database ]] || { echo 'Offline migrator and explicit isolated restore acknowledgement required' >&2; exit 1; }
  [[ "$PGDATABASE" != "$(cat "$archive.source")" ]] || { echo 'Refusing original database restore' >&2; exit 1; }
  digest=$(cat "$archive.sha256")
  [[ "$digest" =~ ^[a-f0-9]{64}$ && "$digest" == "$(sha256sum "$archive" | cut -d' ' -f1)" ]] || { echo 'Backup digest mismatch' >&2; exit 1; }
  [[ "$(psql -XqAt -v ON_ERROR_STOP=1 -c "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p','v','m','S')")" == 0 ]] || { echo 'Destination is not empty' >&2; exit 1; }
  pg_restore --exit-on-error --single-transaction --no-owner --no-privileges --dbname="$PGDATABASE" "$archive"
  psql -X -v ON_ERROR_STOP=1 -v digest="$digest" <<'SQL'
BEGIN;
INSERT INTO platform_recovery_hold(singleton,backup_sha256,restored_at,reason)
VALUES(true,:'digest',now(),'Offline restore: independent custody and financial reconciliation required');
UPDATE sessions SET "Revoked"=true WHERE NOT "Revoked";
UPDATE platform_device d SET revoked_at=now(),revoked_by=d.issued_by WHERE d.revoked_at IS NULL;
COMMIT;
SQL
  echo 'Isolated restore complete; recovery hold ACTIVE; no operational restart authorized'
 ;;
 *) echo 'Usage: database-recovery.sh backup|restore ARCHIVE' >&2; exit 2 ;;
esac
