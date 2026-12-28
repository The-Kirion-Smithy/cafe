# Café ERP — Authorized Database Recovery & Reactivation Runbook

## Security & Custody Principles
- **Atomic, Fail-Closed Restore:** `deploy/database-recovery.sh restore` revokes `CONNECT` from `PUBLIC` and `cafe_operational_runtime` BEFORE importing any data, verifies zero other connections and an empty destination schema, and executes schema/data import, session revocation (`sessions`), device revocation (`platform_device`), canonical reconciliation digest computation, and `platform_recovery_event` insertion inside **one single PostgreSQL transaction** (`--single-transaction`). Any failure or interruption rolls back the entire restore, leaving the destination database empty.
- **Asymmetric Separation of Authority (ECDSA P-256):**
  - The independent Recovery Authority holds the **private signing key** (`CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE`) strictly offline. Neither `cafe_operational_runtime` nor routine `cafe_migrator` `release` execution ever receives the private key.
  - The operational host (`Cafe.Api`) and `database-recovery.sh release` are provisioned with the external **public verification key** (`CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE`, plus optional `CAFE_RECOVERY_AUTHORITY_IDENTITY`).
  - `RecoveryApprovalVerifier.VerifyAsync` enforces cryptographic ECDSA P-256 signature verification at the authoritative startup boundary on every restored database. A direct `INSERT` into `platform_recovery_release` with syntactically valid but unsigned or forged data is refused at startup.
- **Immutability & Replay Fences:** Both `platform_recovery_event` and `platform_recovery_release` are append-only (`prevent_audit_mutation()` blocks `UPDATE`, `DELETE`, `TRUNCATE`). Every subsequent restore creates a new `platform_recovery_event` row, preserves prior history, re-engages the startup hold, and requires a fresh `approval_reference` and fresh ECDSA signature. Legacy `platform_recovery_hold` remains an unconditional hard hold.
- **Trust Boundary:** This design defends against unauthenticated releases, forged direct DB records, replayed/stale approvals, and unisolated/partial restores; it does not claim resistance against a fully compromised host OS or database superuser.
- **Stage Profile Note:** The preexisting 25-migration `OperationalStaging` profile compatibility is tracked separately under Track Y and remains fail-closed.

## Step-by-Step Procedure

### 1. Provision Offline Recovery Authority Keypair (One-Time, Outside Repo & Runtime)
```bash
openssl ecparam -name prime256v1 -genkey -noout -out /secure/offline/recovery-authority-private.pem
chmod 600 /secure/offline/recovery-authority-private.pem
openssl pkey -in /secure/offline/recovery-authority-private.pem -pubout -out /etc/cafe/recovery-authority-public.pem
chmod 644 /etc/cafe/recovery-authority-public.pem
```

### 2. Take Verified Backup (`cafe_backup`)
```bash
PGUSER=cafe_backup PGDATABASE=<source_db> deploy/database-recovery.sh backup /secure/backups/<name>.dump
```

### 3. Prepare Empty Isolated Target Database & Run Atomic Restore (`cafe_migrator`)
```bash
psql -U postgres -c "CREATE DATABASE <target_db> OWNER cafe_migrator;"
psql -U postgres -d <target_db> -c "CREATE EXTENSION IF NOT EXISTS btree_gist; REVOKE CREATE ON SCHEMA public FROM PUBLIC;"

PGUSER=cafe_migrator PGDATABASE=<target_db> CAFE_RESTORE_ACK=isolated-new-database \
  deploy/database-recovery.sh restore /secure/backups/<name>.dump
```
Record the printed `RESTORE_ID`, `SOURCE_DATABASE`, `TARGET_DATABASE`, `BACKUP_SHA256`, `RECONCILIATION`, and `RECONCILIATION_SHA256`.

### 4. Independent Offline Authority Approval (Private Key Offline)
```bash
CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE=/secure/offline/recovery-authority-private.pem \
  deploy/database-recovery.sh approve \
    "<RESTORE_ID>" "<BACKUP_SHA256>" "<RECONCILIATION_SHA256>" \
    "<SOURCE_DATABASE>" "<TARGET_DATABASE>" \
    "<APPROVAL_AUTHORITY>" "<APPROVAL_REFERENCE>"
```
This outputs `APPROVAL_SIGNATURE_B64` and `APPROVAL_KEY_SHA256`.

### 5. Authorized Release & Least-Privilege Grants (`cafe_migrator`, Public Key Only)
```bash
PGUSER=cafe_migrator PGDATABASE=<target_db> \
  CAFE_RELEASE_ACK=authorized-recovery-release \
  CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE=/etc/cafe/recovery-authority-public.pem \
  deploy/database-recovery.sh release \
    "<RESTORE_ID>" "<APPROVAL_AUTHORITY>" "<APPROVAL_REFERENCE>" \
    "<APPROVAL_SIGNATURE_B64>" "<RELEASE_REASON>"

python3 deploy/operational/render-grants.py | psql -U cafe_migrator -d <target_db> -v ON_ERROR_STOP=1
psql -U cafe_migrator -d <target_db> -c "GRANT CONNECT ON DATABASE <target_db> TO cafe_operational_runtime;"
```

### 6. Safe Operational Restart & Re-Enrollment
Start `Cafe.Api` with `CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE=/etc/cafe/recovery-authority-public.pem` (and optional `CAFE_RECOVERY_AUTHORITY_IDENTITY=<APPROVAL_AUTHORITY>`).
Verify `GET /health/ready` returns `200 {"status":"ready"}`. All pre-restore sessions (`401`) and pre-restore devices (`403`) are rejected; operators must re-authenticate and re-enroll terminals via `#/devices`.
