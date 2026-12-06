# FR-UX-02 Implementation & Verification Checklist

## 1. Navigation & Cognitive Load
- [ ] Every module, submodule destination, title, summary, and permission gate is registered cleanly in `web/src/routes.ts`.
- [ ] Common operator destinations are discoverable within 5 seconds; frequent tasks require 1-2 clicks without hunting.
- [ ] Submodule tabs use `Subnav` / `WorkspaceTabs` with clear pill contrast, arrow-key navigation, `aria-current="page"` / `aria-selected="true"`, and non-color-only active indicators.
- [ ] Role landing route (`landingRoute` in `app.tsx`) takes each operator straight to their primary job (`pos`, `kitchen`, `owner`, `erp`, `admin`, `fulfillment`).
- [ ] No duplicate policy/configuration forms across modules; secondary routes link directly to the canonical destination (`#/settings/*`).

## 2. Role Workspaces & Workflows
- [ ] **Cashier (`pos.tsx`)**: Touch catalog + single-customer checkout; split/electronic tender inputs allow manual clearing without reset; verification card meets 48px target; Open & Close shift run through progressive `Wizard.tsx` steps; blind cash count hides expected drawer cash until final close; historical shift receipts/print queue live separately on `Shift Receipts & Queue`.
- [ ] **Owner (`owner.tsx`)**: Business overview filters cleanly (`7d`, `30d`, `All`), renders authoritative closed-shift charts with truthful empty state, highlights non-zero queues in **Action required · Manager inbox**, and isolates audit UUIDs under collapsed `<details>`.
- [ ] **Settings (`settings.tsx`)**: Persisted `receipt_footer_note` and per-terminal `58mm`/`80mm` width with live sample preview and honest preview-only marking for unpersisted branding ideas.
- [ ] **Reports (`reports.tsx`)**: All charts match tables 1:1, label `PHP` / `₱`, withhold charts when evidence/classification is incomplete, and split raw audit keys into collapsed disclosures.
- [ ] **Inventory / Menu / Kitchen / Fulfillment / Devices / People / Admin**: Friendly business statuses (`Humanize.ts`), readable short codes (`shortCode`), zero unguarded `window.confirm` where `ConfirmMutationDialog` applies, clear disabled reasons, and helpful empty states.

## 3. Accessibility & Regression Verification
- [ ] Keyboard navigation (`Tab`, `Shift+Tab`, `ArrowLeft`/`Right`/`Home`/`End`, `Escape` on drawers/modals).
- [ ] Checkboxes and radios derive accessible names from enclosing `<label>` matching visible text (WCAG 2.5.3 Label in Name).
- [ ] `tsc --noEmit`, `npm test`, `npm run build`, `npm run build:operational`, and `--inspect-contract` pass cleanly.
- [ ] Targeted Playwright smoke verification tests real DOM state across `1366x860` desktop and `390x844` mobile without weakening semantic locators or assertions.
- [ ] `git diff` confirms zero unauthorized changes to backend, DB, migrations, or contracts.
