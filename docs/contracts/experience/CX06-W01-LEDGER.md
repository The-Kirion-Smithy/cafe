# CX-06 / W01 Product Experience Ledger

Branch: `forge/cafe-r1-cx06-w01-product-experience`
Required parent: `e1344a62bf4d48f11e5c5a1c5f506811054a15f6`

## Scope and controls

W01 owns `web/src/**` and browser experience checks. W02 owns its native bridge adapter and dedicated native tests. This lane does not modify backend, native, or shared workflow source. Production and BETA remain on hold; this checkpoint is not a release or acceptance claim.

## Requirements and evidence

| Requirement | W01 evidence | State |
| --- | --- | --- |
| Break the qualification UI into product areas while preserving server commands and recovery ownership | `qualification.tsx` delegates to POS, kitchen, owner, fulfillment, devices, reports, and inventory feature modules; shared projection/context helpers remain in `qualification-shared.tsx`; request/replay wrapper stays in `qualification.tsx` | Implemented; qualification and operational TypeScript/Vite builds pass |
| Put the operator into a useful role workspace after sign-in | IAM effective permissions select owner, kitchen, POS, inventory, people, or documents landing; connected CX05 browser journey contains owner, manager, cashier, and kitchen landing assertions; connected run has not passed | Implemented; local owner/cashier role-entry journey passes |
| Keep current branch visible and switchable in the work area | Multi-branch sessions get an inline “Current branch” selector; a first branch choice routes to that branch's role workspace; route changes focus main | Implemented; local branch/focus journey passes |
| Communicate native print state truthfully | Print queue states that server queueing/reconciliation does not produce paper without a verified native bridge | Implemented; W02 adapter/payload contract unresolved |
| Preserve authorization, authoritative projections, and transactional recovery | Existing server-side grant checks and request builders are retained; client recovery browser suite covers exact replay, branch mismatch, physical-custody uncertainty, and cross-tab locking | 9 web unit tests and 16 operational client-recovery browser tests pass |
| Verify connected business flows and review screenshots | CX05 connected Playwright ran against a fresh synthetic PostgreSQL 17 host on loopback port 55435 and HTTPS 5443. It reached ERP receiving, where the API returned 409 because the disposable branch lacked test posting maps. A second attempt against a large preflight exhausted the intended 10-per-minute login limiter (owner login returned 429). No business-flow pass is claimed. Local role-entry Playwright captures owner desktop and cashier tablet screenshots; final visual inspection found the multi-branch selector styled and duplicated selector removed. The pre-existing CX04 container was left untouched. |

## W02 printing boundary

The web UI currently queues server jobs containing immutable server payload JSON and its SHA-256. The W02 bridge contract discussed in issue #1 needs to define native payload conversion/custody and preserve the server job identity and uncertain-outcome rules. The browser must not claim physical delivery or retry an uncertain native result until that contract is available. W01 made no changes to the reserved adapter path.

## Method and limitations

OperationForge mandate and frontend/accessibility skills were applied. The installed environment did not expose a Track Z skill/tool; no Track Z execution is claimed. This ledger records implementation and local browser evidence only; independent review, human UAT, complete connected CX05 regression, and acceptance remain outstanding.
