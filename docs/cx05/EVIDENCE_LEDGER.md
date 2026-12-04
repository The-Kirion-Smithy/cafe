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

---

## CX05-03 — Brand-Independent 80mm/58mm ESC/POS Library, Android BT Classic SPP / Windows RAW Queue & Restricted Native Bridge (Amendment G1)
- **Initial Candidate:** `866cea1bd70439e9fac69e8b80b18eb971d4fcce` (tree `c937a10449c781c515334c24999fa5818f83fd6b`)
  - **Antigravity-Nox Round 1 Verdict (`6e995d6b-49a3-45d4-bddb-38a8289374d5`):** `REWORK_REQUIRED` (5 High: blind-count arithmetic leakage on confidential shift-close slip, Windows UNC/SMB SSRF & unconfigured `print-job` bypass, `DLE DC4 0x01` cash-drawer kick bypass & unenforced `AllowCashDrawerKick`, `WindowsRawPrinterTransport` ignoring `EndPagePrinter`/`EndDocPrinter` failures & `timeout`, Android `BluetoothClassicPrinterTransport` CS8602 / blocking timeout / unhandled Android 12+ `SecurityException` / MAC case & bond state; 2 Medium: CP437/CP858 encoding & `Pair` right wrap / `Rule` sanitization, `ThermalPrintBridgeDispatcher` exception boundary & deferred WebView JS hookup; 1 Low: test coverage gaps & pre-commit log timestamp).
- **Reworked Verified Candidate:** `fcfe18e57c2b63bb7947c512b8bc1908bdef1c37` (tree `72c3bee95685235b38f6e16224ffc29f334a6b73`)
  - **All 8 Findings Fixed:** Confidential shift-close slips redact expected-cash arithmetic components and cash tender amounts; UNC/control chars rejected across guard/coordinator/Windows transport; local-only `PRINTER_ENUM_LOCAL` & paired/configured printer binding enforced; both `ESC p` and `DLE DC4 0x01` blocked unless explicitly enabled; `WindowsRawPrinterTransport` verifies `EndPagePrinter`/`EndDocPrinter`, aborts 0-byte writes via `AbortPrinter`, and enforces timeout; `BluetoothClassicPrinterTransport` fixes CS8602, cancels blocking sockets via `cts.Token.Register`, fails closed on `SecurityException` (`PERMISSION_DENIED`), requires `Bond.Bonded`, and drains SPP buffer 150ms; real CP437/CP858 encoding + right-column wrapping + fail-closed JSON exception boundary. Zero edits to `src/Cafe.Api/Platform/`.
  - **Verification Logs (Post-Commit on Exact SHA `fcfe18e57c2b63bb7947c512b8bc1908bdef1c37`):**
    - `cx05-03-printing-unit-rework.log` / `.trx` (**6/6 PASS**, 0 failed, 0 skipped, `TreatWarningsAsErrors=true`, executed strictly post-commit).
    - `cx05-03-rework-files.txt` & `cx05-03-rework-diffstat.txt` (14 files in `src/Cafe.Printing/`, `clients/Cafe.Native/`, `tests/Cafe.Printing.Tests/`; zero `Platform/` edits).
    - `cx05-03-native-android-probe.log` (documents local host toolchain limit: `NETSDK1147: maui-android` not installed on this workstation; CI `w03-client-build.yml` installs MAUI workloads on hosted runners).
  - **Antigravity-Nox Round 2 Verdict:** **`PASS`** (subagent `6e995d6b-49a3-45d4-bddb-38a8289374d5`; 1 non-blocking LOW note: `"CASH"` substring check also redacts `"GCASH"` on confidential cashier copies — fails closed).
- **Honest Scope & Hardware Limitations:** `clients/Cafe.Native` was not compiled locally due to missing `maui-android` workload (`NETSDK1147`), platform WebView JS handler registration (`AddJavascriptInterface` / `WebMessageReceived`) remains intentionally deferred until a MAUI build host compiles/verifies `Cafe.Native`, and no physical 80mm/58mm Bluetooth/Windows thermal printer hardware was tested. Internal Antigravity-Nox PASS is NOT R01 Kirion-Nox or hardware acceptance.

---

## CX05-04 — Human-Centered Modular Frontend UX Overhaul (Nairis UX-A02/A03/A04 + UX-01/UX-02 + Modern Web Guidance)
- **Initial Candidate:** `3685519536a710f0ad9757a639d397c1f835a9dc` (tree `367085a92a856de19ab00d0d50a5dda62021e695`)
  - **Antigravity-Nox Round 1 Verdict (`1e3f5f7e-1dac-4cb0-be31-a13aa0625645`):** `REWORK_REQUIRED` (3 High: `ShiftCloseThermalPanel` silent error swallowing & bypassing `Qualification` idempotency/recovery pipeline, `Cashier` `posTabOverride` resetting on transient `'loading'` state, `Queue Test Print` exposed to `sales:approve-close` causing 403 eviction + ungated `shift-close` report tab; 2 Medium: undefined `var(--danger)` token, off-screen mobile drawer remaining keyboard-focusable; 1 Low: operational PDF copy, `aria-controls` on tabs, `erp &&` on `setupAccess`).
- **Round 2 Rework Candidate:** `a40af910aaee73d6ca63aaef6ed9fc18a6722877` (tree `5e713f6570c84c2a66aa69de0ca9eb19459887f5`)
  - **Antigravity-Nox Round 2 Verdict:** `REWORK_REQUIRED` (1 High: `'printer-config'` missing from `qualification-api.ts:16` `revisionId`-bound `sourceId` list causing HTTP 409; 1 Medium: speculative pre-submission `statusMessage` & premature `setReason('')`).
- **Final Verified Candidate:** `49909b0662fd187eb3167e0d43d36fc070f20bae` (tree `8d914d4929ec8bf18b9f46859024ed2099d35155`)
  - **Modern Web Guidance & Nairis UX Coverage Applied:** Single-row horizontally scrollable `role="tablist"` with non-color `::after` border & `aria-controls` (`Tabs.tsx`); `Escape`/backdrop/`visibility`/`inert` tablet overlay drawer with `matchMedia` resize sync (`app.tsx`); inline multi-branch picker & permission-filtered `SetupGuide` onboarding checklist (`#7396355674`); side-by-side POS `Sell & Tender`, active register label, 5-step shift lifecycle, inline decimal PHP validation (`inputMode="decimal"`), blind-count confidentiality, selected-row `Owner` variance review (`#7400649193`), kitchen age/station pills/short `#REF`, `Receive stock` at top of ERP, `ExportBar` (PDF/Excel primary + CSV secondary + A4 print), and replay-safe `ShiftCloseThermalPanel`. Zero edits to `src/Cafe.Api/Platform/`; `standardUnitSubmissionQualified=false` preserved.
  - **Verification Logs (Post-Commit on Exact SHA `49909b0662fd187eb3167e0d43d36fc070f20bae`):**
    - `cx05-04-r2-verify.log`: `npm test` (**9/9 PASS**), 3-profile Vite builds (`dist`, `dist-qualification`, `dist-operational`) with `tsc --noEmit`, `node tests/check-client-builds.mjs` (**PASS**), and `npx playwright test --config ../tests/browser/client-only.config.ts` (**16/16 PASS**).
    - `cx05-04-r2-files.txt` & `cx05-04-r2-diffstat.txt` (8 files strictly in `web/src/` and `tests/browser/client-recovery.spec.ts`).
  - **Antigravity-Nox Round 3 Verdict:** **`PASS`** (0 findings).
- **Non-Goals / Independence Note:** Internal Antigravity-Nox PASS is a developer quality gate, NOT independent R01 Kirion-Nox, Jane UX, or live visual screenshot qualification (visual screenshots follow in CX05-05).

---

## CX05-05 — Connected Desktop/Tablet Playwright Qualification, Visual Polish & Full Single-Pass Regressions
- **Verified Candidate:** `3e1e6eacdb7a0128dcc3b174b16122c1b099a9b8` (tree `28d4b97d5f8b444cc6ba7bc84131818ba9a68381`)
- **Scope Delivered:**
  - Added real connected HTTPS Playwright qualification suite `tests/browser/cx05-qualification-ux.spec.ts` (zero `page.route()` mocks) exercising Desktop (`1440×900`) and Tablet (`768×1024`, `1024×768`) role journeys: Owner sign-in & overview, First-run setup checklist (`#/setup`), multi-branch Tablet inline `BranchPicker` + overlay drawer + `Escape` dismiss & focus restore, Cashier POS auto-tab to `Shift & Blind Count`, opening cash decimal validation, side-by-side `Sell & Tender`, cart + cash payment, Kitchen Display Accept/Prepare/Ready, blind-count confidentiality (`Expected` never shown to cashier), Manager selected-row variance review (`-₱5.00`), shift close automatic summary + `ORIGINAL` thermal print job, Inventory & Receiving (`Receive stock` at top `y < 500`), Financial Reports `ExportBar` + real binary HTTP `200` verification of `.pdf` (`%PDF-1.4`/`%%EOF`, `application/pdf`, `no-store`, `nosniff`) and `.xlsx` (`PK\x03\x04`, `spreadsheetml.sheet`, `no-store`, `nosniff`) across `trial-balance`, `financial-position`, and `income-statement`, plus negative HTTP `403` cashier auth check.
  - Visual & UX defects caught during live screenshot inspection and fixed before final commit:
    1. Fixed invisible green-on-green text on `Download PDF` (`web/src/style.css`: added `.qualification a.primary { color: #fff; text-decoration: none; }` and `.qualification a.secondary { color: var(--ink); text-decoration: none; }`).
    2. Fixed mid-word wrapping inside `.table-scroll` (`Review / ing`, `UNASSIGNE / D`, `Confirme / d`) via `overflow-wrap: break-word` + `.table-scroll button { white-space: nowrap }`.
    3. Disabled `Add to cart` while `qualification && !modifierChoices.current` (`web/src/qualification.tsx`) to eliminate fast-click modifier-load race.
    4. Tightened `.ws-tab` padding at `<= 1120px` so all 5 POS tabs fit cleanly on 1024px tablet landscape; hid `First-run setup` from device-only cashiers (`web/src/app.tsx`).
- **Verification Evidence (Executed on `3e1e6eacdb7a0128dcc3b174b16122c1b099a9b8`):**
  - Connected Playwright (`cx05-05-connected-playwright-after.log`): **1/1 PASS** (33.9s) + **12 real screenshots** visually inspected (`C:/Users/arane/.codex/worktrees/cx05-evidence/screenshots/01-login-desktop.png` through `12-financial-reports-desktop.png`).
  - `Cafe.Printing.Tests` (`cx05-05-printing.log` / `.trx`): **6/6 PASS** (`TreatWarningsAsErrors=true`).
  - `Cafe.Platform.Tests` (`cx05-05-platform.log` / `.trx`): **5/5 PASS** (real PG 17.12, 25s).
  - `Cafe.Sales.Tests` (`cx05-05-sales-full.log` / `.trx`): **67/67 PASS** (real PG 17.12, single pass, 2m 45s).
  - `Cafe.Erp.Tests` (`cx05-05-erp-full.log` / `.trx`): **97/97 PASS** (real PG 17.12, single pass, 3m 14s).
  - 3-Profile `Cafe.Api` Strict Builds (`cx05-05-api-ordinary.log`, `cx05-05-api-operational.log`, `cx05-05-api-qualification.log`): **ALL 0 Warnings / 0 Errors**.
  - Web Full Regression (`cx05-05-web-full-regression.log`): `npm test` (**9/9 PASS**), 3-profile Vite builds (`dist`, `dist-qualification`, `dist-operational`), `node tests/check-client-builds.mjs` (**PASS**), and `client-recovery.spec.ts` (**16/16 PASS**, 25.8s).
- **Antigravity-Nox Final Verdict (`cb03e6cc-4e28-4c0e-86e1-9d82c239f19f`):** **`PASS`** (0 blocking findings; 1 informational LOW note that local self-signed qualification host uses `ignoreHTTPSErrors: true`).
- **Remaining External / Hardware Gates (Honest Scope):**
  - Local Windows host lacks MAUI Android/Windows workloads (`NETSDK1147`), so `clients/Cafe.Native` native compilation/packaging and platform WebView JS handler hookup remain deferred to a MAUI-capable build host (`w03-client-build.yml`).
  - Physical 80mm/58mm thermal printer hardware, cash drawer kick, BIR fiscal accreditation, R01 Kirion-Nox independent review, Jane UX acceptance, and production/BETA activation remain separate and on **HOLD**.
