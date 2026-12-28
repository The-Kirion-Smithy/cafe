# FR-UX-01: Global Frontend Interaction Architecture Standard

**Status:** Active & Mandatory across all Cafe ERP frontend modules  
**Goal:** Software that café cashiers, baristas, managers, and owners can operate accurately without developer assistance, while preserving every financial, custody, security, and audit invariant.

---

## 1. Navigation Hierarchy & Canonical Registry (`web/src/routes.ts`)

1. **Five-tier clarity:**
   `Primary Module (Sidebar)` -> `Submodule Category (Tabs)` -> `Destination Workspace (Interactive Pills)` -> `Record / Table Row` -> `Contextual Action (Button / Drawer)`
2. **One canonical destination per task:** Avoid duplicating identical multi-field forms across Overview, Setup, and feature pages. Link cleanly when cross-referencing.
3. **Unmistakable clickability:**
   - Submodule tabs and destination pills use explicit button/pill framing, clear cursor pointer, hover background shifts, 3px `:focus-visible` outlines, and structural active markers (bottom border / filled pill — never color alone).
   - Multi-item destination rows wrap cleanly or scroll with clear bounds on tablet and mobile without clipping.
4. **Orientation:** Every route renders a live clickable Breadcrumb (`Group / Module / Active Submodule`), `<h1>` screen title, module badge, and concise task-oriented subtitle.

---

## 2. Interaction Hierarchy & Progressive Disclosure

1. **Workspace Focus:** Each screen performs **one primary job**. Separate active queues/decisions from configuration, history archives, and printer/system diagnostics.
2. **True Progressive Wizards (`web/src/ui/Wizard.tsx`):**
   - Sequential processes (e.g., **Open Shift Wizard**, **Close Shift Wizard**, **Add Menu Product**, **Guided Café Setup**) must render real step state (`currentStep`, completed prerequisites, disabled future steps until prerequisites pass or clear guidance), interactive `Back` / `Continue` navigation preserving entered inputs, focus movement to step headings, and safe resume from server state.
   - Never present a static numbered list in place of interactive step progression.
3. **Overlay Discipline (`web/src/ui/Dialog.tsx`):**
   - Use native top-layer `<dialog>`: `drawer-right` for bounded create/edit forms; `modal` (`blocking`) for critical financial/void confirmations, authoritative outcome summaries, and receipt previews.
4. **Action Safety:**
   - Sync custody and order versions before enabling mutating buttons (`!shift.current || !orders.current` guard).
   - Provide actionable inline recovery on uncertain network responses (`Recheck exact request`, never repeat cash/payment submission blindly) and preserve specific `409 Conflict` server guidance.

---

## 3. Plain-Language & Data Presentation Rules (`web/src/ui/Humanize.ts`)

1. **Prohibited in primary operator UI:** Raw 36-character UUIDs in dropdowns/tables, internal enum tokens (`ApprovedShortage`, `ManualClearing`, `PendingReview`, `HeldLiability`, `FullTurnover`, `RetainedFloat`), permission strings (`sales:electronic-confirm` as primary copy), camelCase property keys (`receivedCentavos`), stack traces, and raw JSON.
2. **Required formatting:**
   - Currency: Philippine Peso (`₱1,250.00`) using `tabular-nums` (`font-variant-numeric: tabular-nums`), allowing wrapping inside `<dl>` summary grids so adjacent values never collide.
   - References: Human order numbers (`#EB4837`), receipt refs (`RCP-000001`), shift close refs (`SC-000001`), named actors, named registers, and named accounts/codes.
   - Technical & audit identifiers: Placed inside explicit collapsed `<details>Technical & audit references</details>` blocks for authorized reviewers when needed.

---

## 4. Authoritative Financial Visualization & Receipts

1. **Charts (`web/src/ui/Charts.tsx`):**
   - Plotted values must come strictly from authoritative server responses using the active branch and date range filters.
   - Every chart must state its currency (`PHP`), scope, and reconciliation summary matching the companion statement/table, include text/legend labels (never color alone), and show explicit empty/withheld states when incomplete or zero-activity.
2. **Receipt Customization (`#/settings`):**
   - Configuration controls persist exclusively through verified server contracts (`erp/branch-policy` for branch-level non-fiscal policies such as `receipt_footer_note`, `erp/printer-config` for terminal paper width `58mm`/`80mm` & encoding).
   - Fields lacking a backend contract (custom raster logo upload, custom header/contact overrides, per-field hide toggles, separate shift summary template storage) are explicitly marked **Pending TA Backend Contract / Sample Preview Only** rather than stored silently in `localStorage`.

---

## 5. Module Coverage Index

- **Daily Service:** `POS` (`Sell & Tender`, `Ready for Handoff`, `Open & Parked`, `Sales History`, `Shift Wizard`, `Shift History & Print Queue`, `Expenses & Reversals`), `Kitchen Board` (`Station Queue`), `Delivery & Bookings` (`Daily deliveries`, `Delivery rates`, `Reservation calendar`, `Stock commitments`, `Booking deposits`, `Booking resources`)
- **Operations:** `Dashboard & Approvals` (`Business overview`, `Counter registers`, `Floor tables`, `Reservations`, `Shift counts`, `Order cancellations`, `Payment evidence`, `Drawer movements`, `Expense requests`, `Mixed reversals`, `Settlement batches`, `Historical refunds`, `Payment methods`, `Accounts & periods`, `Closed shifts`, `Stock & journal trace`, `Branch readiness`), `Menu & Products` (`Menu catalog`, `Price schedules`, `Discounts`, `Recipes`, `Recipe bindings`, `Modifiers`), `Inventory & Purchasing` (`Stock balances`, `Physical counts`, `Waste & transfers`, `Lots & expiry`, `Purchase orders`, `Multi-line batches`, `Direct buy & reorder`, `Bills & payables`, `Suppliers & customers`, `Disbursements`, `Receivables`, `Ingredients`, `Locations`, `Units`, `Stock activity`), `Financial Reports` (`Trial balance`, `Income statement`, `Financial position`, `General ledger`, `AP/AR aging`, `Ledger reconciliation`, `Margin summary`, `Historical sale costs`, `Branch records`)
- **Administration:** `Settings & Receipts` (`#/settings/receipts`, `#/settings/printers`, `#/settings/policies`, `#/settings/readiness`), `Terminals & Pairing` (`#/devices`), `Staff & Attendance` (`#/people`), `Internal Documents` (`#/documents`), `Users & Roles` (`#/admin`), `Guided Setup` (`#/setup`)
- **System:** `Sign in` (`#/login`), `System diagnostics` (`#/status`)
