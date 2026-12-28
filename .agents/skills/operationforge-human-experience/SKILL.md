---
name: operationforge-human-experience
description: "Human-centered presentation architecture for Cafe ERP (FR-UX-01 and FR-UX-02). Use when designing, consolidating, reviewing, or testing any React workspace, navigation flow, wizard, drawer, chart, receipt, or accessibility improvement across Cafe ERP web modules."
---

# OperationForge Human Experience Standard

Governing methodology for simplifying Cafe ERP's user-facing experience without altering backend contracts, permissions, financial accuracy, or security custody fences.

## Core Design Principles

1. **Simpler Than the ERP**: Orient screens around human jobs (Cashier, Barista, Inventory/Buyer, Manager, Owner, Accountant, Administrator) rather than API endpoints or database entities.
2. **Strict Hierarchy**: Keep one dominant purpose per workspace:
   `Primary Module -> Discoverable Submodule Tabs -> Single-Purpose Workspace -> Record -> Contextual Action`.
   Never style interactive links or navigation tabs as passive subtitles.
3. **Progressive Complexity**:
   - **Full pages** for primary daily work (POS Sell & Tender, Kitchen Board, Deliveries).
   - **Stepped wizards (`Wizard.tsx`)** for sequential multi-step workflows (Open Shift, Close Shift, Guided Setup, Add Product). Never use static bulleted lists as fake wizards.
   - **Right-hand drawers (`Dialog variant="drawer-right"`)** for bounded create/edit forms.
   - **Accessible confirm dialogs (`TransactionOutcome` `confirmTitle`)** instead of blocking browser `window.confirm` alerts on consequential actions.
   - **Collapsed disclosures (`<details className="audit-disclosure">`)** for auditor UUIDs, journal traces, and technical diagnostics.
4. **Zero Developer Jargon (`Humanize.ts`)**: Never expose raw UUIDs, internal enums (`ApprovedShortage`, `ManualClearing`, `PendingReview`, `Voided`), permission keys, or raw JSON in business tables, selectors, alerts, charts, or receipts. Keep short business references (`RCP-NNNNNN`, `SC-NNNNNN`, `#XXXXXX`).
5. **Authoritative Charts & Receipts (`Charts.tsx`, `ReceiptPreviewModal.tsx`, `PrintControls.tsx`)**:
   - Charts render exclusively from server-confirmed data matching active filters, reconcile 1:1 with accompanying tables, label `PHP` / `₱` units explicitly, show truthful empty states, and withhold plots when server evidence is incomplete.
   - Receipts preserve immutable historical numbers, mandatory **INTERNAL NON-FISCAL ACKNOWLEDGMENT** notices, and only save backed server contracts (`receipt_footer_note`, `paperWidthMm`). Any unbacked branding control stays visibly marked preview-only.
6. **Accessible & Mobile-Ready Floor (WCAG 2.2 AA)**:
   - Native `<button>`, `<a href>`, and modal `<dialog>` elements; `>= 44px` hit targets (`>= 48px` on touch POS); `>= 4.5:1` contrast; `tabular-nums`; zero horizontal page overflow or value overlaps across desktop (`1366x860`) and mobile (`390x844`).
   - Every disabled critical action displays why it is blocked and how to unblock it.

## Hard Operational Boundaries

- **Presentation layer only**: Never alter backend `.cs` endpoints, request/response schemas, permission predicates, Postgres triggers, idempotency keys, custody checks, or blind-count confidentiality.
- **No synthetic data or local fake persistence**: Never use `localStorage` as faux shared server config and never invent placeholder metrics for empty charts.
- **Preserve visual identity**: Keep the self-hosted `Plus Jakarta Sans` + `JetBrains Mono` typography and warm-stone + deep-forest-green design system.

## References (Load Only When Needed)

- Full reusable implementation & Playwright verification checklist: [references/ux-checklist.md](references/ux-checklist.md)
- Canonical upstream skill provenance, revisions, licenses & local equivalents: [references/skill-provenance.md](references/skill-provenance.md)
