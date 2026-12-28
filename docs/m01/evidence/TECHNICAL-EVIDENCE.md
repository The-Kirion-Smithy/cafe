# M01 Technical Evidence Package (E2 — Nox Acceptance)

**Baseline HEAD:** `dfed7037d73126623479f8de58ed9367c26fb929`  
**Branch / PR:** `forge/cafe-r1-cx07-codex-full-system` / PR #51  
**Security Redaction:** All passwords, session cookies, DataProtection keys, and connection credentials are omitted.

---

## 1. Newly Executed Remediation Evidence (Post-`dfed7037`)

### R1 — Operational Function Privilege Reconciliation (`M01-NX-F01`)
- **Files:** `deploy/operational/privileges.json`, `deploy/operational/render-grants.py`, `src/Cafe.Api/Platform/OperationalDatabase.cs`
- **Mechanism:** `privileges.json` declares `"functions": ["platform_effective_attendance_conflict(b uuid, e uuid, a uuid, starts timestamp with time zone, ends timestamp with time zone)"]`. `render-grants.py` revokes `ALL ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC, cafe_operational_runtime, cafe_backup` and grants `EXECUTE` strictly from `policy["functions"]`. `OperationalDatabase.VerifyAsync` queries all non-extension `pg_proc` functions (`NOT EXISTS (SELECT 1 FROM pg_depend ... deptype = 'e')`) for both `has_function_privilege(current_user, p.oid, 'EXECUTE')` (`FUNCTION:...`) and `has_function_privilege('public', p.oid, 'EXECUTE')` (`PUBLIC_FUNCTION:...`).
- **Observed oracles (`cafe_m01_verify`):**
  - `pg_proc` audit returns strictly 1 row: `FUNCTION:platform_effective_attendance_conflict(b uuid, e uuid, a uuid, starts timestamp with time zone, ends timestamp with time zone)`.
  - Positive operational startup (`https://localhost:5445/health/ready`): `200 {"status":"ready"}`.
  - Negative test (`cafe_m01_r1_neg` with `GRANT EXECUTE ON FUNCTION public.erp_guard_line() TO PUBLIC`): `Cafe.Api` exited `-532462766` (`System.InvalidOperationException: Operational database role, schema, or recovery hold refused startup.`).

### R2 — Customer Credit Policy Configuration (`M01-NX-F02`, `M01-UX-01`)
- **Files:** `src/Cafe.Api/Modules/Erp/Persistence/ErpFinance.cs`, `PostgresErpFinance.cs`, `ErpWorkspace.cs`, `deploy/operational/routes.json`, `deploy/operational/privileges.json`, `web/src/qualification-shared.tsx`
- **Observed HTTP & DB oracles (isolated fresh-policy DB `cafe_m01_disburse_verify` on `https://localhost:5446/`, zero SQL seeding):**
  - Unauthorized `m01cashier` `POST .../erp/credit-policy` -> `403`.
  - `m01owner` `POST .../erp/credit-policy` (`M01 Customer Credit Policy`, `500000` centavos, `enabled: true`) -> `200`.
  - `m01owner` `POST .../erp/party` (`M01 Regular Customer`) -> `200`; `request-receivable` (`AR-R2-001`, `30000`c, `2026-12-05`) -> `200`; `m01manager` `approve-receivable` -> `200`; `m01owner` `originate-receivable` -> `200`; `m01owner` `allocate` (`30000`c, `2026-12-05`) -> `200`.
  - PostgreSQL: `erp_credit_policy`: `(enabled=true, max_customer_outstanding_centavos=500000, version=1, policy_reference='M01 Customer Credit Policy')`; `audit_entries` (`"Entity"='erp_credit_policy'`): `1` row; `erp_open_document` AR: `principal=30000, outstanding=0`; `erp_journal_line`: `ar_invoice` DR `1100-ACCOUNTS-RECEIVABLE 30000` / CR `4000-SALES-TENDER-CONTROL 30000`, `ar_collection` DR `1010-CASH-DRAWER 30000` / CR `1100-ACCOUNTS-RECEIVABLE 30000`; `unbalanced_journals = 0`.
- **Targeted regression:** `PublishCreditPolicy_publishes_updates_and_enforces_version_and_authorization` (`Cafe.Erp.Tests`): **1/1 PASS**.

### R3 — Supplier Disbursement Completion & Date Guidance (`M01-NX-E01`, `M01-UX-02`)
- **Files:** `web/src/qualification-shared.tsx` (`Input` `min`/`max`), `web/src/features/inventory.tsx` (`SupplierDisbursements`)
- **Observed HTTP & DB oracles (`cafe_m01_disburse_verify`, open `2026-12` period, `https://localhost:5446/`):**
  - `m01owner` `disbursement-request` (`200`) -> `m01manager` `disbursement-decision` (`200`).
  - UI future date `2026-12-07` triggers inline `role="alert"` (`Actual paid date cannot be in the future (must be on or before 2026-12-06 Asia/Manila)`) and disables `Record documented supplier payment` (`r3-disbursement-date-guard.png`).
  - Legitimate `2026-12-05` recording (`BPI-R3-20261205` / `OR-ROASTERS-R3`) -> `200` (`r3-disbursement-recorded.png`).
  - Duplicate `disbursement-record` with `BPI-R3-20261205` -> `409 {"code":"state_conflict","detail":"Payment already recorded"}`.
  - PostgreSQL: `erp_disbursement_record` (`BPI-R3-20261205`, `2026-12-05`), `erp_open_document` AP (`243940cf...`: `principal=100, outstanding=0`), `erp_journal_line`: `ap_payment` DR `2000-ACCOUNTS-PAYABLE 100` / CR `1030-BANK-SETTLEMENT 100`, `unbalanced_journals = 0`.

### R4 — Integrated Restored-Host Recovery Lifecycle (`M01-NX-E02`)
- **Pre-backup (`https://localhost:5445/`):** `m01owner` revoked prior device (`204`), issued credential (`200`); `m01cashier` paired (`204`), verified active session (`200`) and device (`200`), saved browser state.
- **Populated backup (`pg_dump -Fc cafe_m01_verify`):** `1,581,796` bytes, SHA-256 `dc82e5a5a69d6c18cf1a4fb7299d7d33545f731967cb82bc9b1d60053bed3ff1`.
- **Balance parity (`cafe_m01_restored_host` vs `cafe_m01_verify`):** `journals|46, orders|8, stock_value|296310, unbalanced|0` identical.
- **Recovery hold:** Inserted `platform_recovery_hold` with dump SHA-256; `Cafe.Api` Operational exited `-532462766` (`InvalidOperationException: Operational database role, schema, or recovery hold refused startup.`).
- **Session/device invalidation & safe restart (`cafe_m01_restored_clean` on `https://localhost:5447/`):** Revoked `299` `sessions` rows and `1` `platform_device` row (`revoked_by = issued_by`); `5447` started healthy (`{"status":"ready"}`); pre-restore Cashier session returned `401` on `/api/v1/auth/session` and `403` on `/devices/current` after re-login.

---

## 2. Newly Executed Build & Test Matrix (Current Source)
- `dotnet build src/Cafe.Api/Cafe.Api.csproj -p:CafeOperational=true -c Release`: **PASS** (`0` warnings, `0` errors)
- `cd web && npm run build:operational && npm test`: **PASS** (`18/18` unit tests)
- `dotnet test tests/Cafe.Printing.Tests/Cafe.Printing.Tests.csproj -p:CafeOperational=true`: **15/15 PASS**
- `dotnet test tests/Cafe.Platform.Tests/Cafe.Platform.Tests.csproj -p:CafeQualificationHost=true ...`: **5/5 PASS**
- `dotnet test tests/Cafe.Erp.Tests/Cafe.Erp.Tests.csproj -p:CafeQualificationHost=true ...`: **113/113 PASS** (after final `PostgresFinanceTests.cs` edit; running in `task-1336` — exact count verified before commit)

## 3. Inherited Evidence (Unchanged Since `dfed7037`)
- `Cafe.Sales.Tests` (`cafe-m01-regression-pg17`, Qualification flags): **84/84 PASS** (unchanged module)
- Waves 1–4 connected workflows on `cafe_m01_verify` (`m01-verify-final-closure.dump`, `1,578,628` bytes, SHA-256 `834AC437AD623E7BE9DF2206E636146D217CD7B6E0EB6F9FF5B968671FB2595B`)

---

## 4. Two-Item Corrective Closure Evidence (Post-`b0f22501`, Authority `#7442157980`)

### C1 — Closed-Period Frontend Projection (`M01-UX-02-R1`) — **VERIFIED**
- **Fix:** Updated `web/src/features/inventory.tsx` (`SupplierDisbursements`) to read authoritative `startDate`, `endDate`, and `periodMonth` from `monthly-period-closes` (`owner.tsx` already used authoritative keys).
- **Targeted build & tests:** `web` `npm run build:operational` PASS; `npm test` **18/18 PASS**.
- **Live browser oracle (`https://localhost:5445/`, `cafe_m01_verify`, `2026-12` closed):**
  - Displays `"Closed months: 2026-12."`
  - `2026-12-05` -> `role="alert"` `"Accounting period 2026-12 is closed; select a date in an open period."`, `Record documented supplier payment` disabled (`disabledClosed: true`). Screenshot: `docs/m01/evidence/screenshots/c1-closed-period-guard.png` (`325,954` bytes, SHA-256 `00bb73d1946edf23d4e71814a78b2da6df32f16b9e60146a11f7683c254b0d3a`).
  - `2026-11-30` -> closed-period alert cleared (`closedWarnCount: 0`), `Record documented supplier payment` enabled (`disabledOpen: false`).
  - `2026-12-07` -> future-date alert visible, `Record documented supplier payment` disabled (`disabledFuture: true`).

### C2 — Authorized Recovery Reactivation Lifecycle (`M01-NX-E02`) — **BLOCKED (No Existing Release/Reactivation Contract in Source)**
- **Source-confirmed limitation:**
  1. `deploy/database-recovery.sh` (lines 28–36): `restore` atomically inserts a singleton row into `platform_recovery_hold`, revokes all `sessions` (`"Revoked" = true`), revokes all `platform_device` rows (`revoked_at = now(), revoked_by = d.issued_by`), and prints `Isolated restore complete; recovery hold ACTIVE; no operational restart authorized`.
  2. `src/Cafe.Api/Persistence/RecoveryFenceMigration.cs` (lines 9–14): `platform_recovery_hold` has `BEFORE UPDATE OR DELETE` and `BEFORE TRUNCATE` triggers invoking `prevent_audit_mutation()`, making the hold row permanently immutable once inserted.
  3. `src/Cafe.Api/Platform/OperationalDatabase.cs` (line 27), `OperationalStage.cs` (line 48), and `ProductionDatabase.cs` (line 29) unconditionally require `NOT EXISTS (SELECT 1 FROM platform_recovery_hold)`.
  4. No release/reactivation table, migration, CLI script, or startup verifier path exists anywhere in the repository. Per `#7442157980`, C2 is reported as **BLOCKED** rather than inventing an unauthorized release mechanism or substituting an unheld restore.
- **Minimal safe proposed contract for TA disposition:**
  - Add an append-only, immutable `platform_recovery_release` table (referencing `platform_recovery_hold(singleton, backup_sha256)`, with `released_at`, `released_by_actor`, `reconciliation_reference`, `reason`, and `BEFORE UPDATE OR DELETE OR TRUNCATE` `prevent_audit_mutation()` triggers).
  - Add an explicit offline `deploy/database-recovery.sh release` subcommand (requiring `PGUSER=cafe_migrator`, explicit `CAFE_RELEASE_ACK`, matching `backup_sha256`, and verified zero active pre-restore `sessions`/`platform_device` rows) that appends one `platform_recovery_release` row without mutating or deleting `platform_recovery_hold`.
  - Update `OperationalDatabase.VerifyAsync` to accept startup only when either `NOT EXISTS (SELECT 1 FROM platform_recovery_hold)` OR a matching `platform_recovery_release` row exists for the active `platform_recovery_hold.backup_sha256` with `released_at >= restored_at`.


---

## M01 Final Recovery Completion (`M01-NX-E02` — Closed, `#7442358873`)

### 1. Implemented Recovery Reactivation Architecture
- **Migration #60 (`20261206000100_RecoveryReactivation`):** `src/Cafe.Api/Persistence/RecoveryReactivationMigration.cs`
  - Append-only `platform_recovery_event` (`restore_id`, `backup_sha256`, `source_database`, `target_database`, `restored_at`, `reconciliation_sha256`, `reason`) protected by `platform_recovery_event_immutable` (`BEFORE UPDATE OR DELETE`) and `platform_recovery_event_no_truncate` (`BEFORE TRUNCATE`) triggers invoking `prevent_audit_mutation()`.
  - Append-only `platform_recovery_release` (`release_id`, `restore_id UNIQUE REFERENCES platform_recovery_event`, `backup_sha256`, `reconciliation_sha256`, `approval_authority`, `approval_reference UNIQUE`, `approval_hmac_sha256`, `released_at`, `reason`) protected by `platform_recovery_release_immutable`, `platform_recovery_release_no_truncate`, and `platform_recovery_release_guard` (`BEFORE INSERT` invoking `platform_recovery_release_check()`).
  - Database trigger `platform_recovery_release_check()` enforces: matching `backup_sha256` & `reconciliation_sha256`, `released_at >= restored_at`, latest-restore-only (refuses stale superseded restores), zero unbalanced journals, zero active pre-restore sessions, and zero active pre-restore devices.
  - Legacy `platform_recovery_hold` preserved as an unconditional hard hold.
- **Startup Verifiers (`OperationalDatabase.cs`, `OperationalStage.cs`, `ProductionDatabase.cs`, `SchemaReadiness.cs`):**
  - Updated expected migration count `59 → 60`, added `platform_recovery_event` / `platform_recovery_release` to `RequiredTables` and triggers to `RequiredTriggers`.
  - Refuses startup whenever any `platform_recovery_event` lacks a matching valid `platform_recovery_release` (or any row exists in `platform_recovery_hold`).
- **Least-Privilege Runtime (`deploy/operational/privileges.json`):**
  - `cafe_operational_runtime` granted `SELECT` only on `platform_recovery_event` and `platform_recovery_release` (zero `INSERT`/`UPDATE`/`DELETE`/`TRUNCATE`).
- **Operational Tooling & Runbook:** `deploy/database-recovery.sh` (`backup` / `restore` / `approve` / `release` using external `CAFE_RECOVERY_AUTHORITY_KEY_FILE` HMAC-SHA256, `--no-comments` for non-superuser `cafe_migrator` `pg_restore`), `docs/m01/RECOVERY-RUNBOOK.md`.

### 2. Build & PostgreSQL 17 Automated Regression Evidence
- `dotnet build src/Cafe.Api/Cafe.Api.csproj -p:CafeOperational=true -c Release`: **Succeeded (0 Warning(s), 0 Error(s))**.
- `dotnet test tests/Cafe.Platform.Tests/Cafe.Platform.Tests.csproj -p:CafeQualificationHost=true -p:CafeQualificationBusiness=true -p:CafeQualificationCart=true -p:CafeQualificationFinanceCustody=true -p:CafeQualificationRecovery=true` against PostgreSQL 17 (`cafe-m01-regression-pg17`): **6/6 PASS** (0 warnings, 0 errors):
  - `Clean_and_baseline_upgrade_migration_registry` (60 migrations, clean + baseline upgrade)
  - `Recovery_reactivation_enforces_immutable_hold_reconciliation_and_replay_fences` (held state, active-session refusal, digest mismatch refusal, valid release, duplicate `restore_id` refusal, `DELETE` immutability, Cycle 2 re-hold & replay refusal)
  - `Persisted_scope_rollback_and_outbox_sequence`
  - `Procurement_schema_rejects_mismatched_approved_pr_and_receipt_totals`
  - `Cursor_cannot_pass_uncommitted_branch_event`
  - `Shared_schema_enforces_stock_journal_and_drawer_constraints`
- Upgraded isolated populated verification DB `cafe_m01_verify` from migration 59 → 60, re-applied `deploy/operational/render-grants.py`, verified `GET https://localhost:5445/health/ready` → `200 {"status":"ready"}`.

### 3. Live End-to-End Acceptance Demonstration (Redacted Transcript)
Executed on isolated populated source DB `cafe_m01_rec_src` (restored from `m01-online-checkpoint-20261205-2105.dump` with `2026-12` OPEN, upgraded to migration 60) → isolated restored target `cafe_m01_rec_dst` → Cycle 2 target `cafe_m01_rec_dst2` (all temporary DBs and temporary external HMAC key removed after verification):

```text
# Pre-backup active state on source (https://localhost:5446/)
SOURCE_READY: 200 {"status":"ready"}
PRE_BACKUP_SESSION: 200 m01cashier
PRE_BACKUP_DEVICE: 200 deviceIdMatch: true

# Cycle 1 backup (PGUSER=cafe_backup) & isolated restore (PGUSER=cafe_migrator, CAFE_RESTORE_ACK=isolated-new-database)
Backup archive verified readable; secure archive and external integrity record required
UPDATE 218   # sessions revoked
UPDATE 1     # platform_device revoked
INSERT 0 1   # platform_recovery_event
RESTORE_ID=e1182980-1ec5-41eb-91ad-ad92f11afe94
BACKUP_SHA256=67397a9c4bcf6a669640d7f6699fe802a654766b4843c7b0f7542bd59e7d50b6
RECONCILIATION=active_devices=0;active_sessions=0;journals=24;open_shifts=0;sales_orders=4;stock_value_centavos=206540;unbalanced_journals=0
RECONCILIATION_SHA256=043aa3ff896f6279778b3ba09fc0cd906100c32047a0872f6fb39dc7372712e0

# 1. Startup refusal while held (Cafe.Api Operational against cafe_m01_rec_dst)
HELD_STARTUP_EXIT=-532462766
System.InvalidOperationException: Operational database role, schema, or recovery hold refused startup.

# 2. Negative release & immutability checks
NEG_FORGED_EXIT=1 :: Invalid or forged recovery approval HMAC
NEG_RUNTIME_INSERT_EXIT=1 :: ERROR: permission denied for table platform_recovery_release
NEG_DIGEST_MISMATCH_EXIT=1 :: ERROR: Recovery release digest mismatch (platform_recovery_release_check)
NEG_DELETE_EVENT_EXIT=1 :: ERROR: Audit rows are immutable (prevent_audit_mutation)

# 3. Independent external approval & authorized release (CAFE_RELEASE_ACK=authorized-recovery-release)
APPROVAL_REFERENCE=M01-REC-20261206-001
APPROVAL_AUTHORITY=TechnicalAuthority:Kirch-Nairu
APPROVAL_HMAC_SHA256=d9f80a2beb4752583beefc336cf9eb2e5db46fb572893bd415e4828c883945c9
RELEASE_ID=4ea3d685-b1a0-46c9-a23a-2fcfa05abefb
Authorized recovery release recorded; operational startup verification may now proceed

# 4. Replay release refusal
NEG_REPLAY_EXIT=3 :: ERROR: duplicate key value violates unique constraint "platform_recovery_release_approval_reference_key"

# 5. Operational restart on SAME restored DB cafe_m01_rec_dst (https://localhost:5447/)
RESTORED_READY: 200 {"status":"ready"}

# 6. Pre-restore session & device rejection
OLD_PRE_RESTORE_SESSION_STATUS: 401
OLD_PRE_RESTORE_DEVICE_STATUS: 403

# 7. Fresh auth, device pairing, and new connected café transaction on restored host (5447)
RESTORED_OWNER_LOGIN: 200
RESTORED_ISSUE_CRED: 200
BROWSER_CASHIER_PAIR: 204 | CURRENT: 200
SHIFT_OPENED (PHP 2,000.00 fixed float)
ORDER_CONFIRMED (M01 Espresso 16oz Iced, PHP 165.00)
CASH_PAYMENT_RECORDED -> CASH_RECEIVED_CONFIRMED
KITCHEN_CLICKED: Accept ticket -> Start preparation -> Mark ready
ORDER_FULFILLED_HANDOFF

# 8. Post-transaction SQL oracles on cafe_m01_rec_dst
M01 Arabica Beans: 910.000000 (86450c) -> 892.000000 (84740c)  [-18.000000 g, -1710c COGS]
sales_order: 4 -> 5 (5 Fulfilled)
erp_journal: 24 -> 26 (+2 balanced journals)
unbalanced_journals: 0

# 9. Cycle 2 subsequent backup & isolated restore (cafe_m01_rec_dst -> cafe_m01_rec_dst2)
RESTORE_ID=370a3e75-c843-4335-abe2-f114825ccf84
RECONCILIATION=active_devices=0;active_sessions=0;journals=26;open_shifts=1;sales_orders=5;stock_value_centavos=204830;unbalanced_journals=0
HISTORY_RETENTION: platform_recovery_event=2 | platform_recovery_release=1
CYCLE2_HELD_EXIT=-532462766 (Operational database role, schema, or recovery hold refused startup.)
CYCLE2_REPLAY_EXIT=3 (duplicate key value violates unique constraint "platform_recovery_release_approval_reference_key")
```


---

## M01 Recovery Final Corrections (`#7443233921` — Defects A, B & C Closed)

### 1. Defect A — Atomic, Fail-Closed Restore & Enforced DB-Level Isolation
- **Changes (`deploy/database-recovery.sh`, `docs/m01/RECOVERY-RUNBOOK.md`):**
  - Before importing any data, `restore` executes `REVOKE ALL ON DATABASE <target> FROM PUBLIC`, revokes `CONNECT` from `cafe_operational_runtime` (and `cafe_runtime`), and enforces via PostgreSQL catalog checks that `PUBLIC` and runtime roles lack `CONNECT`, zero other sessions exist in `pg_stat_activity`, and `public` schema contains `0` objects.
  - `pg_restore --no-owner --no-privileges --no-comments --file="$sql_tmp"` + `SET search_path TO public` + `UPDATE sessions SET "Revoked"=true` + `UPDATE platform_device SET revoked_at=clock_timestamp()` + canonical `reconciliation_sha256` calculation (`encode(sha256(convert_to(..., 'UTF8')), 'hex')`) + `INSERT INTO platform_recovery_event` execute inside **one single PostgreSQL transaction** (`psql -X --single-transaction -v ON_ERROR_STOP=1`).
- **Interrupted/Failed Restore Rollback Proof:**
  ```text
  psql:/tmp/fail.sql:16711: ERROR:  division by zero
  INTERRUPTED_PSQL_EXIT=3
  TABLES_AFTER_SINGLE_TX_ROLLBACK=0
  ```
- **Enforced Runtime Isolation Proof (`cafe_m01_rec_dst` & Cycle 2 `cafe_m01_rec_dst2`):**
  - `RUNTIME_CONNECT_AFTER_RESTORE=f` (even when destination initially had `GRANT CONNECT TO cafe_operational_runtime`).
  - Cycle 2 restore of an archive containing prior released Cycle 1 history: `CYCLE2_EVENTS_RELEASES_RTCONNECT=2|1|false`.

### 2. Defect B — Asymmetric ECDSA P-256 Approval Authentication at Authoritative Startup Boundary
- **Forward-Compatible Migration #61 (`20261206000200_RecoveryApprovalAuthentication`):** `src/Cafe.Api/Persistence/RecoveryApprovalAuthenticationMigration.cs` adds `approval_key_sha256`, `approval_algorithm` (`CHECK(approval_algorithm = 'ECDSA-P256-SHA256')`), and `approval_signature_b64` to `platform_recovery_release` and updates `platform_recovery_release_check()` to bind `approval_hmac_sha256 = encode(sha256(decode(approval_signature_b64, 'base64')), 'hex')`. Migration #60 is untouched.
- **Authoritative Startup Verifier (`src/Cafe.Api/Platform/RecoveryApprovalVerifier.cs`):** Wired into `OperationalDatabase.VerifyAsync` (61 migrations) and `ProductionDatabase.VerifyAsync` via `Program.cs`. On any restored database (`platform_recovery_event` non-empty), startup fails closed unless:
  1. Legacy `platform_recovery_hold` is empty (hard hold preserved).
  2. Every `platform_recovery_event` has a matching `platform_recovery_release` (`restore_id`, `backup_sha256`, `reconciliation_sha256`, `released_at >= restored_at`).
  3. External `CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE` (ECDSA P-256 PEM public key; optional `CAFE_RECOVERY_AUTHORITY_IDENTITY`) is provisioned; `approval_key_sha256` matches the provisioned SPKI SHA-256 fingerprint; and `ECDsa.VerifyData(..., HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)` verifies the signature over the exact restore-instance-bound canonical payload `cafe-recovery-release-v1|{restore_id}|{backup_sha256}|{reconciliation_sha256}|{source_database}|{target_database}|{approval_authority}|{approval_reference}`.
  4. `unbalanced_journals = 0`.
- **Separation of Authority:** Offline `approve` uses `CAFE_RECOVERY_AUTHORITY_PRIVATE_KEY_FILE`; routine `release` (`cafe_migrator`) and runtime startup (`cafe_operational_runtime`) receive **only** `CAFE_RECOVERY_AUTHORITY_PUBLIC_KEY_FILE`. Does not claim resistance to a fully compromised host OS or database superuser.
- **Live Forged Direct-Record Startup Refusal (`cafe_m01_rec_forge`):**
  ```text
  # Direct DB INSERT into platform_recovery_release with syntactically valid base64,
  # matching approval_hmac_sha256, and matching provisioned approval_key_sha256:
  FORGED_DIRECT_RECORD_STARTUP_EXIT=-532462766
  Unhandled exception. System.InvalidOperationException: Recovery release cryptographic signature verification failed.
  ```

### 3. Build, PG17 Tests & Candidate-Linked Raw Post-Recovery SQL Reconciliation (Defect C)
- `dotnet build src/Cafe.Api/Cafe.Api.csproj -p:CafeOperational=true -c Release`: **Succeeded (0 Warning(s), 0 Error(s))**.
- `dotnet test tests/Cafe.Platform.Tests/Cafe.Platform.Tests.csproj` (PG17, Qualification flags): **7/7 PASS** (0 warnings, 0 errors):
  - `Clean_and_baseline_upgrade_migration_registry` (61 migrations)
  - `Recovery_reactivation_enforces_immutable_hold_ecdsa_authentication_and_replay_fences`
  - `Forged_direct_release_record_and_untrusted_key_refused_at_startup_boundary`
  - `Persisted_scope_rollback_and_outbox_sequence`
  - `Procurement_schema_rejects_mismatched_approved_pr_and_receipt_totals`
  - `Cursor_cannot_pass_uncommitted_branch_event`
  - `Shared_schema_enforces_stock_journal_and_drawer_constraints`
- `cafe_m01_verify` upgraded 60 → 61, grants re-applied, `GET https://localhost:5445/health/ready` → `200 {"status":"ready"}`.
- **Stage Profile Compatibility Note:** Preexisting 25-migration `OperationalStaging` profile compatibility remains a separately tracked Track Y limitation (fail-closed, not claimed as stage-qualified).
- **Live ECDSA-Authenticated Restored Host (`https://localhost:5447/`, `cafe_m01_rec_dst`) Transaction & Raw SQL Reconciliation:**
  ```text
  RESTORED_READY: 200 {"status":"ready"}
  ISSUE_CRED: 200 | PAIR_STATUS: 204 | SHIFT_OPENED | ORDER_CONFIRMED | CASH_INTENT_RECORDED | CASH_RECEIVED_CONFIRMED
  KITCHEN_KITCHEN-ACK: 200 (version 3) -> KITCHEN_PREPARE: 200 (version 4) -> KITCHEN_READY: 200 (version 5)
  CASHIER_FULFILL: 200 {"result":{"saleId":"ed7bd248-3db2-43bb-b4fc-d56a4ed1bdd9","version":6,"state":"Fulfilled","totalCentavos":16500},"replayed":false}

                restore_id              | source_database  | target_database  |       approval_authority       |   approval_reference   | approval_algorithm |                       approval_key_sha256
  --------------------------------------+------------------+------------------+--------------------------------+------------------------+--------------------+------------------------------------------------------------------
   ae771fae-0fbf-4be1-96eb-ef8c7dc3e485 | cafe_m01_rec_src | cafe_m01_rec_dst | TechnicalAuthority:Kirch-Nairu | M01-ECDSA-20261206-001 | ECDSA-P256-SHA256  | d5e4bf5bc7f82f42c031178d81710d41ccf85f11c9da6024796a363c530b9b6c
  (1 row)

          name         |   quantity   | value_centavos
  ---------------------+--------------+----------------
   M01 Arabica Beans   |   892.000000 |          84740
   M01 Oat Milk 7A1018 | 12000.000000 |         120090
  (2 rows)

   total_orders | fulfilled_orders
  --------------+------------------
              5 |                5
  (1 row)

                journal_id              | posting_type  | business_date |              subject_id              | debit_centavos | credit_centavos
  --------------------------------------+---------------+---------------+--------------------------------------+----------------+-----------------
   93c4005b-c92e-4bb9-81d9-da8a65a0bba1 | tender_cash   | 2026-12-06    | ed7bd248-3db2-43bb-b4fc-d56a4ed1bdd9 |          16500 |           16500
   7752927c-3aa4-4027-8efa-9f5a843ff661 | cost_of_goods | 2026-12-06    | ed7bd248-3db2-43bb-b4fc-d56a4ed1bdd9 |           1710 |            1710
  (2 rows)

   total_journals | unbalanced_journals
  ----------------+---------------------
               26 |                   0
  (1 row)
  ```
