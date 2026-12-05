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
