#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Historical_clearing_first_mixed_refund_and_condition_based_return_recovery()
    {
        await using var f = await Fixture.Create();
        var clearing = Id(); var treasuryCash = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'gcash-clr',true,'asset')", ("id", clearing));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'treasury-cash',true,'asset')", ("id", treasuryCash));
        await MapFinance(f, "tender_clearing", clearing, f.TenderControl);

        // Pure domain clearing-first exact example: 600 Cash + 400 GCash, refund 500 = 400 GCash + 100 Cash
        var tCashId = Id(); var tGcashId = Id();
        var plan = PostgresErpTransactions.ComputeClearingFirstAllocation(new[]
        {
            new TenderCapacity(tCashId, Id(), "Cash", "CASH", 60000),
            new TenderCapacity(tGcashId, Id(), "ManualClearing", "GCASH", 40000)
        }, 50000);
        Assert.Equal(2, plan.Count);
        Assert.Equal(tGcashId, plan[0].TenderId); Assert.Equal(40000, plan[0].AllocatedCentavos);
        Assert.Equal(tCashId, plan[1].TenderId); Assert.Equal(10000, plan[1].AllocatedCentavos);

        // Seed inventory & receive 10 units @ 10000 centavos (1000/unit) for packaged item + recipe ingredient item
        var pkgItem = f.Key.ItemId; var beanItem = Id();
        var loc = f.Key.LocationId;
        await f.Run("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@loc,@item,0,0,0,0,0)", ("loc", loc), ("item", beanItem));
        await f.Tx("erp", (w, t) => f.Service.ReceiveAsync(w, new(Id(), f.Key, 10m, 10000, 0, Day), t), "execute");
        await f.Tx("erp", (w, t) => f.Service.ReceiveAsync(w, new(Id(), new(loc, beanItem), 100m, 5000, 0, Day), t), "execute");

        // Close original shift (historical immutable shift!) with a Fulfilled mixed-tender sale (60000 Cash + 40000 GCash)
        var saleId = Id(); var recipeVer = Id();
        var billJson = $$"""{"total":100000,"lines":[{"variantId":"{{Id()}}","quantity":2,"recipeVersionId":null,"components":[{"locationId":"{{loc}}","itemId":"{{pkgItem}}","quantity":2}]},{"variantId":"{{Id()}}","quantity":1,"recipeVersionId":"{{recipeVer}}","components":[{"locationId":"{{loc}}","itemId":"{{beanItem}}","quantity":20}]}]}""";
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,bill_snapshot,version) VALUES(@b,@sale,@sh,'Fulfilled',@bill::jsonb,4)",
            ("sale", saleId), ("sh", f.Shift), ("bill", billJson));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos) VALUES(@b,@tid,@sale,'Cash','Confirmed',60000,60000)",
            ("tid", tCashId), ("sale", saleId));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@tid,@sale,'ManualClearing','Confirmed',40000,40000,'GCASH','GC-ORIG-1',@mgr)",
            ("tid", tGcashId), ("sale", saleId), ("mgr", f.Manager));
        await f.Tx("sales", (w, t) => f.Service.PostAsync(w, new PostTender(tCashId, saleId, TenderPosting.Cash, 60000, Day), t), "execute");
        await f.Tx("sales", (w, t) => f.Service.PostAsync(w, new PostTender(tGcashId, saleId, TenderPosting.ManualClearing, 40000, Day), t), "execute");

        // Reserve & consume stock for the sale
        await f.Tx("sales", (w, t) => f.Service.ReserveAsync(w, new(Id(), saleId, Id(), new[] { new StockDemand(f.Key, 2m, 1), new StockDemand(new(loc, beanItem), 20m, 1) }), t), "execute");
        var consumeRes = await f.Tx("sales", (w, t) => f.Service.ConsumeAsync(w, new FinishReservation(Id(), saleId, Day), t), "execute");
        var pkgConsumeMov = consumeRes.Effects.Single(e => e.Key.ItemId == pkgItem).MovementId;
        var beanConsumeMov = consumeRes.Effects.Single(e => e.Key.ItemId == beanItem).MovementId;

        // Seal original shift as Closed (original history immutable)
        await f.Run("UPDATE sales_shift SET state='Closed',version=5 WHERE branch_id=@b AND shift_id=@sh", ("sh", f.Shift));

        // 1) Cross-channel substitution refused (claiming MAYA for GCash tender)
        var badRef = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(badRef, badRef, saleId, Day, 50000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tGcashId, "MAYA", "MAYA-REV-1"), new RefundChannelEvidence(tCashId, "CASH", null) }, "Wrong channel"), t), "settle_document"));

        // 2) Valid historical partial mixed refund: 50000 -> 40000 GCASH + 10000 CASH (from TreasuryCash)
        var ref1 = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(ref1, ref1, saleId, Day, 50000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tGcashId, "GCASH", "GC-REV-001"), new RefundChannelEvidence(tCashId, "CASH", null) }, "Partial historical refund"), t), "settle_document");
        // Self-approval refused
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Tx("erp", (w, t) => f.Service.DecideHistoricalRefundAsync(w, new(Id(), ref1, true, "Self approve"), t), "approve_finance"));
        // Independent approval executes balanced journal without mutating closed shift
        var dec1 = await f.Tx("erp", (w, t) => f.Service.DecideHistoricalRefundAsync(w, new(Id(), ref1, true, "Approved historical partial refund"), t), "approve_finance", f.ManagerSession);
        Assert.NotNull(dec1.JournalId);
        Assert.Equal(40000L, await f.Scalar<long>("SELECT credit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", dec1.JournalId.Value), ("a", clearing)));
        Assert.Equal(10000L, await f.Scalar<long>("SELECT credit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", dec1.JournalId.Value), ("a", treasuryCash)));
        Assert.Equal("Closed", await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@sh", ("sh", f.Shift)));

        // 3) Second partial refund 20000 -> GCash exhausted, allocates 20000 Cash only
        var ref2 = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(ref2, ref2, saleId, Day, 20000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tCashId, "CASH", null) }, "Second partial refund"), t), "settle_document");
        await f.Tx("erp", (w, t) => f.Service.DecideHistoricalRefundAsync(w, new(Id(), ref2, true, "Approved"), t), "approve_finance", f.ManagerSession);

        // 4) Third refund exceeding remaining 30000 Cash refused
        var ref3 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(ref3, ref3, saleId, Day, 35000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tCashId, "CASH", null) }, "Over-refund"), t), "settle_document"));

        // 5) Condition-based physical return recovery (R04-D14):
        async Task<ErpResult> ApproveAndRecover(RecordReturnRecovery cmd)
        {
            await f.Tx("erp", (w, t) => f.Service.ApproveReturnRecoveryAsync(w, new(Id(), f.Actor, cmd), t), "approve_finance", f.ManagerSession);
            return await f.Tx("erp", (w, t) => f.Service.RecordReturnRecoveryAsync(w, cmd, t), "stock_manage");
        }
        // Recipe product beans CANNOT be restored as Resellable!
        var badRec = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApproveAndRecover(new(badRec, badRec, Id(), saleId, beanConsumeMov, 3, "Resellable", 20m, Day, "Try recover beans")));
        // Recipe product classified as Wasted -> succeeds with ZERO stock restored and ZERO journal
        var wasteRec = Id();
        var wasteRes = await ApproveAndRecover(new(wasteRec, wasteRec, Id(), saleId, beanConsumeMov, 3, "Wasted", 20m, Day, "Brewed drink discarded"));
        Assert.Empty(wasteRes.Effects); Assert.Null(wasteRes.JournalId);
        Assert.Equal(80m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i", ("i", beanItem)));

        // Packaged item: 1 unit Resellable restores 1 unit @ historical 1000 centavos + balanced stock_return journal
        var resellRec = Id();
        var resellRes = await ApproveAndRecover(new(resellRec, resellRec, Id(), saleId, pkgConsumeMov, 3, "Resellable", 1m, Day, "Unopened sealed bottle"));
        Assert.Single(resellRes.Effects); Assert.NotNull(resellRes.JournalId); Assert.Equal(1000L, resellRes.CostCentavos);
        Assert.Equal(9m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i", ("i", pkgItem)));
        Assert.Equal(9000L, await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i", ("i", pkgItem)));

        // Packaged item: remaining 1 unit Damaged -> ZERO stock restored, ZERO journal
        var dmgRec = Id();
        var dmgRes = await ApproveAndRecover(new(dmgRec, dmgRec, Id(), saleId, pkgConsumeMov, 4, "Damaged", 1m, Day, "Crushed seal"));
        Assert.Empty(dmgRes.Effects); Assert.Null(dmgRes.JournalId);
        Assert.Equal(9m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i", ("i", pkgItem)));

        // Over-recovery beyond original consumed 2 units refused
        var overRec = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApproveAndRecover(new(overRec, overRec, Id(), saleId, pkgConsumeMov, 4, "NotReturned", 1m, Day, "Over")));

        var recoveries = await f.Tx("erp", (w, t) => f.Service.ReturnRecoveriesAsync(w, saleId, 50, 0, t), "stock_read");
        Assert.Equal(3, recoveries.Count);
    }

    [Fact]
    public async Task HistoricalRefundCandidates_lists_refundable_sales_with_clearing_first_remaining_amounts()
    {
        await using var f = await Fixture.Create();
        var clearing = Id(); var treasuryCash = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'gcash-clr',true,'asset')", ("id", clearing));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'treasury-cash',true,'asset')", ("id", treasuryCash));
        await MapFinance(f, "tender_clearing", clearing, f.TenderControl);

        var eligibleSale = Id(); var voidedSale = Id();
        var tCash = Id(); var tGcash = Id(); var tVoidCash = Id();
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,bill_snapshot,version) VALUES(@b,@s,@sh,'Fulfilled','{\"total\":100000}'::jsonb,1)", ("s", eligibleSale), ("sh", f.Shift));
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,bill_snapshot,version) VALUES(@b,@s,@sh,'Voided','{\"total\":25000}'::jsonb,1)", ("s", voidedSale), ("sh", f.Shift));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos) VALUES(@b,@t,@s,'Cash','Confirmed',60000,60000)", ("t", tCash), ("s", eligibleSale));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@t,@s,'ManualClearing','Confirmed',40000,40000,'GCASH','GC-1',@mgr)", ("t", tGcash), ("s", eligibleSale), ("mgr", f.Manager));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos) VALUES(@b,@t,@s,'Cash','Confirmed',25000,25000)", ("t", tVoidCash), ("s", voidedSale));
        await f.Tx("sales", (w, t) => f.Service.PostAsync(w, new PostTender(tCash, eligibleSale, TenderPosting.Cash, 60000, Day), t), "execute");
        await f.Tx("sales", (w, t) => f.Service.PostAsync(w, new PostTender(tGcash, eligibleSale, TenderPosting.ManualClearing, 40000, Day), t), "execute");
        await f.Run("UPDATE sales_shift SET state='Closed',version=5 WHERE branch_id=@b AND shift_id=@sh", ("sh", f.Shift));

        // 1) Initial candidates include only the Fulfilled sale, with clearing tender first
        var initial = await f.Tx("erp", (w, t) => f.Service.HistoricalRefundCandidatesAsync(w, 50, 0, t), "finance_read");
        var row1 = Assert.Single(initial);
        Assert.Equal(eligibleSale, row1.SaleId);
        Assert.Equal(100000L, row1.TotalCentavos);
        Assert.Equal(100000L, row1.RefundableCentavos);
        Assert.Equal(2, row1.Tenders.Count);
        Assert.Equal(tGcash, row1.Tenders[0].TenderId);
        Assert.Equal("GCASH", row1.Tenders[0].Channel);
        Assert.Equal(40000L, row1.Tenders[0].RemainingCentavos);
        Assert.Equal(tCash, row1.Tenders[1].TenderId);
        Assert.Equal("CASH", row1.Tenders[1].Channel);
        Assert.Equal(60000L, row1.Tenders[1].RemainingCentavos);

        // 2) After a 50000 historical refund (40000 GCash exhausted + 10000 Cash), only Cash remains with 50000
        var ref1 = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(ref1, ref1, eligibleSale, Day, 50000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tGcash, "GCASH", "GC-REV-1"), new RefundChannelEvidence(tCash, "CASH", null) }, "Partial"), t), "settle_document");
        await f.Tx("erp", (w, t) => f.Service.DecideHistoricalRefundAsync(w, new(Id(), ref1, true, "Approve"), t), "approve_finance", f.ManagerSession);

        var afterPartial = await f.Tx("erp", (w, t) => f.Service.HistoricalRefundCandidatesAsync(w, 50, 0, t), "finance_read");
        var row2 = Assert.Single(afterPartial);
        Assert.Equal(100000L, row2.TotalCentavos);
        Assert.Equal(50000L, row2.RefundableCentavos);
        var remTender = Assert.Single(row2.Tenders);
        Assert.Equal(tCash, remTender.TenderId);
        Assert.Equal(50000L, remTender.RemainingCentavos);

        // 3) After exhausting remaining 50000, the sale drops out of refundable candidates
        var ref2 = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestHistoricalRefundAsync(w, new(ref2, ref2, eligibleSale, Day, 50000, "TreasuryCash", treasuryCash, null,
            new[] { new RefundChannelEvidence(tCash, "CASH", null) }, "Full remaining"), t), "settle_document");
        await f.Tx("erp", (w, t) => f.Service.DecideHistoricalRefundAsync(w, new(Id(), ref2, true, "Approve"), t), "approve_finance", f.ManagerSession);

        var afterFull = await f.Tx("erp", (w, t) => f.Service.HistoricalRefundCandidatesAsync(w, 50, 0, t), "finance_read");
        Assert.Empty(afterFull);
    }
}
#endif
