# CX-04 development dependency manifest

## Purchasing units
Migration20261204000100_PurchasingUnits under ERP module, compiled only with CafeQualificationBusiness. Adds erp_purchasing_unit, erp_purchasing_unit_retirement, erp_purchasing_unit_use; immutable update/delete/truncate refusal; branch/item/supplier composite FKs. Down acquires exclusive locks and refuses any persisted revision, preventing historical data destruction.
Existing catalog/stock/Sales tables and migrations unmodified. No grants issued. New qualification-only ERP endpoints: GET purchasing-units(stock_read), GET purchasing-unit-history(procurement_read), POST purchasing-unit and retire-purchasing-unit(stock_setup). Existing PR/RR optional purchasingUnitRevisionId is omitted when null; non-null fails closed outside qualification. Existing required permissions, receipt/audit/outbox transactions and independent purchasing approval unchanged. Any restricted nonowner runtime deployment requires legitimate new-table privilege disposition and separate activation; no equivalent denied binding INSERT operation is performed.

Historical sale costs: qualification-only existing ERP route group; stock_read plus sales/report.read, no permission additions, no new tables. Scope by branch/sale shift inclusive business date, not journal posting date; cost lines expose their actual nullable journal business date separately.

Trial-balance CSV: qualification-only GET trial-balance.csv, existing journal_read, no-store attachment; same complete server report, no additional permissions/schema.

Booking stock: Sales-owned qualification-only migration20261204000200 adds immutable commitment/release facts. Development coordinator routes under existing ERP workspace: booking-stock GET uses sales/booking.read; POST uses sales/booking-reserve plus menu.read; release-booking-stock uses sales/booking-revise. Existing booking-cancel releases stock in same transaction. No restricted grant or catalog-binding writes.

Supplier disbursement: qualification-only migration20261204000300 request/decision/record immutable tables. Routes disbursements(finance_read), disbursement-request and disbursement-record(settle_document), disbursement-decision(approve_finance). No new grants. Existing mapped funding, periods, immutable allocations/journals are authoritative. Reversal remains unavailable; payment evidence is explicit manual declaration, not provider verification.
