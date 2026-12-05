#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Assisted_arap_oldest_first_manual_advances_and_reconciliation()
    {
        await using var f = await Fixture.Create(); await f.SeedParties();
        await MapFinance(f, "ar_invoice", f.Receivable, f.TenderControl);
        var custAdvAcc = Id(); var suppAdvAcc = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'cust-adv',true,'liability')", ("id", custAdvAcc));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'supp-adv',true,'asset')", ("id", suppAdvAcc));
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,500000,0,'POL-D24',@a,now())", ("a", f.Manager));

        // Originate two AR invoices for same customer on different dates: older doc1 (10000), newer doc2 (15000)
        var doc1 = Id(); var doc2 = Id();
        var ar1 = new OriginateReceivable(Id(), doc1, f.Customer, "AR-001", 10000, 0, Id(), "First catering bill", new(2026, 11, 1));
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar1), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar1), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar1, t), "ar_originate");

        var ar2 = new OriginateReceivable(Id(), doc2, f.Customer, "AR-002", 15000, 0, Id(), "Second catering bill", new(2026, 11, 5));
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar2), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar2), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar2, t), "ar_originate");

        // R04-D24: Suggestion allocates oldest first (10000 to doc1, 15000 to doc2, 5000 unapplied advance)
        var suggestion = await f.Tx("erp", (w, t) => f.Service.SuggestOldestFirstAllocationAsync(w, f.Customer, "AR", 30000, t), "finance_read");
        Assert.Equal(2, suggestion.Lines.Count);
        Assert.Equal(doc1, suggestion.Lines[0].DocumentId);
        Assert.Equal(10000, suggestion.Lines[0].SuggestedAmountCentavos);
        Assert.Equal(doc2, suggestion.Lines[1].DocumentId);
        Assert.Equal(15000, suggestion.Lines[1].SuggestedAmountCentavos);
        Assert.Equal(5000, suggestion.UnappliedExcessCentavos);

        // Assisted allocation in OldestFirst mode settles both invoices and records 5000 as unapplied customer advance
        var advId = Id();
        await f.Tx("erp", (w, t) => f.Service.AllocateAssistedAsync(w, new(Id(), f.Customer, "AR", "OldestFirst", 30000, new(2026, 11, 10), "OR-300", "Full payment plus advance", null, advId, f.Cash, custAdvAcc), t), "settle_document");
        Assert.Equal(0L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", doc1)));
        Assert.Equal(0L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", doc2)));
        var advRows = await f.Tx("erp", (w, t) => f.Service.PartyAdvancesAsync(w, f.Customer, "AR", 10, 0, t), "finance_read");
        var adv = Assert.Single(advRows);
        Assert.Equal(5000, adv.RemainingCentavos);

        // Subsequent AR invoice doc3 (12000): apply 5000 customer advance, then manual partial settlement of 4000
        var doc3 = Id();
        var ar3 = new OriginateReceivable(Id(), doc3, f.Customer, "AR-003", 12000, 0, Id(), "Third catering bill", new(2026, 11, 12));
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar3), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar3), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar3, t), "ar_originate");

        await f.Tx("erp", (w, t) => f.Service.ApplyAdvanceToDocumentAsync(w, new(Id(), Id(), advId, 0, doc3, 0, 5000, new(2026, 11, 12)), t), "settle_document");
        Assert.Equal(0L, await f.Scalar<long>("SELECT remaining_centavos FROM erp_party_advance WHERE branch_id=@b AND advance_id=@id", ("id", advId)));
        Assert.Equal(7000L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", doc3)));

        // Manual partial allocation of 4000 leaves 3000 outstanding
        await f.Tx("erp", (w, t) => f.Service.AllocateAssistedAsync(w, new(Id(), f.Customer, "AR", "Manual", 4000, new(2026, 11, 13), "OR-301", "Manual partial collection",
            new[] { new ManualAllocationLine(Id(), doc3, 4000, 1) }), t), "settle_document");
        Assert.Equal(3000L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", doc3)));
    }

    [Fact]
    public async Task Customer_credit_terms_overdue_block_independent_exception_supplier_terms_and_balance_adjustments()
    {
        await using var f = await Fixture.Create(); await f.SeedParties();
        await MapFinance(f, "ar_invoice", f.Receivable, f.TenderControl);
        var badDebtAcc = Id(); var creditNoteAcc = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'bad-debt',true,'expense')", ("id", badDebtAcc));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'supp-cn',true,'expense')", ("id", creditNoteAcc));
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,500000,0,'POL-D25',@a,now())", ("a", f.Manager));

        // R04-D25: Customer-specific credit limit (20000), 7-day payment terms, 2-day grace, block on overdue
        var cTermsId = Id();
        await f.Tx("erp", (w, t) => f.Service.PublishPartyCreditTermsAsync(w, new(cTermsId, cTermsId, f.Customer, null, "Customer", 20000, 7, 2, true, true, "Net 7 + 2 grace"), t), "approve_finance", f.ManagerSession);
        var sTermsId = Id();
        await f.Tx("erp", (w, t) => f.Service.PublishPartyCreditTermsAsync(w, new(sTermsId, sTermsId, f.Supplier, null, "Supplier", 0, 10, 0, false, true, "Supplier Net 10"), t), "approve_finance", f.ManagerSession);

        // Customer limit (20000) enforced even though branch policy allows 500000
        var overLimitDoc = Id();
        var overLimitAr = new OriginateReceivable(Id(), overLimitDoc, f.Customer, "AR-OVER", 25000, 0, Id(), "Exceeds customer limit", new(2026, 11, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), overLimitAr), t), "ar_originate"));

        // Originate 10000 AR on Nov 1 (due Nov 8, grace ends Nov 10)
        var doc1 = Id();
        var ar1 = new OriginateReceivable(Id(), doc1, f.Customer, "AR-T1", 10000, 0, Id(), "Within limit", new(2026, 11, 1));
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar1), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar1), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar1, t), "ar_originate");

        // On Nov 11 (past grace!), obligation report flags blocked_for_new_credit = true, and new AR is blocked
        var custObs = await f.Tx("erp", (w, t) => f.Service.PartyObligationsAsync(w, "AR", new(2026, 11, 11), f.Customer, 10, 0, t), "finance_read");
        var ob = Assert.Single(custObs);
        Assert.Equal(10000, ob.OverdueCentavos);
        Assert.Equal(10000, ob.PastGraceOverdueCentavos);
        Assert.True(ob.BlockedForNewCredit);

        var doc2 = Id();
        var ar2 = new OriginateReceivable(Id(), doc2, f.Customer, "AR-T2", 5000, 0, Id(), "Blocked while overdue", new(2026, 11, 11));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar2), t), "ar_originate"));

        // Independent manager approves overdue exception -> new AR succeeds and consumes exception!
        var exId = Id();
        await f.Tx("erp", (w, t) => f.Service.ApproveOverdueExceptionAsync(w, new(exId, exId, f.Customer, doc2, f.Actor, 5000, "Confirmed check in transit"), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar2), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar2), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar2, t), "ar_originate");
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM erp_overdue_exception_use WHERE branch_id=@b AND exception_id=@id", ("id", exId)));

        // R04-D26: Bad-debt write-off on doc1 (partial 4000) — self-approval blocked, independent approval posts balanced GL & reduces AR
        var adjId = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestBalanceAdjustmentAsync(w, new(Id(), adjId, doc1, "BadDebtWriteOff", 4000, badDebtAcc, new(2026, 11, 15), "Uncollectible disputed portion"), t), "settle_document");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Tx("erp", (w, t) => f.Service.DecideBalanceAdjustmentAsync(w, new(Id(), adjId, 0, true, "Self approve"), t), "approve_finance"));
        var dec = await f.Tx("erp", (w, t) => f.Service.DecideBalanceAdjustmentAsync(w, new(Id(), adjId, 0, true, "Approved bad debt write-off"), t), "approve_finance", f.ManagerSession);
        Assert.NotNull(dec.JournalId);
        Assert.Equal(6000L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", doc1)));

        // Supplier AP overdue tracking + Supplier Credit Note (R04-D25 & R04-D26)
        var pr = Id(); var po = Id(); var rr = Id(); var inv = Id();
        await f.Tx("erp", (w, t) => f.Service.CreateRequestAsync(w, new(Id(), pr, f.Supplier, f.Key, 10m, 8000), t), "purchase_request");
        await f.Tx("erp", (w, t) => f.Service.ApproveRequestAsync(w, new(Id(), pr, 0), t), "approve_purchase", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.CreateOrderAsync(w, new(Id(), po, pr, 1, 8000), t), "purchase_order");
        await f.Tx("erp", (w, t) => f.Service.ReceiveOrderAsync(w, new(Id(), rr, po, 10m, 0, 0, new(2026, 11, 1)), t), "purchase_receive");
        await f.Tx("erp", (w, t) => f.Service.MatchInvoiceAsync(w, new(Id(), inv, rr, f.Supplier, "SUP-INV-1", 8000, new(2026, 11, 1)), t), "ap_invoice");

        var suppObs = await f.Tx("erp", (w, t) => f.Service.PartyObligationsAsync(w, "AP", new(2026, 11, 15), f.Supplier, 10, 0, t), "finance_read");
        var sob = Assert.Single(suppObs);
        Assert.Equal(8000, sob.OverdueCentavos);

        var cnId = Id();
        await f.Tx("erp", (w, t) => f.Service.RequestBalanceAdjustmentAsync(w, new(Id(), cnId, inv, "SupplierCreditNote", 1500, creditNoteAcc, new(2026, 11, 15), "Damaged milk carton credit note"), t), "settle_document");
        var cnDec = await f.Tx("erp", (w, t) => f.Service.DecideBalanceAdjustmentAsync(w, new(Id(), cnId, 0, true, "Verified supplier credit memo"), t), "approve_finance", f.ManagerSession);
        Assert.NotNull(cnDec.JournalId);
        Assert.Equal(6500L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id", ("id", inv)));
    }

    [Fact]
    public async Task M01_P0B_04_balance_adjustment_refuses_control_accounts_wrong_classifications_and_closed_periods()
    {
        await using var f = await Fixture.Create(); await f.SeedParties();
        await MapFinance(f, "ar_invoice", f.Receivable, f.TenderControl);
        var cashCtrl = Id(); var revAcc = Id(); var badDebtAcc = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification,control_mapping) VALUES(@b,@id,'1010-CASH',true,'asset','cash_drawer')", ("id", cashCtrl));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'4010-REV',true,'income')", ("id", revAcc));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'6050-BD',true,'expense')", ("id", badDebtAcc));
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,500000,0,'POL-M01',@a,now())", ("a", f.Manager));

        var doc1 = Id();
        var ar1 = new OriginateReceivable(Id(), doc1, f.Customer, "AR-M01", 10000, 0, Id(), "M01 test bill", new(2026, 11, 1));
        await f.Tx("erp", (w, t) => f.Service.RequestReceivableAsync(w, new(Id(), ar1), t), "ar_originate");
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivableAsync(w, new(Id(), f.Actor, ar1), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.OriginateReceivableAsync(w, ar1, t), "ar_originate");

        // 1. Control/cash account refused for non-cash balance adjustment
        await Assert.ThrowsAsync<ArgumentException>(() => f.Tx("erp", (w, t) => f.Service.RequestBalanceAdjustmentAsync(w, new(Id(), Id(), doc1, "BalanceCorrection", 1000, cashCtrl, new(2026, 11, 15), "Cash offset disallowed"), t), "settle_document"));

        // 2. BadDebtWriteOff requires expense classification (income refused)
        await Assert.ThrowsAsync<ArgumentException>(() => f.Tx("erp", (w, t) => f.Service.RequestBalanceAdjustmentAsync(w, new(Id(), Id(), doc1, "BadDebtWriteOff", 1000, revAcc, new(2026, 11, 15), "Wrong class"), t), "settle_document"));

        // 3. Closed accounting period refused at request time
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b AND start_date=DATE '2026-11-01'");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestBalanceAdjustmentAsync(w, new(Id(), Id(), doc1, "BadDebtWriteOff", 1000, badDebtAcc, new(2026, 11, 15), "Closed period request"), t), "settle_document"));
    }
}
#endif
