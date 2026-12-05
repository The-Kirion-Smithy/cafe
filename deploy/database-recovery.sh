#!/usr/bin/env bash
set -euo pipefail
umask 077
mode=${1:-}

canonical_reconciliation() {
 psql -XqAt -v ON_ERROR_STOP=1 <<'SQL'
SELECT string_agg(k || '=' || v, ';' ORDER BY k) FROM (
  SELECT 'active_devices' AS k, count(*)::text AS v FROM platform_device WHERE revoked_at IS NULL
  UNION ALL SELECT 'active_sessions', count(*)::text FROM sessions WHERE NOT "Revoked"
  UNION ALL SELECT 'journals', count(*)::text FROM erp_journal
  UNION ALL SELECT 'open_shifts', count(*)::text FROM sales_shift WHERE state <> 'Closed'
  UNION ALL SELECT 'sales_orders', count(*)::text FROM sales_order
  UNION ALL SELECT 'stock_value_centavos', coalesce(sum(value_centavos), 0)::text FROM erp_stock_balance
  UNION ALL SELECT 'unbalanced_journals', count(*)::text FROM (
    SELECT branch_id, journal_id FROM erp_journal_line GROUP BY branch_id, journal_id
    HAVING sum(debit_centavos) <> sum(credit_centavos)
  ) u
) s;
SQL
}

new_uuid() {
 if [[ -r /proc/sys/kernel/random/uuid ]]; then
  cat /proc/sys/kernel/random/uuid
 elif command -v uuidgen >/dev/null 2>&1; then
  uuidgen | tr '[:upper:]' '[:lower:]'
 else
  local h
  h=$(openssl rand -hex 16)
  printf '%s-%s-4%s-a%s-%s\n' "${h:0:8}" "${h:8:4}" "${h:13:3}" "${h:17:3}" "${h:20:12}"
 fi
}

hmac_hex() {
 local key_file=$1
 local payload=$2
 [[ -r "$key_file" && -s "$key_file" ]] || { echo 'External recovery authority key file required' >&2; exit 1; }
 local key
 key=$(tr -d '\r\n' < "$key_file")
 (( ${#key} >= 16 )) || { echo 'Recovery authority key must be at least 16 bytes' >&2; exit 1; }
 printf '%s' "$payload" | openssl dgst -sha256 -hmac "$key" | awk '{print $NF}'
}

case "$mode" in
 backup)
  : "${PGDATABASE:?Explicit source database required}"
  : "${PGUSER:?Explicit dedicated database role required}"
  archive=${2:?Archive path required}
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
  : "${PGDATABASE:?Explicit target database required}"
  : "${PGUSER:?Explicit dedicated database role required}"
  archive=${2:?Archive path required}
  [[ "$PGUSER" == cafe_migrator && "${CAFE_RESTORE_ACK:-}" == isolated-new-database ]] || { echo 'Offline migrator and explicit isolated restore acknowledgement required' >&2; exit 1; }
  src_db=$(cat "$archive.source")
  [[ "$PGDATABASE" != "$src_db" ]] || { echo 'Refusing original database restore' >&2; exit 1; }
  digest=$(cat "$archive.sha256")
  [[ "$digest" =~ ^[a-f0-9]{64}$ && "$digest" == "$(sha256sum "$archive" | cut -d' ' -f1)" ]] || { echo 'Backup digest mismatch' >&2; exit 1; }
  [[ "$(psql -XqAt -v ON_ERROR_STOP=1 -c "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p','v','m','S')")" == 0 ]] || { echo 'Destination is not empty' >&2; exit 1; }
  pg_restore --exit-on-error --single-transaction --no-owner --no-privileges --no-comments --dbname="$PGDATABASE" "$archive"
  restore_id=$(new_uuid)
  psql -X -v ON_ERROR_STOP=1 <<'SQL'
BEGIN;
UPDATE sessions SET "Revoked"=true WHERE NOT "Revoked";
UPDATE platform_device d SET revoked_at=clock_timestamp(), revoked_by=d.issued_by WHERE d.revoked_at IS NULL;
COMMIT;
SQL
  recon_line=$(canonical_reconciliation)
  recon_sha=$(printf '%s' "$recon_line" | sha256sum | cut -d' ' -f1)
  psql -X -v ON_ERROR_STOP=1 \
   -v restore_id="$restore_id" \
   -v digest="$digest" \
   -v src_db="$src_db" \
   -v dst_db="$PGDATABASE" \
   -v recon_sha="$recon_sha" <<'SQL'
INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason)
VALUES(:'restore_id'::uuid, :'digest', :'src_db', :'dst_db', clock_timestamp(), :'recon_sha',
       'Offline restore: independent custody and financial reconciliation required');
SQL
  echo "RESTORE_ID=$restore_id"
  echo "BACKUP_SHA256=$digest"
  echo "RECONCILIATION=$recon_line"
  echo "RECONCILIATION_SHA256=$recon_sha"
  echo 'Isolated restore complete; recovery hold ACTIVE; independent authority approval required before operational restart'
 ;;
 approve)
  restore_id=${2:?restore_id required}
  backup_sha=${3:?backup_sha256 required}
  recon_sha=${4:?reconciliation_sha256 required}
  target_db=${5:?target_database required}
  authority=${6:?approval_authority required}
  approval_ref=${7:?approval_reference required}
  : "${CAFE_RECOVERY_AUTHORITY_KEY_FILE:?External recovery authority key file required}"
  payload="${restore_id}|${backup_sha}|${recon_sha}|${target_db}|${authority}|${approval_ref}"
  sig=$(hmac_hex "$CAFE_RECOVERY_AUTHORITY_KEY_FILE" "$payload")
  echo "APPROVAL_HMAC_SHA256=$sig"
 ;;
 release)
  : "${PGDATABASE:?Explicit target database required}"
  : "${PGUSER:?Explicit dedicated database role required}"
  restore_id=${2:?restore_id required}
  authority=${3:?approval_authority required}
  approval_ref=${4:?approval_reference required}
  approval_hmac=${5:?approval_hmac_sha256 required}
  reason=${6:?release reason required}
  [[ "$PGUSER" == cafe_migrator && "${CAFE_RELEASE_ACK:-}" == authorized-recovery-release ]] || { echo 'Offline migrator and explicit recovery release acknowledgement required' >&2; exit 1; }
  : "${CAFE_RECOVERY_AUTHORITY_KEY_FILE:?External recovery authority key file required}"
  ev_row=$(psql -XqAt -v ON_ERROR_STOP=1 -v restore_id="$restore_id" <<'SQL'
SELECT backup_sha256 || '|' || reconciliation_sha256 || '|' || target_database FROM platform_recovery_event WHERE restore_id = :'restore_id'::uuid;
SQL
)
  [[ -n "$ev_row" ]] || { echo 'Recovery event not found' >&2; exit 1; }
  IFS='|' read -r ev_backup_sha ev_recon_sha ev_target_db <<< "$ev_row"
  [[ "$ev_target_db" == "$PGDATABASE" ]] || { echo 'Target database mismatch for recovery event' >&2; exit 1; }
  live_recon=$(canonical_reconciliation)
  live_recon_sha=$(printf '%s' "$live_recon" | sha256sum | cut -d' ' -f1)
  [[ "$live_recon_sha" == "$ev_recon_sha" ]] || { echo "Reconciliation digest mismatch: expected $ev_recon_sha, got $live_recon_sha" >&2; exit 1; }
  payload="${restore_id}|${ev_backup_sha}|${ev_recon_sha}|${PGDATABASE}|${authority}|${approval_ref}"
  expected_hmac=$(hmac_hex "$CAFE_RECOVERY_AUTHORITY_KEY_FILE" "$payload")
  [[ "$approval_hmac" == "$expected_hmac" ]] || { echo 'Invalid or forged recovery approval HMAC' >&2; exit 1; }
  release_id=$(new_uuid)
  psql -X -v ON_ERROR_STOP=1 \
   -v release_id="$release_id" \
   -v restore_id="$restore_id" \
   -v backup_sha="$ev_backup_sha" \
   -v recon_sha="$ev_recon_sha" \
   -v authority="$authority" \
   -v approval_ref="$approval_ref" \
   -v approval_hmac="$approval_hmac" \
   -v reason="$reason" <<'SQL'
INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,released_at,reason)
VALUES(:'release_id'::uuid, :'restore_id'::uuid, :'backup_sha', :'recon_sha', :'authority', :'approval_ref', :'approval_hmac', clock_timestamp(), :'reason');
SQL
  echo "RELEASE_ID=$release_id"
  echo "RECONCILIATION=$live_recon"
  echo 'Authorized recovery release recorded; operational startup verification may now proceed'
 ;;
 *) echo 'Usage: database-recovery.sh backup|restore|approve|release ...' >&2; exit 2 ;;
esac
