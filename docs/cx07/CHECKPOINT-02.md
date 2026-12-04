# CX07 expense allowance checkpoint

Candidate remains development only. R04-D03/D05 progress, not full R04 closure.

`20261204001700_ExpenseAllowance` adds immutable branch/category Daily and Shift policy revisions with optimistic predecessor identity. Both must be configured and enabled before an expense request. Existing branch transaction serialization protects the sum of nonrejected and nonwithdrawn requests across same-day shifts. Allowances authorize requests; they do not fund drawers or post expenses. Existing independent approval and exact intent/completion still handle physical cash and one journal. Policy reads and writes use existing Sales grants and qualification routes; no Platform edit or new grants.

PASS: qualification API build, zero warnings/errors; focused real PostgreSQL Sales expense tests 2/2, including existing one-posting path, replay, no money on approval, cap refusal, and returned capacity after rejection. Original failed `cx07-expense-allowance.trx` and permission-fixture failure `cx07-expense-allowance-repair.trx` retained locally; final `cx07-expense-allowance-final.trx`. Ordinary and qualification web builds pass. Physical/connected UI and concurrent multi-cashier tests remain NOT RUN.

Next: recurring day schedule, opening/closing cash custody, merchant settlement, refund/recovery, pricing and procurement controls. R03 I01 restrictions and A01 hold remain unchanged. No beta or production activation.
