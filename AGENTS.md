# Cafe ERP Repository Agent & Contributor Instructions

## Scope & Operational Boundaries
- Preserve backend transactional atomicity, balance conservation, PostgreSQL triggers, idempotency keys, custody fences, blind-count confidentiality, and dual-control approvals. Do not bypass authorization checks or alter financial/security rules during frontend changes.
- Preserve strict separation between synthetic qualification hosts (`CafeQualificationHost`) and operational hosts (`CafeOperational`).
- Do not fabricate saved settings, inferred totals, or optimistic financial successes. Only state verified server results after server confirmation.

## Permanent Frontend Interaction Architecture Standard — **FR-UX-01**
Every UI change, new screen, submodule, form, wizard, modal, table, chart, and error/confirmation message across all modules **must** adhere to [docs/FRONTEND-INTERACTION-ARCHITECTURE.md](docs/FRONTEND-INTERACTION-ARCHITECTURE.md):

1. **Canonical Route & Navigation Registry (`web/src/routes.ts`):**
   - Define every primary module, submodule category, destination hash, permission predicate, page title, and summary in `web/src/routes.ts`.
   - Maintain a strict hierarchy: **Primary Module -> Discoverable Submodule Tabs/Pills -> Single-Purpose Workspace -> Record -> Contextual Action**.
   - Never style interactive navigation links or tabs as passive subtitles. Every clickable navigation element must have unmistakable affordance, high-contrast `:hover`, `:focus-visible`, and `aria-current="page"` / `aria-selected="true"` indicators (never relying on color alone).

2. **Interaction Hierarchy & Real Progressive Wizards:**
   - Dedicated full pages for primary daily work; progressive multi-step wizards (`WizardStepTracker`, Next/Back/Safe Resume, prerequisite checks) for sequential operations (e.g., Shift Opening, Shift Closing, Guided Café Setup, Add Product); right-hand drawers (`Dialog variant="drawer-right"`) for bounded create/edit flows; simple inline actions for routine tasks.
   - Never use static numbered lists as fake wizards.

3. **Human-Centered Language (`web/src/ui/Humanize.ts`):**
   - Never expose raw UUIDs, internal schema/enum names (`ApprovedShortage`, `ManualClearing`, `sales:electronic-confirm`), revision tokens, stack traces, or raw JSON in business-user workflows, selectors, tables, charts, alerts, or receipts.
   - Keep authoritative human identifiers (`RCP-NNNNNN`, `SC-NNNNNN`, `#OrderShortCode`), meaningful GL account codes, and keep audit UUIDs inside an optional collapsed **Technical audit details** disclosure where needed for authorized auditors.

4. **Authoritative Charts & Receipt Fidelity:**
   - Every chart/diagram (`web/src/ui/Charts.tsx`) must derive exclusively from authoritative server data for the active branch/date filters, reconcile 1:1 with accompanying tables, include clear currency (`PHP` / `₱`) and unit labels, accessible legends/descriptions, and truthful empty states.
   - Customer and shift receipts must preserve immutable historical records, authoritative numbering (`RCP-NNNNNN`, `SC-NNNNNN`), and mandatory **NON-FISCAL / INTERNAL OPERATIONAL RECEIPT** notices. Only advertise saved configuration that is backed by a persisted server contract.

5. **Accessibility & Verification Floor:**
   - Follow WCAG 2.2 AA: native `<button>`, `<a href>`, `<dialog>` (`showModal()`), `>= 44px` (48px on touch POS) hit targets, keyboard navigation, high contrast (`>= 4.5:1`), `tabular-nums`, and container/viewport responsiveness without horizontal overflow or overlapping numbers.
   - Verify actual DOM activation (checkboxes, wizards, tabs, charts, config save/reload) alongside `tsc --noEmit`, unit tests, and operational builds.
