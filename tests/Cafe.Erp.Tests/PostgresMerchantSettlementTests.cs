#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Merchant_settlement_policy_clearing_reconciliation_discrepancy_review_and_posting()
    {
        await using var f = await Fixture.Create();
        var clearing = Id(); var bank = Id(); var feeExpense = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'gcash-clearing',true,'asset')", ("id", clearing));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'bpi-bank',true,'asset')", ("id", bank));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'merchant-fee',true,'expense')", ("id", feeExpense));
        await MapFinance(f, "tender_clearing", clearing, f.TenderControl);

        // Rounding modes exact centavo checks
        Assert.Equal(251L, PostgresErpTransactions.ComputeSettlementFee(10020, 250, 0, "HALF_UP")); // 250.5 -> 251
        Assert.Equal(250L, PostgresErpTransactions.ComputeSettlementFee(10020, 250, 0, "FLOOR"));
        Assert.Equal(251L, PostgresErpTransactions.ComputeSettlementFee(10004, 250, 0, "CEILING")); // 250.1 -> 251
        Assert.Equal(301L, PostgresErpTransactions.ComputeSettlementFee(10020, 250, 50, "HALF_UP"));

        // Publish GCASH settlement policy: T+2, 2.00% (200 bps), fixed 0, HALF_UP, tolerance 10 centavos
        var pol1 = Id();
        var savePol = new SaveMerchantSettlementPolicy(pol1, pol1, null, "gcash", clearing, bank, feeExpense, 2, 200, 0, "HALF_UP", 10, true, "GCash T+2 2% MDR");
        await f.Tx("erp", (w, t) => f.Service.SaveMerchantSettlementPolicyAsync(w, savePol, t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.SaveMerchantSettlementPolicyAsync(w, savePol, t), "approve_finance", f.ManagerSession); // exact replay
        var stale = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.SaveMerchantSettlementPolicyAsync(w, savePol with { SourceId = stale, RevisionId = stale, ExpectedRevisionId = null }, t), "approve_finance", f.ManagerSession));
        var policies = await f.Tx("erp", (w, t) => f.Service.MerchantSettlementPoliciesAsync(w, t), "finance_read");
        Assert.Single(policies, x => x.RevisionId == pol1 && x.Channel == "GCASH" && x.SettlementDelayDays == 2 && x.FeeBasisPoints == 200);

        // Seed two confirmed GCASH clearing tenders + one reversed tender (must be excluded)
        var openDay = new DateOnly(2026, 11, 20);
        var depositDay = new DateOnly(2026, 11, 22);
        async Task<(Guid SaleId, Guid TenderId, Guid JournalId)> SeedClearingTender(long amount, string reference)
        {
            var sale = Id(); var tender = Id();
            await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,bill_snapshot,version) VALUES(@b,@sale,@sh,'Confirmed',jsonb_build_object('total',@amt),1)",
                ("sale", sale), ("sh", f.Shift), ("amt", amount));
            await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@tid,@sale,'ManualClearing','Confirmed',@amt,@amt,'GCASH',@ref,@mgr)",
                ("tid", tender), ("sale", sale), ("amt", amount), ("ref", reference), ("mgr", f.Manager));
            var post = await f.Tx("sales", (w, t) => f.Service.PostAsync(w, new PostTender(tender, sale, TenderPosting.ManualClearing, amount, openDay), t), "execute");
            return (sale, tender, post.JournalId!.Value);
        }

        var t1 = await SeedClearingTender(10000, "GCASH-REF-001"); // expected fee 200, net 9800
        var t2 = await SeedClearingTender(20000, "GCASH-REF-002"); // expected fee 400, net 19600
        var tRev = await SeedClearingTender(5000, "GCASH-REF-REV");
        await f.Run("INSERT INTO sales_reversal(branch_id,reversal_id,original_tender_id,amount_centavos,actor_id,approved_by,approval_id,reason) VALUES(@b,@rev,@tid,5000,@actor,@mgr,@app,'Refunded')",
            ("rev", Id()), ("tid", tRev.TenderId), ("actor", f.Actor), ("mgr", f.Manager), ("app", Id()));

        // Clearing queue sees t1 and t2 with expected dates/fees, excludes reversed tender; payment confirmation != settlement
        var queue = await f.Tx("erp", (w, t) => f.Service.UnsettledClearingTendersAsync(w, "GCASH", 50, 0, t), "finance_read");
        Assert.Equal(2, queue.Count);
        Assert.Contains(queue, x => x.TenderId == t1.TenderId && x.ExpectedFeeCentavos == 200 && x.ExpectedNetCentavos == 9800 && x.ExpectedSettlementDate == depositDay);
        Assert.Contains(queue, x => x.TenderId == t2.TenderId && x.ExpectedFeeCentavos == 400 && x.ExpectedNetCentavos == 19600);
        Assert.DoesNotContain(queue, x => x.TenderId == tRev.TenderId);

        // 1) Unexplained shortage (actualDeposit + actualFee != gross) enters DiscrepancyReview and CANNOT be posted/auto-written off
        var badBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.PrepareMerchantSettlementAsync(w, new(badBatch, badBatch, "GCASH", pol1, "STMT-SHORT-01", depositDay, new[] { t1.TenderId }, 9500, 200, "Bank deposited 300 less than expected"), t), "settle_document");
        var badRow = Assert.Single(await f.Tx("erp", (w, t) => f.Service.MerchantSettlementBatchesAsync(w, "DiscrepancyReview", 50, 0, t), "finance_read"));
        Assert.Equal(-300, badRow.VarianceCentavos);
        // Self-approval refused
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), badBatch, true, true, "Self approve"), t), "approve_finance"));
        // Even independent approver cannot post unexplained principal gap
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), badBatch, true, true, "Force post"), t), "approve_finance", f.ManagerSession));
        // Independent rejection releases t1 for clean reconciliation
        await f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), badBatch, false, false, "Investigate 300 shortage with provider"), t), "approve_finance", f.ManagerSession);
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='merchant_settlement'"));

        // 2) Exact matched batch for t1 -> PendingReview -> independent approval -> balanced 3-line journal
        var okBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.PrepareMerchantSettlementAsync(w, new(okBatch, okBatch, "GCASH", pol1, "STMT-OK-01", depositDay, new[] { t1.TenderId }, 9800, 200, null), t), "settle_document");
        var okDecisionSource = Id();
        var posted = await f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(okDecisionSource, okBatch, true, false, "Matched BPI credit memo"), t), "approve_finance", f.ManagerSession);
        Assert.NotNull(posted.JournalId);
        // Idempotent replay returns same journal
        var replay = await f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(okDecisionSource, okBatch, true, false, "Matched BPI credit memo"), t), "approve_finance", f.ManagerSession);
        Assert.Equal(posted.JournalId, replay.JournalId);
        // Verify exact GL lines: DR Bank 9800, DR Fee 200, CR Clearing 10000
        Assert.Equal(9800L, await f.Scalar<long>("SELECT debit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", posted.JournalId.Value), ("a", bank)));
        Assert.Equal(200L, await f.Scalar<long>("SELECT debit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", posted.JournalId.Value), ("a", feeExpense)));
        Assert.Equal(10000L, await f.Scalar<long>("SELECT credit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", posted.JournalId.Value), ("a", clearing)));
        // Double settlement refused
        var dupBatch = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.PrepareMerchantSettlementAsync(w, new(dupBatch, dupBatch, "GCASH", pol1, "STMT-DUP-01", depositDay, new[] { t1.TenderId }, 9800, 200, null), t), "settle_document"));

        // 3) Fee variance beyond tolerance (t2 gross 20000, expected fee 400, actual fee 450, actual deposit 19550 -> balanced clearing, variance -50 > tol 10)
        var feeVarBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.PrepareMerchantSettlementAsync(w, new(feeVarBatch, feeVarBatch, "GCASH", pol1, "STMT-FEEVAR-01", depositDay, new[] { t2.TenderId }, 19550, 450, "Provider promo rate ended, 2.25% applied"), t), "settle_document");
        // Without AllowFeeVariance -> refused
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), feeVarBatch, true, false, "Approve without fee override"), t), "approve_finance", f.ManagerSession));
        // With AllowFeeVariance -> posts exact actual deposit 19550 + actual fee 450 = 20000 clearing
        var feePosted = await f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), feeVarBatch, true, true, "Confirmed updated GCash fee schedule"), t), "approve_finance", f.ManagerSession);
        Assert.NotNull(feePosted.JournalId);
        // Clearing queue now empty; net clearing GL balance is zero for t1+t2 (only tRev remains unreversed in GL because test only inserted sales_reversal)
        var remainingQueue = await f.Tx("erp", (w, t) => f.Service.UnsettledClearingTendersAsync(w, "GCASH", 50, 0, t), "finance_read");
        Assert.Empty(remainingQueue);

        // 4) Locked period refusal
        var t3 = await SeedClearingTender(10000, "GCASH-REF-LOCKED");
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        var lockBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.PrepareMerchantSettlementAsync(w, new(lockBatch, lockBatch, "GCASH", pol1, "STMT-LOCK-01", depositDay, new[] { t3.TenderId }, 9800, 200, null), t), "settle_document");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.DecideMerchantSettlementAsync(w, new(Id(), lockBatch, true, false, "Locked period"), t), "approve_finance", f.ManagerSession));
    }
}
#endif
