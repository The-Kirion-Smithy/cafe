# OPERATIONFORGE — CAFE-ERP-R1 / REQUIREMENTS CONSOLIDATION R1

**State: REQUIREMENTS BASELINED — IMPLEMENTATION LEASES NOT ACTIVATED — BETA/PRODUCTION HOLD**
Technical Authority: Kirch-Nairu. Decision interview: 41 approved decisions (R03-D01–D18 and R04-D01–D23). This register records those decisions; derived engineering/acceptance requirements below are explicitly distinguished. No release, privileged access, production grants, merge, or source mutation is authorized by this publication.

## 1. Governing sources and precedence

- [Original engineer-authorized product contract, exact baseline](https://github.com/The-Kirion-Smithy/cafe/blob/e1344a62bf4d48f11e5c5a1c5f506811054a15f6/docs/CAFE-ERP-R1-CONTRACT.md), 28 original decisions.
- [CX04 authority and scope](https://github.com/The-Kirion-Smithy/cafe/blob/e1344a62bf4d48f11e5c5a1c5f506811054a15f6/docs/cx04/AUTHORITY.md); issues #1–40; Track Z #45. Existing I01 restrictions, frozen refs, independent review, permission boundaries and fiscal validation survive. This is not a bypass or replacement for that authority.
- [R01 donor PR #50](https://github.com/The-Kirion-Smithy/cafe/pull/50), head 8f0dd2e841dc51257b8707f828bc810ddf8eafb2.
- [R02 donor PR #49](https://github.com/The-Kirion-Smithy/cafe/pull/49), head 564526c2c58cc8fd3bd96008d5546e31cef05833.
- Both donor PRs read back open/unmerged. Common declared parent e1344a62bf4d48f11e5c5a1c5f506811054a15f6. Do not mistake donor evidence for an integrated candidate.

The original contract remains in force except for explicitly amended product decisions. R03-D18 amends original decision 7: strict pay-before-preparation remains default; a configured, approved credit authorization may separately permit preparation, never by pretending credit is payment. R03-D17 supplies the missing negative-stock costing policy, not authorization to enable it without qualification. R03-D04 supplies an audited manual kitchen fallback, not permission to claim digital dispatch. Original decision 8 (independent manager approval of every refund/void) survives configurable processing roles. The original manual electronic evidence model survives; no live payment gateway is implied. Configurable accounting basis and non-VAT fiscal boundaries remain subject to professional/regulatory validation. No original feature is deleted by omission.

## 2. R03 — Operational authority: approved decision register (18)

| ID | Binding product decision |
|---|---|
| R03-D01 | A disconnected individual cashier may continue cash sales within allocated stock and valid custody/authority. |
| R03-D02 | Hybrid stock allocation: automatic by default, manager adjustments authorized; no double allocation or unsafe reclamation from disconnected terminals. |
| R03-D03 | Configurable offline authorization duration, bounded by available allocation and shift expiry; stored transactions remain recoverable after expiry. |
| R03-D04 | Use qualified local kitchen communication when available; otherwise cashier explicitly accepts a prompt to include a distinct kitchen ticket in receipt printing and perform audited manual handoff. Do not claim digital delivery or duplicate preparation after reconnect. |
| R03-D05 | Offline blind cash count may be recorded locally; final shift close waits for synchronization/reconciliation and required supervisor approval; no further sales under a closing shift. |
| R03-D06 | Offline cash sales and cash change only; expenses, refunds, drops and additional float require connectivity. No offline void, electronic tender or credit. |
| R03-D07 | Central owner portal provides operational monitoring, configuration, remote approvals and authorized transactions; branch server remains authoritative; granular permissions and audit apply. |
| R03-D08 | Queue only permitted non-security-sensitive remote configuration while branch offline; financial transactions, approvals, security changes and revocation require live connection. Revalidate authority and version on execution; show queued status. |
| R03-D09 | Versioned company defaults, controlled branch overrides, centrally lockable settings, historical policy snapshots. |
| R03-D10 | Preserve permitted overrides, enforce central locks, explicitly resolve conflicting changes to same record; no silent last-write-wins. |
| R03-D11 | Manager-supervised device transfer verifies outstanding transactions, physical cash custody and previous device status; preserve unreconciled allocations and events. |
| R03-D12 | Named password login establishes session; personal PIN is optional quick unlock within valid session, not independent authentication. |
| R03-D13 | Risk-based reauthentication: PIN for routine sensitive approvals, full password for high-risk actions such as permission changes, custody transfer and financial reversals; independent approval where required. |
| R03-D14 | Role templates plus custom roles, granular grants and branch assignments; prevent privilege escalation and removal of last owner; audit changes. |
| R03-D15 | Controlled module wind-down: block new work, allow authorized completion of existing obligations and access to historical records. |
| R03-D16 | Insufficient stock refusal default; branch-configurable override permissions, limits and approvals with reason and reconciliation; no offline over-allocation. |
| R03-D17 | Negative-stock provisional cost uses last valid moving weighted average. Actual cost later produces auditable adjustment, not historical journal rewriting; accountant validation before activation. |
| R03-D18 | Branch-configurable approved customer credit may authorize preparation within credit limits and authorization; strict confirmed full payment remains default; proper AR recognition. |

## 3. R04 — Business and financial requirements: approved decision register (23)

| ID | Binding product decision |
|---|---|
| R04-D01 | Payment-method-specific settlement account, schedule, fee and reconciliation policy; distinguish payment confirmation from settlement. |
| R04-D02 | Assisted merchant reconciliation calculates expected payouts, matches actual deposit/imported statements, requires authorized confirmation before posting; discrepancies enter review. |
| R04-D03 | Configurable expense categories, per-transaction/daily limits and approvals, with owner-defined predictable daily cashier expense list; high-risk expenses independently approved. |
| R04-D04 | Approval requirements configurable per recurring expense; preauthorized items may be executed within limits, not automatically disbursed. |
| R04-D05 | Dynamic drawer-funded expenses tracked per shift and business day. Allowance is authorization, not a separate cash fund or expense posting. Actual disbursement alone reduces physical drawer balance. |
| R04-D06 | Outstanding daily expenses pass to the next shift; separate configurable shift allowances; prevent duplicate execution of completed daily expenses. Clear opening and closing rules. |
| R04-D07 | Hybrid opening funding: fixed float, verified prior-shift cash transfer, independently authorized additional funding; incoming cashier counts and acknowledges custody. |
| R04-D08 | Branch-configurable closing cash disposition: full turnover, retained float, verified next-shift transfer or treasury deposit; entire actual cash disposition traceable. |
| R04-D09 | Configurable shortage/overage thresholds and escalation; minor discrepancies simplified supervisor approval, significant discrepancies investigated before close; no silent correction. |
| R04-D10 | Controlled handover of eligible open obligations with original attribution; unresolved physical cash movements, unreconciled offline events and critical financial inconsistencies block final close. |
| R04-D11 | Authorized cashiers, managers or finance personnel may process historical refunds with independent approval and explicit funding source; original shift/history immutable. |
| R04-D12 | Refunds through original payment channel only; no cross-channel substitutions. |
| R04-D13 | Clearing-first partial mixed-tender reversal, bounded by remaining original tender components; e.g. 600 cash + 400 GCash, refund 500 = 400 GCash + 100 cash. |
| R04-D14 | Condition-based physical return recovery: authorized classification resellable/damaged/wasted/not returned; only eligible stock restored at historical cost; no automatic ingredient recovery for consumed products. |
| R04-D15 | Scheduled, product/customer/quantity-based and discretionary discounts governed by permissions and approval limits. |
| R04-D16 | Configurable discount compatibility, priority, combined maximum and minimum selling price; statutory requirements separately respected. |
| R04-D17 | Company base price, authorized branch/channel overrides and scheduled effective-date price history; historical orders retain original prices. |
| R04-D18 | Inventory adjustment thresholds by quantity/value, reasons and approval; significant discrepancy investigation and independent approval. |
| R04-D19 | Full, selective and continuous cycle counts; temporary item restrictions as necessary; account for concurrent movements. |
| R04-D20 | Assisted replenishment recommendations use minimum/target stock, consumption, outstanding purchases, reservations and supplier lead time; authorized review and approval before supplier commitment. |
| R04-D21 | Direct and formal procurement pathways selected by spending thresholds, supplier policies and approvals; preserve common inventory/financial authority. |
| R04-D22 | Partial deliveries, quantity and price variances within configured receiving limits; independent approval beyond limits; preserve original PO. |
| R04-D23 | Configurable three-way match for formal purchases, simplified verification for direct purchases; variance tolerances and independent exception approval. |

Transcription note: the interview replies to Q31 and Q32 contained stray option numbers alongside explicit full-text selections. Register preserves the full-text selections (clearing-first and condition-based recovery), consistent with subsequent acknowledgments; no alternative selection inferred.

## 4. Cross-cutting operational acceptance (derived, not additional owner decisions)

- Shift lifecycle: named cashier + branch + device + drawer + business day; verify funding and actual opening count; active custody; initiate close and fence further sales; classify outstanding obligations; blind count; discrepancy resolution; record cash disposition with transfer identity/recipient acknowledgment; seal immutable close; print shift summary; release custody only as authorized. A pending handover/print is not a completed physical effect. Day-level expense schedule remains separate from shift-specific actual movements; prevent duplicate recurring expense execution across simultaneous cashiers and handovers. Link inventory purchases funded from drawer to the actual purchase/receipt/posting rather than duplicate expense recognition.
- Cash equation: opening actual accepted funds + actual cash receipts/additions − cash refunds/paid-outs/drops = expected cash before final disposition. Allowances, pending noncash evidence and undelivered transfers are not physical cash. Record shortages/overages and dispositions separately; avoid counting the same funds in two drawers. Closing count remains blind; authorized supervisor sees reconciliation.
- Sales: retain immutable product/price/discount/recipe/policy snapshots, exact decimal amounts, reservation at confirmation, consumption once at prep start, release unprepared reservations. Approved credit is a distinct entitlement and AR obligation; never an offline exception. Pending electronic evidence does not authorize prep. Refunds preserve original tender lineage and independent manager approval; original-channel funding only. Reversal does not imply return, and failed/unconfirmed external effects need reconciliation, not blind retries.
- Inventory/finance: one authoritative movement and posting path; moving weighted average, historical returns, exact unit conversions, closed-period refusal, immutable balanced journals and linked reversals, no duplicated stock/ledger effects. Supplier invoice match records original order, actual goods, invoice and exceptions independently; partial receipts/open quantities and AP allocations remain traceable. Merchant reconciliation matches deposits and fees to actual clearing positions; unexpected variance is not automatic write-off. No card PAN/CVV, no claimed live provider integration.
- Offline/sync: local durable transactions and outbox; immutable IDs and order/sequence; bounded stock allocations; stale authority expiry; branch-authoritative commits and idempotent replay; explicit quarantine/acknowledgment; central freshness and queued states. Prove lost-response recovery, no duplicate preparation, double sale, cross-branch mutation, privilege escalation or double posting. No promise of immediate offline revocation.
- Settings: scoped and versioned; server-enforced dependency/permission rules, reason/audit and explicit conflict resolution. Owner-configurable thresholds are data, not developer-hardcoded financial approvals. Conservative refusal when required policy or authorization is missing.

## 5. R01–R06 retained scope, current evidence and closure gates

**R01 — Product experience.** Retain premium touch-first POS, clear role workspaces, product search/grid/cart and checkout, kitchen tickets, manager cash/approval work, owner branch KPIs and drilldown, catalog/recipe/stock/procurement/AP/AR/financial documents, people/admin/onboarding and real exception/recovery workflows. Expose new R03/R04 policies and their human-readable status without simulating backend effects. PR50 reports modularized experience, role/branch routing, 9/9 web unit and 17/17 client-only browser checks; connected receiving 409 (missing approved synthetic posting maps) and later auth 429; full connected journey NOT passed. Gate: real integrated desktop/tablet workflows, accessibility, screenshots, actual operator task completion, no false success, role/branch/permission boundaries.

**R02 — Native applications and printing.** Retain Windows, Android and web; configurable 58/80mm thermal and A4/PDF; Android 80mm Bluetooth POS and automatic shift-close summary, owner PDF/XLSX with optional print. PR49 reports hardened native bridge, durable print uncertainty recovery, 14/14 printing checks per native target, 16/16 web and 16/16 client recovery; CI run 47287816766. Native UI adapter exists but not wired into actual product print call points. Unsigned APK/portable ZIP, signing secrets and physical printer/device qualification outstanding. Gate: exact integrated native packages, verified HTTPS/origin/device/job/payload, physical install, 58/80mm actual paper, reprint/copy audit, uncertain recovery, denied permission, no browser fake success. Queue acceptance != physical print.

**R03 — Operational authority.** Implement/reconcile approved D01–D18 without bypassing existing I01 and COR-HOST/DEVICE/ROLE/SYNC restrictions. Reconcile legitimate migration/permission/route readiness and authoritative cashier stock projection/recipe binding; preserve standardUnitSubmissionQualified=false until independent activation approval. Branch-local + central owner and genuine offline behavior remain required, not a web cache. Gate: exact operational profile with least privilege, real PostgreSQL transactions, named role/branch/device, no restricted-route bypass; live/disconnected/reconnected evidence and immutable custody. I01 requires legitimate resolution, not alternate routes or accounts.

**R04 — Business/financial requirements.** D01–D23 augment existing issues, COR/FB/FIN and Track Z scopes. Reuse authorized canonical patterns and existing postings; verify coverage before coding. Residuals to trace include expense and supplier disbursement lifecycle/reversals, merchant settlement, AP/AR allocation and corrections, stock-aware bookings, pricing/discounts, count/waste/transfer, procurement matching/returns, opening balances and CSV master import/dry-run/duplicate handling, existing reports and document lifecycles. No assumption that every open issue means absent implementation. No invented tax, accounting, legal or fiscal rules. Gate: persisted source-to-ledger/inventory/drawer/clearing oracles, exact replay, partial/reversal cases, cross-period refusal and financial statement reconciliation.

**R05 — Independent release assurance.** Nox fresh nonauthor review of exact integrated SHA/tree; Jane/operator runtime and actual human UAT distinct from self-review. Real PostgreSQL synthetic full-business-day test from opening through sales/kitchen/receiving/expenses/settlement/close/reporting and restart/reconnect; persisted independent expected-state oracles; negative authority and failure paths. Test receipt identifies command, exact SHA, environment, PASS/FAIL/NOT RUN and artifact. Native physical evidence and CPA/BIR disposition separate. P0 quarantine, P1 rework; no acceptance by green CI alone or an elapsed deadline.

**R06 — Infrastructure/deployment.** VERIO/Kurt field operations: approved exact operational candidate, restricted service roles, validated schema readiness, TLS trust and device onboarding, signed/approved packages, service startup, backup retention/off-device copy, restore of populated business state, recovery drills and operator runbook/training. Prior restricted-profile/identity restore is not full business-data recovery or operational deployment. No production credentials in repo; no privileged changes without authority. Gate: exact candidate and physical runtime receipt, independent review and explicit owner GO. No release inferred.

## 6. Derived defaults and remaining external/authority decisions

Routine defaults may be chosen conservatively within approved policy: deny unspecified grants, refuse unconfigured risky operations, no discount stacking by default (subject to law), independent approval default for cashier expenses, exact historical snapshots, no silent reconciliation. Do not hardcode monetary thresholds, duration, transfer precedence, fee rounding, discount priority or business-day cutoffs as owner-approved values; supply explicit configuration and documented safe behavior. Branch defaults/overrides are subject to central locks. Specific legally required discount and fiscal treatment, accounting basis, provisional costing adjustment method, evidence retention and live gateway contracts require appropriate external validation; keep affected features gated rather than guess. No additional requirements interview needed for routine engineering choices.

## 7. Proposed execution order (not an active assignment)

1. Freeze this requirements register; map each ID and original issue to observed implementation, missing behavior, test and authority dependency. Status vocabulary: VERIFIED / PARTIAL / NOT IMPLEMENTED / BLOCKED / NOT ASSESSED; a test or UI alone is not full coverage.
2. Reconcile exact CX05 common parent and PR49/50 heads, actual ancestry and changed paths; compose a new authorized integrated candidate only under an explicit lease. Preserve donors, I01 and protected refs; do not force-push or merge main.
3. Establish R03 operational prerequisites and R04 financial verticals with distinct leases and file boundaries; parallelize only disjoint work, max three active writers. R01/R02 complete actual operational and print integration on approved contracts; hardware preparations may run independently if authorized.
4. Build/compile/self-review/fix/checkpoint/continue under existing OperationForge rules; bounded source inspection, actual canonical adaptation only where permitted. Checkpoints are recovery points, not perpetual handback requests. Keep one requirement-to-evidence register and explicit blockers.
5. R05 independent exact-candidate assurance, then R06 exact-candidate deployment qualification and explicit GO/NO-GO. Unqualified features stay disabled and open.

**Publication scope:** decision consolidation only. No new worker mentions/assignments, activation, source write, merge, privileged operation, or deployment. No fresh runtime tests or exhaustive source coverage audit performed for this register. Existing donor evidence is reported as such, not promoted to accepted integrated evidence.
