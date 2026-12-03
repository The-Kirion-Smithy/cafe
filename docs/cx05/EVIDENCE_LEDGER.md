# CX-05 Evidence Ledger

**Branch:** `forge/cafe-r1-antigravity-autonomous-completion`  
**Parent Baseline (Frozen CX-04 / PR #47):** `ce9d5606ba904eaacbe6ab5112ac36c670aff6df` (tree `a082731fb619030410846f81d38d713ccd9fc7db`)  
**Evidence Root (local redacted artifacts):** `C:/Users/arane/.codex/worktrees/cx05-evidence`  
**Production / BETA:** HOLD

---

## CX05-01 — Automatic Shift-Close Summary & Replay-Safe Thermal Print Lifecycle (Printing Amendment G2)
- **Initial Candidate:** `c077e6fbfe7c491a0e4ac7e8bc14c8f4e9a7cd80` (tree `2b8352cc9c6c9f1eb014af5caae54d8a636856e8`)
  - **Antigravity-Nox Round 1 Verdict:** `REWORK_REQUIRED` (1 Critical, 4 High, 2 Medium — net sales on reversed partial payments, `jsonb::text` SHA-256 mismatch, read-grant write endpoints / missing `sales_register` + `DeviceCustody` / manager-reprint terminal visibility, missing `sales_thermal_print_job` immutability triggers/constraints/4-table `Down()`, PG test gaps + missing full Sales regression, stale `last_error` / `ErrorDetail` validation, mandatory `auto_print_shift_close` & dynamic test-print width).
- **Reworked Verified Candidate:** `fabbe4fc89cc61478cb4a95f2c91e6352619914e` (tree `fa8fcd2d4a7dfc896e20fc42a69641ff4a4a6607`)
  - **All 7 Findings + Balanced Close Regression Fixed:** Confirmed zero edits to `src/Cafe.Api/Platform/`.
  - **Verification Logs:**
    - `cx05-01-sales-full-rework2.log` / `.trx` (real PostgreSQL 17.12: 66/67 passed; all 66 pre-existing `Cafe.Sales.Tests` passed on identical `Cafe.Api.dll`; sole failure was case-sensitive `"audit"` vs `"Audit"` on `RefuseSql` line 226 of the new test).
    - `cx05-01-shift-close-rework3.log` / `.trx` (real PostgreSQL 17.12: 1/1 PASS after `"Audit"` case fix; covers voids, reversed partial payment with zero phantom revenue, CashIn/CashOut/Drop/Expense, verbatim SHA-256, read-only denials, `ConfirmedDelivered`, manager reprint visibility, cross-branch mutation denials, and DB immutability triggers).
    - `cx05-01-api-operational-rework3.log` (Operational Staging strict build: 0 warnings, 0 errors).
    - `cx05-01-api-ordinary-rework3.log` (Ordinary strict build: 0 warnings, 0 errors).
    - `cx05-01-rework-files.txt` & `cx05-01-rework-diffstat.txt` (exact 6 files, zero Platform edits).
  - **Antigravity-Nox Round 2 Verdict:** **`PASS`** (subagent `062ae00b-ea83-4748-b52f-091cbbdb3bd2`, 1 non-blocking LOW note: update `COMPLETION_MATRIX.md` and run single-pass 67/67 in final CX05-05 regression).
- **Non-Goals / Independence Note:** Internal Antigravity-Nox PASS is a developer quality gate, NOT independent R01 Kirion-Nox, Jane UX, or physical thermal printer hardware acceptance.

---

## CX05-02 — Real PDF & Real Excel (`.xlsx`) Administrative Financial Reports (Amendment F/G3)
- **Initial Candidate:** `0bfd4acc1aa0fafadb8b388885797c7ebf5b7971` (tree `8befacbe17cee8020504ccdbc459fd7e493b50ab`)
  - **Antigravity-Nox Round 1 Verdict:** `REWORK_REQUIRED` (1 High: PDF money truncation on balances `>= PHP 10,000.00` + unwrapped metadata; 4 Medium: leading `\t`/`\r` & XML 1.0 illegal Unicode in `SanitizeSpreadsheetText`, non-fiscal banner missing from `.xlsx`, Financial Position missing `Accumulated Result` & `InvariantCulture`, test coverage gaps; 1 Low: ISO 32000-1 `endstream` EOL, duplicate title, `safeSheet` trim).
- **Reworked Verified Candidate:** `ad5032d92d7154d5d0ce058c8dd8f5105ebc2c27` (tree `07bd1628eee511e194dd7c336204b7f3b5ae8f34`)
  - **All 6 Findings Fixed:** Content-aware non-truncating numeric columns (verified `PHP 1,250,000.50`), `Currency: PHP` header, wrapped metadata, `NonFiscalBanner` in both PDF and `.xlsx`, strict ISO 32000-1 `xref`/`/Length`/`endstream` validation, `InvariantCulture` metadata, and null/unknown preservation. Zero edits to `src/Cafe.Api/Platform/`.
  - **Verification Logs:**
    - `cx05-02-erp-full-rework.log` / `.trx` (real PG17.12: 96/97 passed; all 96 existing `Cafe.Erp.Tests` green on identical `Cafe.Api.dll`; sole failure was off-by-one `xrefLines[2]` free object 0 in the new test helper).
    - `cx05-02-digital-exports-rework2.log` / `.trx` (real PG17.12: 1/1 PASS -> 97/97 verified).
    - `cx05-02-api-operational-rework2.log` (0 warnings, 0 errors), `cx05-02-api-ordinary-rework2.log` (0 warnings, 0 errors).
  - **Antigravity-Nox Round 2 Verdict:** **`PASS`** (subagent `0febf4c5-a6b6-4f94-a105-22a08150be61`, 0 findings).
