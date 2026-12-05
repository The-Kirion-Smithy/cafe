#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    // R05 synthetic full-business-day qualification across integrated CX-07 verticals:
    // Opening fixed/hybrid custody -> priced/discounted sales (Cash + ManualClearing GCash) -> kitchen prep & COGS ->
    // preauthorized recurring expense -> merchant settlement reconciliation -> blind count & full turnover close ->
    // shift-close thermal print queue -> historical clearing-first partial refund -> balanced GL oracle verification.
    [Fact]
    public async Task Full_business_day_integrated_cash_clearing_expense_settlement_close_and_refund_oracles()
    {
        await using var f = await Fixture.Create();
        var bankAcc = Id(); var feeAcc = Id(); var treasuryCash = Id();
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'bank-main',true,'asset')", ("id", bankAcc));
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'mdr-fee',true,'expense')", ("id", feeAcc));
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'treasury-cash',true,'asset')", ("id", treasuryCash));
        foreach (var act in new[] { "finance_read", "settle_document", "journal_read", "catalog_write" })
            await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@id,@actor,@b,'erp',@act)", ("id", Id()), ("actor", f.Manager), ("act", act));
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@id,@actor,@b,'erp','settle_document')", ("id", Id()), ("actor", f.Cashier));

        async Task<T> RunErp<T>(Guid session, string action, Func<PostgresErpTransactions, PlatformWork, CancellationToken, Task<T>> fn)
        {
            await using var db = new Cafe.Api.Persistence.CafeDbContext(new DbContextOptionsBuilder<Cafe.Api.Persistence.CafeDbContext>().UseNpgsql(f.ConnectionString).Options);
            var access = new BranchAccess(db);
            var scope = await access.RequireAsync(session, f.Branch, "erp", action, default) ?? throw new UnauthorizedAccessException();
            var svc = new PostgresErpTransactions();
            return await new PlatformTransactions(db, access).ExecuteAsync(scope, (w, ct) => fn(svc, w, ct), default);
        }

        // 1) Opening fixed-float policy + shift open with attested opening count (100.00 = 10000 centavos)
        var openPol = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishOpeningFloatPolicyAsync(a, new(openPol, Id().ToString("N")), new(openPol, openPol, f.Drawer, null, 10000, true, "Morning fixed float")), f.Manager);
        await f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(f.ShiftId, f.Drawer, f.Terminal, 10000, new(openPol, 10000, "Counted opening float 100.00"))));
        var day = await f.Scalar<DateOnly>("SELECT business_date FROM sales_shift WHERE branch_id=@b AND shift_id=@sh", ("sh", f.ShiftId));

        // 2) Configure GCash merchant settlement policy (T+0, 2% MDR, HALF_UP) + Expense category/allowances/preauth daily schedule
        var settlePol = Id();
        await RunErp(f.ManagerSessionId, "approve_finance", (svc, w, ct) => svc.SaveMerchantSettlementPolicyAsync(w, new(settlePol, settlePol, null, "GCASH", f.Clearing, bankAcc, feeAcc, 0, 200, 0, "HALF_UP", 0, true, "GCash 2%"), ct));
        var catId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryAsync(a, new(catId, Id().ToString("N")), new(catId, catId, "Ice")), f.Manager);
        foreach (var sc in new[] { "Daily", "Shift", "Transaction" })
        {
            var alRev = Id();
            await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseAllowanceAsync(a, new(alRev, Id().ToString("N")), new(alRev, alRev, catId, sc, null, 5000, true, "Ice cap")), f.Manager);
        }
        var schedRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDailyExpenseScheduleAsync(a, new(schedRev, Id().ToString("N")), new(schedRev, schedRev, catId, null, 2000, "Daily ice", true, "Preauth daily ice", true)), f.Manager);

        // 3) Sale 1 (mixed: 4000 GCash + 6000 Cash = 10000) -> confirm, pay, kitchen ack -> prepare (COGS) -> ready -> fulfill
        var sale1 = Id(); var gcashTender = Id(); var cashEx = Id();
        await f.Call("confirm", (s, a) => s.ConfirmAsync(a, Request(), new(f.At(1), sale1, f.Variant, f.Revision, 1)));
        await f.Call("evidence-submit", (s, a) => s.SubmitEvidenceAsync(a, Request(), new(f.At(1), sale1, 1, gcashTender, "GCASH", "GC-FULLDAY-01", 4000)));
        await f.Call("evidence-resolve", (s, a) => s.ResolveEvidenceAsync(a, Request(), new(sale1, 2, gcashTender, true, "Verified GCash SMS")), f.Manager);
        await f.Call("cash-intent", (s, a) => s.BeginCashAsync(a, Request(), new(f.At(1), sale1, 3, cashEx, 6000)));
        await f.Call("cash-complete", (s, a) => s.CompleteCashAsync(a, Request(), new(f.At(2), sale1, 3, cashEx)));
        var outbox1 = await f.Scalar<Guid>("SELECT outbox_id FROM sales_ticket WHERE branch_id=@b AND sale_id=@id", ("id", sale1));
        await f.Call("kitchen-ack", (s, a) => s.AcknowledgeAsync(a, Request(), new(sale1, 4, outbox1)), f.Kitchen);
        await f.Call("prepare", (s, a) => s.PrepareAsync(a, Request(), new(sale1, 5)), f.Kitchen);
        await f.Call("ready", (s, a) => s.ReadyAsync(a, Request(), new(sale1, 6)), f.Kitchen);
        await f.Call("fulfill", (s, a) => s.FulfillAsync(a, Request(), new(sale1, 7)));

        // 4) Execute preauthorized daily expense (-2000 from drawer: 10000 + 6000 - 2000 = 14000 expected cash)
        var expId = Id(); var preauthApp = Id();
        await f.Call("drawer-operation-complete", (s, a) => s.SubmitExpenseRequestAsync(a, new(expId, Id().ToString("N")), new(expId, expId, f.At(3), catId, 2000, "Daily ice", "ICE-FD-1", schedRev, null, preauthApp)));
        await f.Call("drawer-operation-intent", (s, a) => s.BeginDrawerOperationAsync(a, Request(), new(f.At(3), expId, "Expense", 2000, preauthApp, "Ice: Daily ice [ref: ICE-FD-1]")));
        await f.Call("drawer-operation-complete", (s, a) => s.CompleteDrawerOperationAsync(a, Request(), new(f.At(4), expId)));

        // 5) Merchant settlement for Sale 1's GCash 4000 -> expected fee 80, expected net 3920 -> independent approval posts balanced journal
        var batchId = Id();
        var cashierSession = await f.Scalar<Guid>("SELECT \"Id\" FROM sessions WHERE \"ActorId\"=@a", ("a", f.Cashier));
        await RunErp(cashierSession, "settle_document", (svc, w, ct) => svc.PrepareMerchantSettlementAsync(w, new(batchId, batchId, "GCASH", settlePol, "BPI-CR-FD-01", day, new[] { gcashTender }, 3920, 80, null), ct));
        var settleRes = await RunErp(f.ManagerSessionId, "approve_finance", (svc, w, ct) => svc.DecideMerchantSettlementAsync(w, new(Id(), batchId, true, false, "Verified bank deposit"), ct));
        Assert.NotNull(settleRes.JournalId);

        // 6) Full-turnover close: drop 14000 -> blind count 0 -> independent recipient ack -> close shift (seals shift + enqueues shift-close summary)
        var closePol = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishClosingDispositionPolicyAsync(a, new(closePol, Id().ToString("N")), new(closePol, closePol, f.Drawer, null, true, "Full turnover", "FullTurnover", 0)), f.Manager);
        var dropOp = Id(); var dropApp = Id();
        await f.ApproveDrawer(new(f.ShiftId, 5, dropOp, "Drop", 14000, dropApp, "End of day drop"));
        await f.Call("drawer-operation-intent", (s, a) => s.BeginDrawerOperationAsync(a, Request(), new(f.At(5), dropOp, "Drop", 14000, dropApp, "End of day drop")));
        await f.Call("drawer-operation-complete", (s, a) => s.CompleteDrawerOperationAsync(a, Request(), new(f.At(6), dropOp)));
        await f.Count(7, 0);
        var ackId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.AcknowledgeDropRecipientAsync(a, new(ackId, Id().ToString("N")), new(ackId, ackId, f.ShiftId, 8, dropOp, "Vault receipt 140.00")), f.Manager);
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(f.At(8), null, "Balanced full-day close")));

        // 7) Post-close historical clearing-first partial refund (5000 on 4000 GCash + 6000 Cash => 4000 GCash + 1000 Cash from TreasuryCash)
        var refId = Id();
        await RunErp(cashierSession, "settle_document", (svc, w, ct) => svc.RequestHistoricalRefundAsync(w, new(refId, refId, sale1, day, 5000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(gcashTender, "GCASH", "GC-REF-FD-1"), new RefundChannelEvidence(cashEx, "CASH", null) }, "Post-close customer refund"), ct));
        var refDec = await RunErp(f.ManagerSessionId, "approve_finance", (svc, w, ct) => svc.DecideHistoricalRefundAsync(w, new(Id(), refId, true, "Verified receipt"), ct));
        Assert.NotNull(refDec.JournalId);

        // 8) Persisted independent expected-state oracles:
        // - Shift is immutable Closed; shift-close summary persisted
        Assert.Equal("Closed", await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@sh", ("sh", f.ShiftId)));
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM sales_shift_close_summary WHERE branch_id=@b AND shift_id=@sh", ("sh", f.ShiftId)));
        // - Exact stock balance: started 10, consumed 1 -> 9 on hand
        Assert.Equal(9m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i", ("i", f.Stock.ItemId)));
        // - Exact balanced GL across ALL journals posted during the full business day (sum(debit) == sum(credit) > 0)
        var totalDebits = await f.Scalar<long>("SELECT sum(debit_centavos)::bigint FROM erp_journal_line WHERE branch_id=@b");
        var totalCredits = await f.Scalar<long>("SELECT sum(credit_centavos)::bigint FROM erp_journal_line WHERE branch_id=@b");
        Assert.Equal(totalDebits, totalCredits);
        Assert.True(totalDebits > 0);
        // - Bank account received exact net 3920; MDR fee account debited exact 80; Expense account debited exact 2000
        Assert.Equal(3920L, await f.Scalar<long>("SELECT sum(debit_centavos)::bigint FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", bankAcc)));
        Assert.Equal(80L, await f.Scalar<long>("SELECT sum(debit_centavos)::bigint FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", feeAcc)));
        Assert.Equal(2000L, await f.Scalar<long>("SELECT sum(debit_centavos)::bigint FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", f.Expense)));
    }
}
#endif
