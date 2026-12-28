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

canonical_payload() {
 printf 'cafe-recovery-release-v1|%s|%s|%s|%s|%s|%s|%s' "$1" "$2" "$3" "$4" "$5" "$6" "$7"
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

  # Enforce database-level isolation BEFORE importing any data:
  # revoke runtime/PUBLIC CONNECT and verify no other active sessions or existing objects exist.
  psql -X -v ON_ERROR_STOP=1 <<'SQL'
DO $$
DECLARE db text := current_database();
BEGIN
 EXECUTE format('REVOKE ALL ON DATABASE %I FROM PUBLIC', db);
 IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname = 'cafe_operational_runtime') THEN
  EXECUTE format('REVOKE CONNECT ON DATABASE %I FROM cafe_operational_runtime', db);
 END IF;
 IF EXISTS(SELECT 1 FROM pg_roles WHERE rolname = 'cafe_runtime') THEN
  EXECUTE format('REVOKE CONNECT ON DATABASE %I FROM cafe_runtime', db);
 END IF;
END$$;
SQL

  isolated=$(psql -XqAt -v ON_ERROR_STOP=1 <<'SQL'
SELECT (
  NOT has_database_privilege('public', current_database(), 'CONNECT')
  AND (NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_operational_runtime')
       OR NOT has_database_privilege('cafe_operational_runtime', current_database(), 'CONNECT'))
  AND (NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='cafe_runtime')
       OR NOT has_database_privilege('cafe_runtime', current_database(), 'CONNECT'))
  AND (SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()) = 0
  AND (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
       WHERE n.nspname='public' AND c.relkind IN ('r','p','v','m','S')) = 0
);
SQL
)
  [[ "$isolated" == "t" ]] || { echo 'Destination database is not isolated and empty; refusing restore' >&2; exit 1; }

  restore_id=$(new_uuid)
  sql_tmp=$(mktemp)
  trap 'rm -f "$sql_tmp"' EXIT

  # Build one atomic SQL transaction: schema+data restore -> session/device revocation -> reconciliation -> recovery hold event.
  # Any failure or interruption rolls back the entire transaction, leaving the destination database empty.
  pg_restore --no-owner --no-privileges --no-comments --file="$sql_tmp" "$archive"
  cat >> "$sql_tmp" <<'SQL'

SET search_path TO public;
UPDATE sessions SET "Revoked"=true WHERE NOT "Revoked";
UPDATE platform_device d SET revoked_at=clock_timestamp(), revoked_by=d.issued_by WHERE d.revoked_at IS NULL;
WITH recon AS (
 SELECT string_agg(k || '=' || v, ';' ORDER BY k) AS line FROM (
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
 ) s
)
INSERT INTO platform_recovery_event(restore_id,backup_sha256,source_database,target_database,restored_at,reconciliation_sha256,reason)
SELECT :'restore_id'::uuid, :'digest', :'src_db', :'dst_db', clock_timestamp(),
       encode(sha256(convert_to(recon.line, 'UTF8')), 'hex'),
       'Offline restore: independent custody and financial reconciliation required'
FROM recon;
SQL

  psql -X --single-transaction -v ON_ERROR_STOP=1 \
   -v restore_id="$restore_id" \
   -v digest="$digest" \
   -v src_db="$src_db" \
   -v dst_db="$PGDATABASE" \
   -f "$sql_tmp"

  recon_line=$(canonical_reconciliation)
  recon_sha=$(psql -XqAt -v ON_ERROR_STOP=1 -v restore_id="$restore_id" <<'SQL'
SELECT reconciliation_sha256 FROM platform_recovery_event WHERE restore_id = :'restore_id'::uuid;
SQL
)
  echo "RESTORE_ID=$restore_id"
  echo "SOURCE_DATABASE=$src_db"
  echo "TARGET_DATABASE=$PGDATABASE"
  echo "BACKUP_SHA256=$digest"
  echo "RECONCILIATION=$recon_line"
  echo "RECONCILIATION_SHA256=$recon_sha"
  echo 'Atomic isolated restore complete; runtime CONNECT revoked and recovery hold ACTIVE; independent ECDSA authority approval required before release'
 ;;
 approve)
  restore_id=${2:?restore_id required}
  backup_sha=${3:?backup_sha256 required}
  recon_sha=${4:?reconciliation_sha256 required}
  source_db=${5:?source_database required}
  target_db=${6:?target_database required}
  authority=${7:?approval_authority required}
  approval_ref=${8:?approval_reference required}
  : "${CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE:?Offline recovery authority ECDSA P-256 private key file required}"
  [[ -r "$CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE" && -s "$CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE" ]] || { echo 'Readable private key file required' >&2; exit 1; }
  sig_tmp=$(mktemp)
  trap 'rm -f "$sig_tmp"' EXIT
  canonical_payload "$restore_id" "$backup_sha" "$recon_sha" "$source_db" "$target_db" "$authority" "$approval_ref" \
   | openssl dgst -sha256 -sign "$CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE" -out "$sig_tmp"
  sig_b64=$(openssl base64 -A -in "$sig_tmp")
  key_sha=$(openssl pkey -in "$CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE" -pubout -outform DER | sha256sum | cut -d' ' -f1)
  echo "APPROVAL_ALGORITHM=ECDSA-P256-SHA256"
  echo "APPROVAL_KEY_SHA256=$key_sha"
  echo "APPROVAL_SIGNATURE_B64=$sig_b64"
 ;;
 release)
  : "${PGDATABASE:?Explicit target database required}"
  : "${PGUSER:?Explicit dedicated database role required}"
  restore_id=${2:?restore_id required}
  authority=${3:?approval_authority required}
  approval_ref=${4:?approval_reference required}
  approval_sig_b64=${5:?approval_signature_b64 required}
  reason=${6:?release reason required}
  [[ "$PGUSER" == cafe_migrator && "${CAFE_RELEASE_ACK:-}" == authorized-recovery-release ]] || { echo 'Offline migrator and explicit recovery release acknowledgement required' >&2; exit 1; }
  : "${CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE:?Provisioned external recovery authority ECDSA P-256 public key file required}"
  [[ -r "$CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE" && -s "$CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE" ]] || { echo 'Readable provisioned public key file required' >&2; exit 1; }
  ev_row=$(psql -XqAt -v ON_ERROR_STOP=1 -v restore_id="$restore_id" <<'SQL'
SELECT backup_sha256 || '|' || reconciliation_sha256 || '|' || source_database || '|' || target_database FROM platform_recovery_event WHERE restore_id = :'restore_id'::uuid;
SQL
)
  [[ -n "$ev_row" ]] || { echo 'Recovery event not found' >&2; exit 1; }
  IFS='|' read -r ev_backup_sha ev_recon_sha ev_source_db ev_target_db <<< "$ev_row"
  [[ "$ev_target_db" == "$PGDATABASE" ]] || { echo 'Target database mismatch for recovery event' >&2; exit 1; }
  live_recon=$(canonical_reconciliation)
  live_recon_sha=$(printf '%s' "$live_recon" | sha256sum | cut -d' ' -f1)
  [[ "$live_recon_sha" == "$ev_recon_sha" ]] || { echo "Reconciliation digest mismatch: expected $ev_recon_sha, got $live_recon_sha" >&2; exit 1; }
  sig_tmp=$(mktemp)
  trap 'rm -f "$sig_tmp"' EXIT
  printf '%s' "$approval_sig_b64" | openssl base64 -d -A -out "$sig_tmp"
  canonical_payload "$restore_id" "$ev_backup_sha" "$ev_recon_sha" "$ev_source_db" "$PGDATABASE" "$authority" "$approval_ref" \
   | openssl dgst -sha256 -verify "$CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE" -signature "$sig_tmp" >/dev/null 2>&1 \
   || { echo 'Invalid or forged recovery approval ECDSA signature' >&2; exit 1; }
  pub_key_sha=$(openssl pkey -pubin -in "$CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE" -outform DER | sha256sum | cut -d' ' -f1)
  sig_sha=$(sha256sum "$sig_tmp" | cut -d' ' -f1)
  release_id=$(new_uuid)
  psql -X -v ON_ERROR_STOP=1 \
   -v release_id="$release_id" \
   -v restore_id="$restore_id" \
   -v backup_sha="$ev_backup_sha" \
   -v recon_sha="$ev_recon_sha" \
   -v authority="$authority" \
   -v approval_ref="$approval_ref" \
   -v sig_sha="$sig_sha" \
   -v pub_key_sha="$pub_key_sha" \
   -v sig_b64="$approval_sig_b64" \
   -v reason="$reason" <<'SQL'
INSERT INTO platform_recovery_release(release_id,restore_id,backup_sha256,reconciliation_sha256,approval_authority,approval_reference,approval_hmac_sha256,approval_key_sha256,approval_algorithm,approval_signature_b64,released_at,reason)
VALUES(:'release_id'::uuid, :'restore_id'::uuid, :'backup_sha', :'recon_sha', :'authority', :'approval_ref', :'sig_sha', :'pub_key_sha', 'ECDSA-P256-SHA256', :'sig_b64', clock_timestamp(), :'reason');
SQL
  echo "RELEASE_ID=$release_id"
  echo "APPROVAL_KEY_SHA256=$pub_key_sha"
  echo "RECONCILIATION=$live_recon"
  echo 'Authorized ECDSA-authenticated recovery release recorded; apply least-privilege grants and grant runtime CONNECT before operational startup'
 ;;
 *) echo 'Usage: database-recovery.sh backup|restore|approve|release ...' >&2; exit 2 ;;
esac
