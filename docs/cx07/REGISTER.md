# CX07 requirements-to-code register

Authority: issue #1 comments 7406132583 and 7406057928. Development candidate only; BETA/production HOLD. Status is observed source coverage, not independent acceptance.

## Composition

Exact parent e1344a62bf4d48f11e5c5a1c5f506811054a15f6, tree a01aa7cc1f7221b7fffa678e36b70e0eb95be565. Exact donors 8f0dd2e841dc51257b8707f828bc810ddf8eafb2 and 564526c2c58cc8fd3bd96008d5546e31cef05833 merged with ancestry preserved. Remote pins and common parent verified. Original donor checkout untracked artifacts preserved in place. No Platform edits, grants, standard-unit activation, main merge or release.

## Instructions and provenance

Installed Forge port 0.3.0-rc.2 embeds canonical pin 0e8765de6e0e87ea9b4503714f08fa650e1a79c6; bootstrap/authority read. Ponytail 5.3.3 read and applied. Track Z controls read from CX04 authority; private canonical source availability still to verify. Current source reuse is REUSE/ADAPT of these exact authorized donors, not a claim of new private canonical qualification. Authenticated CLI actor Kirch-Nairu (291564617). Executor Codex, brownfield/in-flight, scoped writer, self-review non-accepting.

## Decision coverage

Paths without a root prefix are under src/Cafe.Api/Modules, except Platform under src/Cafe.Api. PARTIAL means source observed; actual composed runtime verification remains pending.

| ID | Status | Existing source | Dependency / remaining work |
|---|---|---|---|
| R03-D01 | BLOCKED | Platform/Sync; clients/Cafe.Native | I01 device/sync authority; no qualified offline transaction store |
| R03-D02 | BLOCKED | Platform; Sales/Persistence/SalesTransactions.cs | I01 allocation/device authority |
| R03-D03 | BLOCKED | Platform | I01 expiring offline authority |
| R03-D04 | PARTIAL | Sales/Persistence/SalesShiftCloseThermalPrinting.cs | Offline dispatch depends on I01; connected native integration in progress |
| R03-D05 | PARTIAL | Sales/Domain/CashierShift.cs | Local count/outbox blocked by I01; existing online blind count |
| R03-D06 | BLOCKED | Platform | Offline admission/replay requires I01 |
| R03-D07 | PARTIAL | web/src/features/owner.tsx | Branch reports exist; central host/sync restricted |
| R03-D08 | BLOCKED | Platform | I01 remote authority/sync |
| R03-D09 | PARTIAL | Erp/Persistence/PostgresNonStockAndPolicies.cs | Branch revisions exist; company defaults/locks pending |
| R03-D10 | PARTIAL | Erp/Persistence/PostgresNonStockAndPolicies.cs | Expected revision checks exist; central conflict/locks pending |
| R03-D11 | BLOCKED | Platform | I01 device/custody transfer |
| R03-D12 | PARTIAL | Platform/IamEndpoints.cs | Named sessions exist; PIN changes restricted |
| R03-D13 | BLOCKED | Platform | I01 role/session step-up |
| R03-D14 | PARTIAL | Platform/IamEndpoints.cs | Existing role authority; changes restricted |
| R03-D15 | BLOCKED | Platform | I01 module authority |
| R03-D16 | BLOCKED | Platform/OperatorProjections; Sales | Restricted projection; costing activation remains unqualified |
| R03-D17 | BLOCKED | Erp/Persistence/PostgresErpTransactions.cs | Accountant-validated provisional adjustment policy/activation absent |
| R03-D18 | PARTIAL | Erp/Persistence/PostgresErpFinance.cs; Sales | AR exists; credit prep entitlement not implemented |
| R04-D01 | PARTIAL | Erp/Persistence/PostgresAgingAndTreasury.cs; MerchantSettlementMigration.cs; PostgresMerchantSettlement.cs | Payment-method-specific settlement policy (clearing/settlement/fee accounts, T+N schedule, exact bps/fixed fee & explicit rounding mode, variance tolerance) implemented; UI/full-day qualification pending |
| R04-D02 | PARTIAL | Erp/Persistence/PostgresErpFinance.cs; MerchantSettlementMigration.cs; PostgresMerchantSettlement.cs | Assisted clearing queue, expected payout/fee calculation, statement matching, discrepancy review (no silent write-off), independent authorization and balanced idempotent GL posting implemented; UI/full-day qualification pending |
| R04-D03 | PARTIAL | Sales/Persistence/SalesExpenseRequests.cs; ExpenseAllowanceMigration.cs; DailyExpenseScheduleMigration.cs; ExpenseTransactionLimitMigration.cs | Category, independent approval, optional transaction cap, daily/shift limits and versioned daily schedule implemented; high-risk classification pending |
| R04-D04 | NOT IMPLEMENTED | Sales/Persistence/SalesExpenseRequests.cs | Recurring preauthorization pending |
| R04-D05 | PARTIAL | Sales/Persistence/SalesTransactions.cs; SalesExpenseRequests.cs | Allowance caps reserve request capacity; actual drawer movement alone posts cash/expense; business-day dynamic policy needs more coverage |
| R04-D06 | PARTIAL | Sales/Persistence/SalesExpenseRequests.cs; SalesDailyExpenseHandover.cs; DailyExpenseHandoverMigration.cs; web/src/features/pos.tsx | Explicit counted-close handover preserves original request and permits one successor in a later shift, including the next business day; duplicate active/physical execution refused; broader shift obligations pending |
| R04-D07 | PARTIAL | Sales/Persistence/SalesTransactions.cs; SalesOpeningFunding.cs; OpeningFloatPolicyMigration.cs; web/src/features/pos.tsx | Versioned fixed-float policy and cashier count/evidence attestation for configured registers; verified prior-shift transfer and authorized additional funding pending |
| R04-D08 | PARTIAL | Sales/Persistence/SalesTransactions.cs; SalesClosingDisposition.cs; ClosingDispositionMigration.cs | Configured full-turnover mode requires applied/journaled drops, independent recipient receipts and zero final count; retained float, verified next-shift transfer and treasury deposit modes pending |
| R04-D09 | PARTIAL | Sales/Domain/CashierShift.cs | Blind discrepancy approval exists; configurable escalation pending |
| R04-D10 | PARTIAL | Sales/Persistence/SalesTransactions.cs; SalesDailyExpenseHandover.cs | Close fences unresolved physical movements and demands exact classification of outstanding scheduled expenses; non-expense eligible obligation transfer and offline event reconciliation pending |
| R04-D11 | PARTIAL | Sales/Persistence/SalesHistoricalDrawerRecovery.cs | Historical evidence boundaries exist; authorized refund funding needs assessment |
| R04-D12 | PARTIAL | Erp/Persistence/PostgresErpMixedReversal.cs | Original tender lineage exists; integrated verification pending |
| R04-D13 | PARTIAL | Erp/Persistence/PostgresErpMixedReversal.cs | Assess partial clearing-first allocation |
| R04-D14 | PARTIAL | Erp/Persistence/PostgresErpTransactions.cs | Historical costs exist; condition-based recovery pending |
| R04-D15 | PARTIAL | Sales/Persistence/SalesTransactions.cs | Pricing snapshots exist; promotion policy pending |
| R04-D16 | NOT IMPLEMENTED | Sales | Discount compatibility/priority/limits pending |
| R04-D17 | PARTIAL | Sales/Persistence/SalesOrderDraftsChannelsKitchen.cs | Channel policies exist; scheduled branch prices pending |
| R04-D18 | PARTIAL | Erp/Persistence/PostgresErpStockOperations.cs | Stock adjustment path exists; approval thresholds pending |
| R04-D19 | PARTIAL | Erp/Persistence/PostgresErpStockOperations.cs | Counts exist; concurrent cycle count assessment pending |
| R04-D20 | PARTIAL | Erp/Persistence/PostgresReplenishment.cs | Consumption/lead-time recommendation implemented and tested; supplier commitment still requires approval |
| R04-D21 | PARTIAL | Erp/Persistence/PostgresErpProcurement.cs | Procurement authority exists; pathway thresholds pending |
| R04-D22 | PARTIAL | Erp/Persistence/PostgresErpPurchaseBatches.cs | Partial receiving exists; configurable variance controls pending |
| R04-D23 | PARTIAL | Erp/Persistence/PostgresErpFinance.cs | Invoice/AP path exists; three-way policy pending |

## Retained scope

R01 PARTIAL: composed product workspaces; connected task journeys not yet rerun. R02 PARTIAL: native bridge wired to shift-close product queue; Android/Windows compile passed, physical qualification pending. R03/R04 see all 41 IDs above. R05 NOT ASSESSED: exact-composition PostgreSQL/browser/restore evidence pending; independent Nox/Jane acceptance excluded. R06 PARTIAL: existing deploy/beta manifests/runbooks, exact candidate packaging and populated restore pending. Original issues #1–40 and #45 still require individual reconciliation; omission is not completion.

## Current evidence and continuation

PASS: strict qualification API build with Host/Business/Cart/FinanceCustody/Recovery enabled, zero warnings/errors on initial donor composition. Completed: PostgreSQL Sales 67/67, ERP 98/98, Printing 15/15, web 16/16, client browser 17/17; Windows and Android Release builds zero warnings/errors; three web profiles and isolation passed. Exact receipts: tests/*/TestResults/cx07-*.trx. Next: connected full-day fixture, remaining business verticals, deployment recovery. No final integrated acceptance claimed.

Daily schedule increment (2026-12-04): versioned, manager-published daily expense list; explicit cashier request binds the exact enabled revision, amount, and description to the current shift business day. A branch/category/day unique index prevents duplicate scheduled requests across concurrent cashiers and subsequent shifts. Existing allowance, independent approval, physical intent/completion, and journal controls remain in force. Focused synthetic PostgreSQL schedule test passed (1/1, `tests/Cafe.Sales.Tests/TestResults/cx07-daily-schedule.trx`); strict qualification API and web production builds passed. Expense suite and connected UI qualification remain pending at this checkpoint.

Transaction cap increment (2026-12-04): optional immutable `Transaction` allowance revision adds a per-request ceiling while retaining mandatory enabled `Daily` and `Shift` caps. Synthetic PostgreSQL expense suite passed 4/4 (`tests/Cafe.Sales.Tests/TestResults/cx07-expense-transaction-limit.trx`), including limit rejection before cash movement; strict API and web production builds passed.

Opening fixed-float increment (2026-12-04): a manager may publish immutable, drawer-scoped fixed-float revisions. When a register has a policy, opening rejects stale revisions, unequal cashier count or amount, and disabled policy; accepted opening records immutable policy revision, count, evidence reference and actor in the same shift transaction. Database constraints bind funding evidence to the original drawer and cashier and reject policy/count mismatch. The cashier UI requires the enabled policy and evidence; the manager UI can select registers without a device-bound cashier projection. Synthetic PostgreSQL opening tests passed 1/1 before and after database guard (`tests/Cafe.Sales.Tests/TestResults/cx07-opening-funding.trx`, `cx07-opening-funding-guard.trx`); complete Sales regression passed 71/71 on the pre-guard source (`cx07-sales-opening-funding.trx`); strict API and web production builds passed. This is count attestation, not independent verification of physical funds. Prior-shift transfer and additional opening funding remain unimplemented.

Full-turnover closing increment (2026-12-04): immutable drawer-scoped closing policy selects the supported full-turnover mode. Cashier performs an independently approved `Drop` through the existing physical movement and journal path before blind count; after counting, a different named recipient acknowledges each exact applied and posted drop. Close requires zero expected and counted cash and all drop receipts, and records the policy revision. Database triggers also reject forged self-receipts and direct close without receipt. Synthetic PostgreSQL test passed 1/1 before and after database guards (`tests/Cafe.Sales.Tests/TestResults/cx07-full-turnover.trx`, `cx07-full-turnover-db-guards.trx`, `cx07-full-turnover-final.trx`); complete Sales regression passed 72/72 (`cx07-sales-full-turnover.trx`). Qualification web build passed with `VITE_CAFE_QUALIFICATION_BUSINESS=1`, and web unit tests passed 17/17 including source-bound command envelopes. No new cash movement or duplicate journal is created by acknowledgment. Other cash disposition modes and intershift cash transfer remain pending.

Daily expense handover increment (2026-12-04): a counted shift must name every unresolved scheduled expense in its exact close command. Immutable handover rows preserve original cashier, shift, request and obligation business date; the successor shift submits a fresh request linked to that predecessor under its own custody and current schedule revision, including across business days. A root/day index and unique predecessor-successor index fence duplicate chains, and a database trigger rejects forged successors. Old pending requests cannot execute after close; active or physically unresolved requests cannot be superseded. The daily allowance excludes carried predecessor reservations, while the successor is charged to the actual execution shift day and remains subject to current caps and independent approval. Focused synthetic PostgreSQL handover test passed 1/1 for same-day handover (`tests/Cafe.Sales.Tests/TestResults/cx07-daily-handover.trx`, `cx07-daily-handover-final.trx`) and 1/1 for simulated next-day handover with trigger repair (`cx07-cross-day-handover-repair.trx`); complete Sales regression passed 73/73 on exact commit `92bdf8f` (`cx07-sales-cross-day-final.trx`, recovered on custody handoff, SHA-256 prefix `61B685DD79105623`). Qualification API and web builds passed. Connected browser qualification and non-expense obligation transfer remain pending.

Merchant settlement & assisted reconciliation increment (2026-12-04, Antigravity exclusive executor): `20261204002300_MerchantSettlement` adds immutable channel-scoped settlement policy revisions (`GCASH`, `MAYA`, `CARD`, `BANK`) with explicit clearing/settlement/fee accounts, T+N delay, exact integer bps + fixed fee + explicit rounding mode (`HALF_UP`/`FLOOR`/`CEILING`), and variance tolerance. `UnsettledClearingTendersAsync` surfaces confirmed, unreversed, unsettled `ManualClearing` tenders with expected settlement dates and payouts without conflating payment confirmation with bank settlement. `PrepareMerchantSettlementAsync` matches actual deposits/fees to exact clearing tenders and routes unexplained gaps or out-of-tolerance variances to `DiscrepancyReview`. `DecideMerchantSettlementAsync` requires independent `approve_finance` authorization, refuses automatic posting/write-off of unexplained clearing gaps, requires explicit fee-variance authorization for fee discrepancies, posts one balanced idempotent `merchant_settlement` journal respecting open period locks, and records `erp_merchant_settled_tender` PK locks preventing double settlement. Focused PostgreSQL 17 test passed 1/1 (`tests/Cafe.Erp.Tests/TestResults/cx07-merchant-settlement-verified.trx`; prior fixture/constraint failures preserved in `cx07-merchant-settlement.trx`, `cx07-merchant-settlement-repair.trx`, `cx07-merchant-settlement-final.trx`). Zero Platform edits or new grants.


