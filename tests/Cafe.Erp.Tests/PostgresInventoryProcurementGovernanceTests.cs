#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Stock_adjustment_investigation_cycle_count_concurrency_and_company_policy_locks()
    {
        await using var f = await Fixture.Create();
        await f.Run("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@id,'Main Store',true,0)", ("id", f.Key.LocationId));
        await f.Run("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@id,'House Beans','g',true,0)", ("id", f.Key.ItemId));
        var lossAcc = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'stock-loss',true,'expense')", ("id", lossAcc));
        await MapFinance(f, "stock_count_loss", lossAcc, f.Inventory);
        await MapFinance(f, "stock_waste", lossAcc, f.Inventory);
        await f.Tx("erp", (w, t) => f.Service.ReceiveAsync(w, new(Id(), f.Key, 100m, 10000, 0, Day), t), "execute");

        // R03-D09/D10: Company policy default + central lock prevents branch override, unlocked permits branch override with revision check
        var compRev1 = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveCompanyPolicyDefaultAsync(w, new(compRev1, compRev1, "lot_expiry_warning_days", null, "14", true, "Corporate food safety lock"), t), "approve_finance", f.ManagerSession);
        var badBranch = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.SaveBranchPolicyAsync(w, new(badBranch, badBranch, "lot_expiry_warning_days", null, "3", "Try override locked"), t), "stock_setup"));
        var effLocked = (await f.Tx("erp", (w, t) => f.Service.BranchPoliciesAsync(w, t), "stock_read")).Single(x => x.PolicyKey == "lot_expiry_warning_days");
        Assert.True(effLocked.CentrallyLocked); Assert.Equal("14", effLocked.EffectiveValueJson);
        // Unlock company default -> branch override succeeds
        var compRev2 = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveCompanyPolicyDefaultAsync(w, new(compRev2, compRev2, "lot_expiry_warning_days", compRev1, "14", false, "Allow branch tuning"), t), "approve_finance", f.ManagerSession);
        var brRev = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveBranchPolicyAsync(w, new(brRev, brRev, "lot_expiry_warning_days", null, "5", "High turnover branch"), t), "stock_setup");
        var effOverride = (await f.Tx("erp", (w, t) => f.Service.BranchPoliciesAsync(w, t), "stock_read")).Single(x => x.PolicyKey == "lot_expiry_warning_days");
        Assert.False(effOverride.CentrallyLocked); Assert.False(effOverride.Inherited); Assert.Equal("5", effOverride.EffectiveValueJson);

        // R04-D19: Cycle count with temporary freeze + concurrent movement accounting
        var sessId = Id();
        await f.Tx("erp", (w, t) => f.Service.StartCycleCountAsync(w, new(sessId, sessId, "Selective", f.Key.LocationId, new[] { f.Key.ItemId }, true, "Mid-day bean check"), t), "stock_manage");
        // Frozen item blocks waste request
        var frozenReq = new StockOperation(Id(), Id(), Id(), "waste", f.Key, 1, 5m, null, null, null, Day, "Blocked while frozen");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RequestStockOperationAsync(w, new(Id(), frozenReq), t), "stock_manage"));
        // Concurrent inbound receipt (+20 units) occurs during cycle count -> expected becomes 100 + 20 = 120
        await f.Tx("erp", (w, t) => f.Service.ReceiveAsync(w, new(Id(), f.Key, 20m, 2000, 1, Day), t), "execute");
        await f.Tx("erp", (w, t) => f.Service.RecordCycleCountLineAsync(w, new(Id(), sessId, f.Key.ItemId, 118m), t), "stock_manage");
        var sessions = await f.Tx("erp", (w, t) => f.Service.CycleCountSessionsAsync(w, 10, 0, t), "stock_read");
        var line = Assert.Single(Assert.Single(sessions).Lines);
        Assert.Equal(100m, line.BaselineQty); Assert.Equal(20m, line.ConcurrentNetDelta); Assert.Equal(-2m, line.AdjustedVariance);
        await f.Tx("erp", (w, t) => f.Service.CloseCycleCountAsync(w, new(Id(), sessId), t), "approve_finance", f.ManagerSession);

        // R04-D18: Adjustment policy requires independent investigation above threshold (qty > 5 or value > 1000)
        var adjPol = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveStockAdjustmentPolicyAsync(w, new(adjPol, adjPol, null, 2m, 200, 5m, 1000, true, "Investigate > 5 units or 10.00"), t), "approve_finance", f.ManagerSession);
        var bigWaste = new StockOperation(Id(), Id(), Id(), "waste", f.Key, 2, 10m, null, null, null, Day, "Spilled bag");
        await f.Tx("erp", (w, t) => f.Service.RequestStockOperationAsync(w, new(Id(), bigWaste), t), "stock_manage");
        // Approval refused BEFORE investigation
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.ApproveStockOperationAsync(w, new(Id(), f.Actor, bigWaste), t), "approve_finance", f.ManagerSession));
        // Independent supervisor records investigation -> approval & posting succeed!
        var invId = Id();
        await f.Tx("erp", (w, t) => f.Service.RecordStockDiscrepancyInvestigationAsync(w, new(invId, invId, bigWaste.RequestId, "Torn sack", "Verified torn 10-unit sack in storage"), t), "approve_finance", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.ApproveStockOperationAsync(w, new(Id(), f.Actor, bigWaste), t), "approve_finance", f.ManagerSession);
        var posted = await f.Tx("erp", (w, t) => f.Service.PostStockOperationAsync(w, bigWaste, t), "stock_manage");
        Assert.NotNull(posted.JournalId);
    }

    [Fact]
    public async Task Procurement_direct_threshold_receiving_variances_and_three_way_match_tolerances()
    {
        await using var f = await Fixture.Create(); await f.SeedParties();
        var ppvAcc = Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'ppv',true,'expense')", ("id", ppvAcc));

        // Publish procurement policy: direct limit 5000, recv qty tol 5% (500 bps), recv price tol 5% (500 bps), 3-way Tolerance mode +/- 200 centavos
        var polId = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveProcurementPolicyAsync(w, new(polId, polId, null, null, 5000, 500, 500, "Tolerance", 200, true, "Cafe procurement policy"), t), "approve_finance", f.ManagerSession);

        // R04-D21: Direct purchase within limit (4000 <= 5000) succeeds with stock + receipt journal + AP open document
        var dp1 = Id(); var ap1 = Id();
        var dpRes = await f.Tx("erp", (w, t) => f.Service.RecordDirectPurchaseAsync(w, new(dp1, dp1, ap1, f.Supplier, f.Key, 4m, 4000, 0, "DP-001", Day, "Urgent milk purchase"), t), "purchase_receive");
        Assert.Single(dpRes.Effects); Assert.NotNull(dpRes.JournalId);
        Assert.Equal(4000L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@doc AND kind='AP'", ("doc", ap1)));
        // Direct purchase above limit (6000 > 5000) REFUSED -> must use formal PR->PO
        var dpBad = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.RecordDirectPurchaseAsync(w, new(dpBad, dpBad, Id(), f.Supplier, f.Key, 6m, 6000, 1, "DP-002", Day, "Over direct limit"), t), "purchase_receive"));

        // R04-D22: Formal PR -> PO (10 units @ 10000 centavos), partial receive with price variance within 5% vs over 5%
        var prId = Id(); var poId = Id();
        await f.Tx("erp", (w, t) => f.Service.CreateRequestAsync(w, new(Id(), prId, f.Supplier, f.Key, 10m, 10000), t), "purchase_request");
        await f.Tx("erp", (w, t) => f.Service.ApproveRequestAsync(w, new(Id(), prId, 0), t), "approve_purchase", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.CreateOrderAsync(w, new(Id(), poId, prId, 1, 10000), t), "purchase_order");

        // Partial receipt 1: 5 units, expected 5000, actual 4850 (3% <= 5% tolerance) -> accepted without extra approval, original PO total stays 10000!
        var rr1 = Id();
        await f.Tx("erp", (w, t) => f.Service.ReceiveOrderWithVarianceAsync(w, new(Id(), poId, rr1, 5m, 4850, 0, 1, Day, null), t), "purchase_receive");
        Assert.Equal(10000L, await f.Scalar<long>("SELECT total_centavos FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po", ("po", poId)));

        // Partial receipt 2: 5 units, expected 5000, actual 5800 (16% > 5% tolerance) -> REFUSED without independent variance approval
        var rr2 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.ReceiveOrderWithVarianceAsync(w, new(Id(), poId, rr2, 5m, 5800, 1, 2, Day, null), t), "purchase_receive"));
        var varApp = Id();
        await f.Tx("erp", (w, t) => f.Service.ApproveReceivingVarianceAsync(w, new(varApp, varApp, poId, rr2, 5m, 5800, f.Actor, "Seasonal bean price surge approved"), t), "approve_purchase", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.ReceiveOrderWithVarianceAsync(w, new(Id(), poId, rr2, 5m, 5800, 1, 2, Day, varApp), t), "purchase_receive");
        // Original PO total still immutable at 10000!
        Assert.Equal(10000L, await f.Scalar<long>("SELECT total_centavos FROM erp_purchase_order WHERE branch_id=@b AND order_id=@po", ("po", poId)));

        // R04-D23: Three-way match on rr1 (RR cost 4850):
        // Invoice 4950 (+100 <= 200 tolerance) -> posts balanced 3-line journal (DR ReceiptControl 4850, DR PPV 100, CR AP 4950) without exception approval!
        var inv1 = Id();
        var m1 = await f.Tx("erp", (w, t) => f.Service.MatchInvoiceThreeWayAsync(w, new(Id(), inv1, rr1, f.Supplier, "INV-3W-01", 4950, Day, ppvAcc, null, "Within 2.00 tolerance"), t), "ap_invoice");
        Assert.NotNull(m1.JournalId);
        Assert.Equal(4850L, await f.Scalar<long>("SELECT debit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", m1.JournalId.Value), ("a", f.ReceiptControl)));
        Assert.Equal(100L, await f.Scalar<long>("SELECT debit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", m1.JournalId.Value), ("a", ppvAcc)));
        Assert.Equal(4950L, await f.Scalar<long>("SELECT credit_centavos FROM erp_journal_line WHERE branch_id=@b AND journal_id=@j AND account_id=@a", ("j", m1.JournalId.Value), ("a", f.Payable)));

        // Three-way match beyond tolerance (+500 > 200) on a fresh PO/RR -> REFUSED without independent exception approval, succeeds WITH it!
        var pr2 = Id(); var po2 = Id(); var rr3 = Id();
        await f.Tx("erp", (w, t) => f.Service.CreateRequestAsync(w, new(Id(), pr2, f.Supplier, f.Key, 2m, 2000), t), "purchase_request");
        await f.Tx("erp", (w, t) => f.Service.ApproveRequestAsync(w, new(Id(), pr2, 0), t), "approve_purchase", f.ManagerSession);
        await f.Tx("erp", (w, t) => f.Service.CreateOrderAsync(w, new(Id(), po2, pr2, 1, 2000), t), "purchase_order");
        await f.Tx("erp", (w, t) => f.Service.ReceiveOrderAsync(w, new(Id(), rr3, po2, 2m, 0, 3, Day), t), "purchase_receive");
        var inv2 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.MatchInvoiceThreeWayAsync(w, new(Id(), inv2, rr3, f.Supplier, "INV-3W-02", 2500, Day, ppvAcc, null, "Over tolerance"), t), "ap_invoice"));
        var excApp = Id();
        await f.Tx("erp", (w, t) => f.Service.ApproveThreeWayExceptionAsync(w, new(excApp, excApp, inv2, rr3, 2500, f.Actor, "Approved rush freight surcharge"), t), "approve_finance", f.ManagerSession);
        var m2 = await f.Tx("erp", (w, t) => f.Service.MatchInvoiceThreeWayAsync(w, new(Id(), inv2, rr3, f.Supplier, "INV-3W-02", 2500, Day, ppvAcc, excApp, "Approved exception"), t), "ap_invoice");
        Assert.NotNull(m2.JournalId);
        Assert.Equal(2500L, await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@doc AND kind='AP'", ("doc", inv2)));
    }
}
#endif
