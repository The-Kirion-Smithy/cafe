# Café ERP — Operator Backup, Restoration & Authorized Reactivation Runbook

This runbook governs the online M01 backup → isolated restore → authenticated recovery approval → authorized reactivation → operational restart lifecycle using `deploy/database-recovery.sh`.

> **Authority & Security Guarantees**
> - Ordinary runtime credentials (`cafe_operational_runtime`, `cafe_runtime`, `cafe_beta_stage_runtime`) have **read-only (`SELECT`)** access to `platform_recovery_event` and `platform_recovery_release` and **cannot** authorize or record a recovery release.
> - Every restore creates a fresh, immutable `platform_recovery_event` row and atomically revokes all active `sessions` and `platform_device` credentials.
> - `platform_recovery_event`, `platform_recovery_release`, and legacy `platform_recovery_hold` are permanently append-only/immutable (`prevent_audit_mutation()` triggers).
> - All startup verifiers (`OperationalDatabase`, `OperationalStage`, `ProductionDatabase`) refuse startup if any `platform_recovery_event` lacks a matching valid `platform_recovery_release` (or if legacy `platform_recovery_hold` is populated).

---

## 1. Populated Database Backup (`cafe_backup`)
```bash
PGUSER=cafe_backup PGDATABASE=<source_db> \
  deploy/database-recovery.sh backup /secure/path/cafe-backup.dump
```
Verifies archive readability (`pg_restore --list`) and writes `.sha256` and `.source` sidecar files.

## 2. Isolated Restoration & Automatic Hold (`cafe_migrator`)
Create a fresh empty target database owned by `cafe_migrator`, revoke `PUBLIC` database/schema privileges, and run:
```bash
PGUSER=cafe_migrator PGDATABASE=<new_target_db> CAFE_RESTORE_ACK=isolated-new-database \
  deploy/database-recovery.sh restore /secure/path/cafe-backup.dump
```
This atomically:
1. Restores the verified archive (refusing original database or digest mismatch).
2. Revokes all active `sessions` and `platform_device` credentials.
3. Computes the canonical reconciliation digest (`active_devices`, `active_sessions`, `journals`, `open_shifts`, `sales_orders`, `stock_value_centavos`, `unbalanced_journals`).
4. Inserts a unique `platform_recovery_event` row (`RESTORE_ID`, `BACKUP_SHA256`, `RECONCILIATION_SHA256`).
5. Leaves the database **held** — operational startup is refused until Step 4 completes.

Apply least-privilege runtime grants (`deploy/operational/render-grants.py`) as `cafe_migrator`.

## 3. Independent Authority Approval (Offline Key Independent of DB Credentials)
After verifying `BACKUP_SHA256` and `RECONCILIATION` (`unbalanced_journals=0`, `active_sessions=0`, `active_devices=0`), the trusted independent recovery authority signs the exact restore instance using an external key file (`CAFE_RECOVERY_AUTHORITY_KEY_FILE`, ≥ 16 bytes, never stored in the database or git):
```bash
CAFE_RECOVERY_AUTHORITY_KEY_FILE=/secure/recovery-authority.key \
  deploy/database-recovery.sh approve \
    "$RESTORE_ID" "$BACKUP_SHA256" "$RECONCILIATION_SHA256" \
    "$TARGET_DB" "$APPROVAL_AUTHORITY" "$APPROVAL_REFERENCE"
```

## 4. Authorized Reactivation Release (`cafe_migrator`)
```bash
PGUSER=cafe_migrator PGDATABASE=<new_target_db> \
CAFE_RELEASE_ACK=authorized-recovery-release \
CAFE_RECOVERY_AUTHORITY_KEY_FILE=/secure/recovery-authority.key \
  deploy/database-recovery.sh release \
    "$RESTORE_ID" "$APPROVAL_AUTHORITY" "$APPROVAL_REFERENCE" \
    "$APPROVAL_HMAC_SHA256" "Verified backup, balances and credential revocation"
```
Fails closed on forged HMAC, reconciliation drift, mismatched digest, stale restore, duplicate/replayed `restore_id` or `approval_reference`, unbalanced journals, or unrevoked sessions/devices.

## 5. Safe Operational Restart & Fresh Credential Enrollment
1. Start `Cafe.Api` in `Operational` mode against `<new_target_db>` and verify `GET /health/ready` returns `200 {"status":"ready"}`.
2. Confirm pre-restore session cookies return `401` and pre-restore paired devices return `403`.
3. Sign in with fresh named credentials, issue a new one-time device pairing credential in `#/devices`, pair the terminal, and resume normal café operations.
4. Any subsequent restore from a later backup inserts a new `platform_recovery_event` row (retaining all prior event/release history) and requires fresh independent approval before restart.
