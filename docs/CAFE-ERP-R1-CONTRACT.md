# CAFE-ERP-R1 — Engineer-authorized product contract

Authority: Engineer KIRCH decision return, 2026-11-30. Governing scope: issues #1–#40 and https://github.com/The-Kirion-Smithy/cafe/issues/1#issuecomment-7259978641. This contract supersedes conflicting earlier proposals. No production authorization. Installed Forge pin 0e8765de6e0e87ea9b4503714f08fa650e1a79c6.

## Approved decisions (28)
1. Hybrid — branch-local server with central owner visibility.
2. Allow individual disconnected terminals to transact offline.
3. One company per installation, multiple branches.
4. Native Windows, Android and web applications.
5. Configurable drawer custody per branch; individual custody default.
6. Blind closing count; supervisor approval for discrepancies.
7. Always pay before preparation.
8. Manager approval for every refund and void.
9. Named account with optional individual quick PIN unlock.
10. Moving weighted average inventory costing.
11. Insufficient stock blocks by default; configurable authorized override.
12. Reserve on confirmed order; consume at preparation start.
13. Configurable direct purchasing or PR → PO → RR → AP.
14. Ingredients, recipes, packaged goods, units, lots and expiry where enabled.
15. Full double-entry accounting with automatic operational postings.
16. Configurable accounting basis subject to professional validation.
17. Manual electronic payment evidence and reconciliation; provider integration later.
18. Customer credit optional per branch, with limits and approval.
19. Philippine non-VAT-only businesses.
20. Premium enterprise workspace with dedicated touch-first POS.
21. Company defaults + branch overrides + role permissions.
22. All planned modules independently configurable with safe dependencies.
23. Real-time branch, cashier, financial and inventory drilldown.
24. Thermal 58/80 mm and A4/PDF; configurable printers.
25. Jane and authorized Luci3n may cover separate worker sessions with disjoint leases.
26. New Luci3n authorized as architecture/platform writer within assigned lease.
27. Three active writers maximum; rotate fourth.
28. Deliver qualified candidate; disable and document unfinished features at five-hour deadline.

## Engineering interpretation (Maintainer decisions, not additional owner approvals)
- ASP.NET Core .NET 10, EF Core, PostgreSQL, React/TypeScript web; same-origin API, feature-oriented modular monolith. Proposed .NET MAUI native Windows/Android thin clients using the same API and a local SQLite durable transaction store where needed. Native platform build/install/runtime must be independently demonstrated; browser/PWA is not a native substitute. Keep unqualified clients disabled. No duplicate financial authority or UI-only permissions.
- Branch owns operational aggregates; central service receives authenticated, sequenced, idempotent committed events and reports per-branch freshness. Central views distinguish confirmed, pending and stale. Configuration is versioned with scoped authority and cached immutable policy snapshots.
- Offline terminal sales are a real required capability, not a UI cache. Use device registration, expiring scoped offline authorization, exclusive drawer/shift custody, durable local SQLite transaction + outbox, terminal-generated unique IDs and monotonic terminal sequence, immutable bill/policy/recipe snapshots, bounded stock reservation allocations and fiscal document number authority where legally permitted. Offline cash-only first; no offline electronic confirmation, manager refunds/voids, credit, unrestricted inventory override, configuration edits or cross-terminal handover until specifically qualified. Offline terminal must not sell shared stock beyond its allocated quantity. When no valid entitlement/stock/cash custody exists, refuse sale, visibly. Reconnect uses idempotent inbox and durable acknowledgement, explicit quarantine/conflict queue, no last-write-wins or silent deletion, no double posting. Offline authorization expiry limits stale access, cannot promise instant remote revocation during disconnect. Final shift reconciliation requires all terminal events accepted; local count can be recorded pending reconciliation. Paid offline order routes to local prep only if a qualified local kitchen connection/queue exists; otherwise clearly pending, never claim dispatched. Isolated terminal payment is locally recorded, not centrally confirmed. Offline policy, hardware and conflict proofs are release gates; disable offline capability until passed, keep #33 open if unmet.
- Pay-first means confirmed full payment before preparation. Customer credit/AR stays a separately controlled capability; do not treat an unpaid credit sale or deposit as confirmed payment or authorize prep without further policy defining how these coexist. Manual electronic evidence is not bank/provider settlement. Pending confirmations do not authorize prep. Reserve when order confirmed, consume once at prep start; cancel unprepared releases reservations; prepared waste/returns explicit movements; financial postings link exact source and costing snapshot. Moving weighted average updated on qualified receipt with precise decimal rounding policy; no retroactive cost rewrite. Negative stock override must carry approved costing rule and actor/reason; until qualified deny it.
- Drawer: named cashier/terminal/branch/shift, configurable shared custody with individual event attribution, no silent transfers. Blind actual count, discrepancy approval, immutable close and later reversal. Refund/void always manager-approved by another authorized actor; no cashier self-approval. Cash, cash-in/out, drops, paid-outs, collections and refunds are distinct. Noncash clearing separate. All balances reconcile to transaction ledger.
- Accounting: balanced immutable journal lines, source-linked unique posting, period lock, reversals; configurable basis may not be activated until accounting policy validated by CPA. Non-VAT only; no statutory invoice or fiscal mode claiming compliance without applicable BIR validation; internal control slips plainly identified. Customer credit gated by policy, no live gateway. No card PAN/CVV.
- IAM: branch membership + module enabled + explicit role/action grant + resource scope; default deny, secure cookies for web and appropriately scoped native session credentials, CSRF where applicable, device PIN unlock only against named identity; audit mutations, protect last owner, revoke on connected requests. Safe archive/CRUD, no destructive changes to posted financial history. Feature disable cannot hide unresolved obligations.
- Five-hour target is not release proof. Only qualified capabilities enabled. CI real PostgreSQL and browser, Windows/Android build and device evidence separate, printer proof separate. No production deployment or main promotion. No secrets or client data in public repo.

## Work allocation
W01 SALES and cash: Jane (335897759); W02 ERP: Jane (335897759) distinct session/branch; W03 EXPERIENCE web/native: Jane (335897759) distinct session/branch, preparation initially; W04 PLATFORM: Luci3n (359299805). Role-specific lease is an explicit project authorization; not use of another person's credentials. Nox (339503629) fresh independent reviewer, no source edits. Maintainer Kirch-Nairu (291564617), integration only as authorized, no self-approval. Old suspended Lucien excluded. Same-account writer sessions do not count as independent reviewers. Maximum three simultaneously active writers, rotate W03 when a writer returns/pauses; W03 can read/prepare test/design contracts before release. Each session authenticates its own account and verifies branch + lease before mutation. Owner retains release decision.

## Verification
Every packet returns base/head SHA, actual changed paths, issue/PR references, commands and tests PASS/FAIL/NOT RUN, blockers. Nox inspects fresh exact SHA, raw evidence and nonauthor identity. P0 quarantine; P1 rework. No claimed review or deployment without observed evidence.
