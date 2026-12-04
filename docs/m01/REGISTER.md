# OPERATIONFORGE — M01 Closure Ledger & Route-to-Action Map

- **Authority:** Kirch-Nairu (Issue #52, `#issuecomment-7417412548`)
- **Executor:** Antigravity (M01, exclusive implementation custody)
- **Independent Reviewer:** `@Kirion-Nox` (non-author; one whole-package review after frozen successor)
- **Baseline:** PR #51, branch `forge/cafe-r1-cx07-codex-full-system`, parent HEAD `dca107ed57f17f0fec91b9a7879903ce0dfde27e`, tree `1e86cebcf14b23b1b87b791ce377afefe30ea018`
- **Donor:** `cafe-yza-erp-prototype.zip` (SHA-256 `b5e9ae0e27347e398860a3a4fd34f3d77977ad9f2f5c1913c5664e5f01297439`), selective UI/UX & `<Dialog>` primitive donor only (zero new production dependencies; no Zustand simulator, seedData, fake PIN/role/branch switch, or client-side accounting/stock authority)
- **Gates preserved:** BETA/production HOLD, I01 Platform restrictions (zero edits to `src/Cafe.Api/Platform/`), `standardUnitSubmissionQualified=false`, `StatutoryInvoicingEnabled=false`, `VatCalculationEnabled=false`, `cpa_validated=false`, no Kurt/VERIO field assignments.

---

## 1. P0-B Concrete Integrity Defects Reproduced & Repaired

| ID | Defect / Study Hypothesis | Source File & Repair | Verification |
|---|---|---|---|
| `M01-P0B-01` | `TransferTableOrderAsync` allowed transferring onto a `Reserved` destination table without checking `active_reservation_id`, silently overwriting an unrelated active reservation. | `src/Cafe.Api/Modules/Sales/Persistence/SalesReservationsAndTables.cs` — selects destination `active_reservation_id` and refuses transfer unless destination is `Available` with `active_reservation_id IS NULL` or `Reserved` for the exact same reservation. | PG17 `Cafe.Sales.Tests` (`m01-sales-final.trx`) |
| `M01-P0B-02` | `UpdateCafeReservationAsync` allowed `Cancelled` / `NoShow` on a reservation linked to a `sales_booking` without checking undisposed `sales_booking_deposit` liabilities or unreleased `sales_booking_stock` commitments. | `src/Cafe.Api/Modules/Sales/Persistence/SalesReservationsAndTables.cs` — checks undisposed `sales_booking_deposit` and unreleased `sales_booking_stock` before allowing `Cancelled` or `NoShow` on a linked reservation. | PG17 `Cafe.Sales.Tests` (`m01-sales-final.trx`) |
| `M01-P0B-03` | `CloseMonthlyPeriodAsync` only checked `state='Open'` (missing `state='Counted'` unresolved shifts) and allowed callers to bypass the check via `RequireAllShiftsClosed=false`. | `src/Cafe.Api/Modules/Erp/Persistence/PostgresStandardAccountingAndClose.cs` — checks `state IN ('Open', 'Counted')` and unconditionally blocks monthly close when unresolved shifts exist in the period. | PG17 `Cafe.Erp.Tests` (`m01-erp-final.trx`) |
| `M01-P0B-04` | `RequestBalanceAdjustmentAsync` only checked that `OffsetAccountId` was active and not equal to `controlAcc`, allowing cash/clearing/AP/AR control accounts or wrong account classifications for non-cash balance adjustments, and did not verify open `erp_period` at request time. | `src/Cafe.Api/Modules/Erp/Persistence/PostgresArApTermsAndAdjustments.cs` — enforces non-control offset accounts, classification rules per `AdjustmentKind` (`BadDebtWriteOff` => `expense`, `SupplierCreditNote` => `expense`/`asset`/`income`, `NegotiatedSettlement` => `expense`/`income`), and open `erp_period` check at request time. | PG17 `Cafe.Erp.Tests` (`m01-erp-final.trx`) |

---

## 2. P0-C Operator Completeness & Selective Donor UI Integration

| Operator Journey | Donor Primitive / Pattern | Real Backend Commands Wired | Profile / Grant Guard |
|---|---|---|---|
| Native `<dialog>` drawers & modals | `web/src/ui/Dialog.tsx` + `web/src/style.css` (right-hand drawer, subtle/blocking scrim, `closedby`, tactile button press) | Zero new npm dependencies; pure React 19 + CSS | All profiles |
| Merchant settlement & clearing | Drawer in `web/src/features/owner.tsx` (`MerchantSettlementAndGovernancePanel`) | `merchant-settlement-prepare`, `merchant-settlement-decide` | Qualification + `erp:settle_document` / `erp:approve_finance` |
| Historical clearing-first refunds | Drawer in `web/src/features/owner.tsx` | `historical-refund-request`, `historical-refund-decide` | Qualification + `erp:settle_document` / `erp:approve_finance` |
| Controlled AP/AR adjustments & advances | Drawers + row actions in `web/src/features/owner.tsx` | `balance-adjustment-request`, `balance-adjustment-decide`, `party-advance-record` | Qualification + `erp:settle_document` / `erp:approve_finance` |
| Monthly accounting period lifecycle | Drawer in `web/src/features/owner.tsx` | `monthly-period-open`, `monthly-period-close` | Qualification + `erp:approve_finance` |
| Cafe table workspace & reservations | Drawers + row actions in `web/src/features/owner.tsx` | `cafe-table-upsert`, `cafe-table-status`, `cafe-reservation-create`, `cafe-reservation-update` | Qualification + `sales:register.manage` / `sales:booking-reserve` / `sales:booking-revise` / `sales:confirm-cart` |
| External payroll working-hour export | Dynamic current-month date bounds (removed hardcoded December 2026) | `payroll-working-hours.csv`, `payroll-working-hours.xlsx` | Qualification + `erp:finance_read` |

---

## 3. Denominators & Evidence Summary

- **53 Approved Decisions (`R03-D01`..`D18`, `R04-D01`..`D35`, incl. A01 12 decisions):**
  - 43 eligible decisions implemented and developer-tested on PG17 (`Cafe.Erp.Tests`, `Cafe.Sales.Tests`, `Cafe.Printing.Tests`, Web unit + Playwright browser).
  - 10 I01-blocked decisions (`R03-D01`, `D02`, `D03`, `D06`, `D08`, `D11`, `D13`, `D15`, `D16`, `D17`) remain explicitly disabled/blocked without circumvention.
  - 0 independently accepted by `@Kirion-Nox` (pending Nox whole-package review).
- **External / Non-Author Gates (Unchanged, HOLD preserved):**
  - I01 Platform / offline sync / device custody authority
  - CPA accounting-basis & BIR statutory/fiscal validation (`cpa_validated=false`, `StatutoryInvoicingEnabled=false`)
  - Physical thermal printer, Android/Windows signing secrets, and Kurt/VERIO field acceptance
  - Jane human-centered UX/UAT and `@Kirion-Nox` independent acceptance review
