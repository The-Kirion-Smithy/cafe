# CX-04 implementation register

Authority: Engineering Hub #7386841049. Exclusive writer: Codex, authenticated Kirch-Nairu291564617. Branch forge/cafe-r1-cx04-full-feature. Development only; release/BETA HOLD. Checkpoints are recovery points, not acceptance.

## Frozen composition
R11 06c28a610bdc7a7527e5c912e62a72cf3301815b; W01 141895c591c9f3ae448b3993948b643840ac94b9; W02 f3025767412b4174b3bd99d7c3bf579a8b126fce; W03 bbac3bed7f1488b74f21f5fce3394d50917b5652; W04 05c2481ab455e3e7e9b52861bade7d26470794fa. Four nonoverlapping change manifests relative to approved dispatch base29f29209d62e284df5dbab92bdec0201df68df9e:20/47/48/121 files. Merge retains all exact donor ancestry; source composition applies those manifests onto R11. Original branches preserved.

## Restrictions and evidence
I01: restricted Platform corrections/operations and denied grant equivalents remain BLOCKED, including COR-HOST/DEVICE/ROLE/SYNC and binding INSERT privilege. No substitute endpoints or relocated authority. New development authority does not resolve these. New features remain fail-closed outside authorized development/qualification. No production DB, main promotion, release/deployment, fiscal or UOM activation. standardUnitSubmissionQualified=false. Independent Nox/Antigravity acceptance separate; old candidate evidence never transfers automatically.

Actual installed Forge adapter0.3.0-rc.2 (upstream0e8765de6e0e87ea9b4503714f08fa650e1a79c6), Ponytail5.3.3 loaded. Private Track Z provenance stays outside public source. Existing architecture/transactions/ledger only.

## Package navigation
|Package|Implementation status|Current missing work/dependency|Canonical decision|Developer evidence / checkpoint|
|---|---|---|---|---|
|A recipe/product|PARTIAL|Binding write denied privilege BLOCKED; investigate actual3-unit confirmation without changing restricted Platform|ADAPT C1/C2; CX03 retained|Incoming demand/cost/readiness source retained|
|B inventory/procurement|PARTIAL|Existing normalization/PR/PO/RR/returns/count/waste/transfer retained; packaging, lots/expiry and replenishment residuals|ADAPT C3 where compatible|Baseline pending|
|C menu/POS|PARTIAL|Cashier menu Platform mismatch BLOCKED; modifiers/categories/barcode residuals; preserve actual sales custody|ADAPT C1/C2|Baseline pending|
|D expenses|PARTIAL|Existing approved drawer execution retained; request/category lifecycle absent; new persistence must respect I01|ADAPT C6|Baseline pending|
|E disbursements|PARTIAL|Existing direct settlement retained; voucher approval/evidence lifecycle absent|ADAPT actual payment evidence|Baseline pending|
|F financial reporting|PARTIAL|CX02/CX03 retained; historical cost/profit/export residuals, historical guarded recovery remains restricted|ADAPT C11, no inferred cost|Baseline pending|
|G documents/setup|PARTIAL|Existing IAM/people/internal documents retained; original physical/native/fiscal requirements unqualified|REUSE existing document authorities|Baseline pending|
|H bookings/events|PARTIAL|Calendar-only baseline; real stock commitments/deposits/convert absent|NEW stock-aware behavior; reuse reservation|Baseline pending|
|I remaining original requirements|PARTIAL|Track each original issue below; I01 excludes specified corrections, not unrelated source work|Targeted consultation only|Baseline pending|

## Original requirement index
States describe implementation, not runtime acceptance. PARTIAL is an intake state where the baseline contains relevant implementations but residual coverage has not yet been reconciled by targeted work. No completeness claim from an issue title or closed status. Runtime/physical qualification remains separate for every row.

|ID|Requirement|State|Missing behavior / dependency / source checkpoint|
|---|---|---|---|
|#1|[EPIC][P0] CAFE ERP — clean-room rebuild, five-hour engineering sprint|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#2|[P0][REGRESSION F1] Paid order must reach kitchen exactly once|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#3|[P0][REGRESSION F2] Stock strategy is authoritative and editable|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#4|[P0][REGRESSION F3] Recipe readiness and stock consumption fail closed|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#5|[P1][REGRESSION F4] Preserve multi-step setup drafts and recovery|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#6|[P0][REGRESSION F5] Delivery schema and state transitions verified against real DB|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#7|[P0][REGRESSION F6] Delivery fees cannot diverge from frozen bill|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#8|[P1][REGRESSION F7] Handoff, final invoice and print workflow|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#9|[P1][REGRESSION F8] Refund and settlement work queue|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#10|[P0][FOUNDATION] Modular monolith, database, API contracts and reproducible setup|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#11|[P0][SECURITY] Branch feature switches and role permission matrix|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#12|[P0][SECURITY] Authentication, session, audit and privacy|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#13|[P0][UX] Premium design system and responsive application shell|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#14|[P0][UX] First-run setup, readiness and operational navigation|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#15|[P0][CATALOG] Menu, variants, modifiers, prices and product availability|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#16|[P0][POS] Counter, dine-in, takeout, tables and order lifecycle|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#17|[P0][PAYMENTS] Tender, discounts, fees, credit and settlement ledger|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#18|[P0][KITCHEN] Station routing, preparation display and handoff|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#19|[P0][INVENTORY] Ingredient and packaged stock ledger|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#20|[P0][PROCUREMENT] Supplier master, PR, PO, RR and returns|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#21|[P0][ERP] Accounts payable, disbursement and supplier settlement|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#22|[P0][ERP] Customers, accounts receivable, collection and credit limits|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#23|[P0][ERP] Double-entry ledger, accounting periods and financial statements|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#24|[P0][CASH] Shift drawers, expenses and cash reconciliation|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#25|[P1][FULFILLMENT] Delivery, bookings, events and coffee-cart operations|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#26|[P1][PEOPLE] Employees, attendance, schedules and incidents|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#27|[P1][REPORTING] Owner dashboards, operational and ERP reports|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#28|[P1][DOCUMENTS] Document registry, printable forms and numbering|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#29|[P0][COMPLIANCE] Philippine MSME fiscal and privacy policy validation|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#30|[P0][POLICY][LEGACY] Debit and credit merchant payout accounting|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#31|[P0][CONFIG] Business policy, settings inheritance and safe change history|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#32|[P0][RUNTIME] LAN operation, deployment and backup/restore|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#33|[P1][SYNC] Multi-branch replication and offline capability boundary|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#34|[P0][CI] GitHub Actions build/test/evidence pipeline|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#35|[P0][QA] Full-day operator acceptance and ledger reconciliation|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#36|[P0][QUALITY] Code quality, skill discipline and independent acceptance|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#37|[P0][GOVERNANCE] Worker permissions, lane custody and dependency handoff|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#38|[P1][MIGRATION] Data import, export and legacy transition|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#39|[P1][PRODUCT] Customer experience and optional hospitality capabilities|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|
|#40|[P0][RELEASE] Deployment evidence, release candidate and explicit blockers|PARTIAL|Baseline retained; map residuals during relevant vertical; independent qualification pending|

## Resume
Current action: compile exact composed baseline once, then trace checkout3-unit refusal and implement highest-value unblocked vertical. No dirty application edits at composition. Preserve raw local build evidence and original diagnostics. Next checkpoint updates this section with exact actions and implementation limits.


## Checkpoint 01 — purchasing-unit persistence and actual procurement integration
Production: ERP-owned development-only additive migration20261204000100_PurchasingUnits; immutable item/supplier revisions, append-only retirement/use lineage; source-bound publication, standard-unit/package mutual exclusion, exact existing rational conversion; PR normalized once, PO inherits original revision/entered evidence, partial RR uses same quantity/value authority and preserved residual. Retired revisions unavailable for new requests, retained existing orders/replays work. Existing command null omission/digests preserved. Real qualification-only UI defines/retires units, submits PRs, uses existing independent approval/PO, receives exact pack quantities and displays persisted lineage. Operational/ordinary API and UI stay off; standard-unit gate remains false. No new grants or Platform/deploy/shared persistence edits. Only development-owner DB execution verified; named runtime privilege/activation remains pending. Package B PARTIAL (persistent purchasing units implemented in development; recipe entered-unit lineage/lots/expiry still open).
Developer evidence: strict API build0 warnings/errors; qualification and operational web builds PASS after correcting scoped date helper (originalTS2304 retained); PG17.12 three affected ERP factsPASS after Docker engine recovery (original3 connection failures retained). Migration fresh install through real EF executed. No whole-suite rerun.
Checkout trace: old Wave02c harness omits custody.epoch and custody.version for both fractional probes; zero defaults cause exact original custody/version refusal before ingredient rules. Current xUnit2031 already corrected in incoming W02. Added actual valid-custody3-unit/30g reservation+payment/preparation regression; its result logged separately. Cashier menu/permission discrepancy remains I01 BLOCKED, no alternate route or permission bypass.
Next: implement historical consumption cost reporting from immutable actual movements, then other eligible original requirements. Baseline130a69731b6675fde37c5a407cf3e5c601e65dc2; PR47. No source outside this campaign branch mutated.

## Checkpoint 02 — historical sale consumption cost reporting
Package F PARTIAL: implemented development-only GET historical-sale-costs under existing stock_read plus independently rechecked sales/report.read. Full source derives original bill snapshots, consumed reservation completeness, exact immutable per-location/item consumption movement cost, original journal lineage/amount validation and linked full-return credits. Unknown/missing reservation or bill evidence stays null; current MWA, recipe, price, account mappings and net revenue are never inferred. Existing React reports screen has inclusive sale-business-date filters, bounded pagination and component movement/journal drilldown; unmounts on either permission loss. No new schema/grant/Platform change for this report.
Strict API and qualification client builds PASS; focused real PG17.12 consumption200 -> linked return200/net0, incomplete history null, and additional permission refusal PASS. Formal runtime/UI acceptance pending. Valid-custody fractional Sales PG test PASS (quantity3 reserves30g and consumes once with correct cost300), retained old harness's missing custody fields documented, no change to authoritative Sales or blocked Platform menu.
Next action: server-authoritative complete-period financial export, then eligible operational lifecycle work. Current production diff self-reviewed non-accepting. Raw local evidence cx04-evidence/historical-cost.log and fractional-checkout.log.

## Checkpoint 03 — complete-period financial export
Package F/#38 PARTIAL: added qualification-only trial-balance.csv under unchanged journal_read; exact server complete-chart/date report and totals, inclusive dates, inactive history, nullable operating contribution retained, UTF8/CRLF and spreadsheet formula-text neutralization. Existing report UI has a direct authorized download link; no client page subtotal substituted, no protected binary retained. No new schema/grant. API/qualification web builds and focused real-PG CSV content/permission regression PASS. Next eligible work: stock-aware booking commitments using existing reservation/release authority; deposits/earned revenue remain distinct and unimplemented.

## Checkpoint 04 — real stock-aware booking commitment
Package H/#25 PARTIAL: development-only immutable booking commitment/release migration20261204000200, exact current catalog price/recipe snapshot and existing ERP reservation authority. Commit requires existing future Reserved calendar/version plus menu.read; unavailable/unsupported/stale requests roll back, same-source replay once. Existing future calendar revise refuses active stock promise until release; cancellation releases original reservation atomically. Explicit release supports started calendar without rewriting sealed past calendar history. Booking UI connects existing calendar and published menu selection to reserve/release/history. No deposits/sale/payment/revenue created; sale conversion/deposit/refund lifecycle still outstanding. No new grants/Platform edits; ordinary and operational feature paths remain absent.
Focused strict API/web compilation and real PG17.12 booking-reserves8/competing-sale3-refused/cancel-releases8/replay-once, physical10/value1000 unchanged PASS. Added release outbox emission in shared release core (also covers ordinary calendar cancellation with committed stock). Fresh isolated migrations exercised. Independent named-role/runtime/expiry/concurrency qualification still separate.
Next: add controlled supplier disbursement requests/approval/documented-payment recording through existing allocation authority; no bank execution and no inferred payment evidence. Resume from this commit; original worker refs and immutable qualification jobs unchanged.

## Checkpoint 05 — supplier disbursement request/decision/documented-payment recording
Package E/#21 PARTIAL: ERP-owned qualification-only migration20261204000300 adds immutable request, independent decision and recorded-payment attestation. Requests hold same-supplier AP lines and funding account matching approved AP mapping. Approval/rejection causes no allocation or money movement; approval defaults10 minutes, approver configurable1–15 minutes, with live session/role recheck and expiry checked after locks/effects before commit. Recording requires actual paid date (no future date), normalized unique payment reference and explicit evidence reference; all lines reuse existing AllocateAsync in the single caller transaction. No bank/payment-provider execution; method is operator-declared evidence, not independently verified transfer. Reused inner allocation identities cannot be adopted as a second voucher; outer exact replay remains once-only. Stale later line rolls back prior lines, receipts and journals. New UI connects supplier/invoice selection, request, independent decisions, actual recording and lineage history. Existing external-payment direct settlement remains unchanged.
Strict source/client compilation and focused real-PG proof PASS: approval not payment, self-approval refusal, multi-invoice partial settlement once, exact replay, duplicate reference/source refusal, reused allocation refusal, valid-first/stale-last atomic rollback, balanced journals. Reversal and treasury-method configuration remain outstanding; production/operational activation and restricted nonowner grants unimplemented by design. No Platform source/denied grants modified.
Next: own-shift cashier expense submission/independent decision tied to existing physical drawer execution; preserve uncertain-effect recovery and existing approval context. No routine handback.

## Checkpoint 06 — cashier expense request lifecycle
Package D PARTIAL: qualification-only Sales-owned migration20261204000400 preserves categories/retirement, original-custody submission and independent decision facts. Submission uses existing drawer-operation-complete privilege; category/decision uses existing approve-cash-operation. Approval creates the original typed approval and immutable approval context in the same transaction, with original expiry/version/independent manager checks. No cash or journal on approval. Physical intent/completion remains the original Sales endpoint, with exact request amount/reason/custody/approval matching; original budget, uncertain-effect recovery, period and balanced finance posting remain authoritative. Reject/withdraw are immutable terminal metadata. Real own-shift/manager UI and paginated history show Pending/Approved/stale/physical pending/executed, with original posted journal. Existing protected reads now invalidate on session/permission changes; booking history uses its actual Sales permission. No Platform changes, denied grant, alternate physical posting or new reversal policy.
Strict API/qualification UI builds PASS; real PG request replay, self-approval refusal even with permission, approval-not-cash, tampered amount refusal, exact original completion replay-once, balanced250 expense, rejection/withdrawal, authoritative history PASS. Existing locked-period rollback/recovery and booking cancellation tests PASS. Runtime/named-role and independent review pending. Reversal remains outstanding/inactive.
Next: complete persisted replenishment thresholds and actionable inventory reporting through existing stock authority; continue the campaign.
