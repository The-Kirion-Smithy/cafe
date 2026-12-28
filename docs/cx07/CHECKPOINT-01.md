# CX07 first implementation checkpoint

Development only. This is an intermediate recovery checkpoint, not the consolidated handback or an acceptance claim.

## Changes

- R01/R02: original thermal queue now invokes the authenticated native bridge. Native rendering fetches the server job; UI payload bytes are unnecessary only when the dispatcher has its server verifier. Legacy unverified dispatch still requires bytes. The current native origin, session, branch, terminal, job checksum and durable duplicate/uncertainty checks remain in force.
- Pending original shift-close jobs with configured automatic printing are dispatched while the POS printer panel remains mounted. Native results use the existing durable workspace mutation/report path. Uncertain output requires physical verification; duplicate/native blocked jobs are not reported as successful output. Scope changes fence late callbacks. Browser users see queue-only capability.
- R04-D20: optional explicit supplier lead time and consumption window are immutable replenishment policy fields. Recommendations use persisted gross consumption, available stock after reservations/allocations, configured reorder/target and outstanding orders. Estimated demand rounds upward to six quantity places. Requests remain separately visible and are not treated as inbound stock. Existing independent purchase approval remains the commitment boundary. No automatically created purchase or financial effects.
- Migration `20261204001600_ReplenishmentLeadTime` adds two nullable columns and bounds; historical configurations retain old semantics. Down refuses to discard configured lead-time history. Existing immutable policy triggers remain unchanged. No grants or Platform paths changed.

## Observed developer evidence

- PASS: initial composed qualification API build (Host, Business, Cart, FinanceCustody, Recovery true), zero warnings/errors.
- PASS: PostgreSQL 17 synthetic Sales suite, 67/67, `cx07-sales.trx`.
- PASS: native printing tests, 15/15, `cx07-printing.trx`. Includes no-browser-payload server rendering and refusal without a verifier, foreign origin and missing job identity.
- PASS: web tests 16/16; ordinary and qualification TypeScript/Vite builds.
- PASS: focused PostgreSQL replenishment tests 2/2, `cx07-replenishment-repair.trx`. Persisted consumption, correct recommendation, replay without duplicate revision/commitment, invalid/missing window refusal and return to legacy policy semantics.
- PASS: Windows native Release build, zero warnings/errors.
- Original failures retained: web profile inference TS2345 (fixed with typed bridge parameters); replenishment null parameters bound as UUID by existing SQL helper (fixed with explicit integer sentinel-to-null conversion). Original failed TRX remains in local test results.
- Running at checkpoint preparation: full ERP regression, Android native build, client browser/profile checks. Not yet claimed passed.
- NOT RUN: actual hardware printing/install, signing, independent Nox/Jane acceptance, populated recovery, full connected business day for this candidate. No release or production activation.

## Continuation

Complete running checks, repair observed failures, verify connected journey prerequisites without changing production throttles or grants. Continue all remaining register entries; requirements are not exhausted. Preserve isolated donor worktrees and exact pinned history. Native customer/kitchen job creation and complete R03/R04 workflows still need implementation/qualification; HTML generation is not thermal output.
