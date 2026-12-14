#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task High_risk_expense_blocks_preauth_and_preauthorized_schedule_requires_explicit_disbursement()
    {
        await using var f = await Fixture.Create(); await f.Open();
        var catStd = Id(); var catRisk = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryAsync(a, new(catStd, Id().ToString("N")), new(catStd, catStd, "Ice Delivery")), f.Manager);
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryAsync(a, new(catRisk, Id().ToString("N")), new(catRisk, catRisk, "Equipment Repair")), f.Manager);
        var riskRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryRiskAsync(a, new(riskRev, Id().ToString("N")), new(riskRev, riskRev, catRisk, null, true, "High-value maintenance")), f.Manager);
        Assert.Contains(await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.ExpenseCategoriesAsync(w, 50, 0, t), f.Manager), x => x.CategoryId == catRisk && x.HighRisk);

        // High-risk category cannot be preauthorized
        var badSched = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-cash-operation", (s, a) => s.PublishDailyExpenseScheduleAsync(a, new(badSched, Id().ToString("N")), new(badSched, badSched, catRisk, null, 2000, "Daily repair", true, "Invalid preauth", true)), f.Manager));

        // Configure allowances + preauthorized daily schedule for standard category
        foreach (var scope in new[] { "Daily", "Shift", "Transaction" })
        {
            var rev = Id();
            await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseAllowanceAsync(a, new(rev, Id().ToString("N")), new(rev, rev, catStd, scope, null, 5000, true, "Standard ice cap")), f.Manager);
        }
        var schedRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDailyExpenseScheduleAsync(a, new(schedRev, Id().ToString("N")), new(schedRev, schedRev, catStd, null, 1500, "Morning ice bag", true, "Preauthorized daily ice", true)), f.Manager);

        // Cashier submits preauthorized request: approved without live per-request decision, NOT automatically disbursed!
        var reqId = Id(); var preauthApp = Id();
        await f.Call("drawer-operation-complete", (s, a) => s.SubmitExpenseRequestAsync(a, new(reqId, Id().ToString("N")), new(reqId, reqId, f.At(1), catStd, 1500, "Morning ice bag", "ICE-001", schedRev, null, preauthApp)));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND movement_type='Expense'"));
        Assert.Equal(0L, await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='cash_expense'"));

        // Cashier explicitly performs physical intent + completion -> single drawer movement + single ERP cash_expense journal
        var movementReason = "Ice Delivery: Morning ice bag [ref: ICE-001]";
        await f.Call("drawer-operation-intent", (s, a) => s.BeginDrawerOperationAsync(a, Request(), new(f.At(1), reqId, "Expense", 1500, preauthApp, movementReason)));
        await f.Call("drawer-operation-complete", (s, a) => s.CompleteDrawerOperationAsync(a, Request(), new(f.At(2), reqId)));
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND movement_type='Expense' AND amount_centavos=1500"));
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='cash_expense'"));

        // Elevating standard category to HighRisk blocks preauth on future claims
        var elevateRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryRiskAsync(a, new(elevateRev, Id().ToString("N")), new(elevateRev, elevateRev, catStd, null, true, "Elevated after audit")), f.Manager);
        var req2 = Id(); var preauth2 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("drawer-operation-complete", (s, a) => s.SubmitExpenseRequestAsync(a, new(req2, Id().ToString("N")), new(req2, req2, f.At(3), catStd, 1500, "Morning ice bag", "ICE-002", schedRev, null, preauth2))));
    }

    [Fact]
    public async Task Hybrid_opening_funding_closing_modes_and_discrepancy_investigation_enforced()
    {
        await using var f = await Fixture.Create(); await f.Open(); // opening 10000

        // 1) Configure Discrepancy Policy (minor=100, investigation=500) + NextShiftTransfer closing mode
        var discRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscrepancyPolicyAsync(a, new(discRev, Id().ToString("N")), new(discRev, discRev, null, 100, 500, true, "Investigate > 5.00")), f.Manager);
        var closePol1 = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishClosingDispositionPolicyAsync(a, new(closePol1, Id().ToString("N")), new(closePol1, closePol1, f.Drawer, null, true, "Handover to next shift", "NextShiftTransfer", 0)), f.Manager);

        // Blind count with 8000 (shortage 2000 > investigation threshold 500)
        await f.Count(1, 8000);
        var countedReview = Assert.Single(await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.ClosingCustodyReviewAsync(w, t), f.Manager));
        Assert.Equal(8000L, countedReview.CountedCentavos);
        Assert.Equal(0L, countedReview.AcknowledgedDropCentavos);
        Assert.Equal(closePol1, countedReview.PolicyRevisionId);
        // ApproveClose refused BEFORE independent investigation
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-close", (s, a) => s.ApproveCloseAsync(a, Request(), new(f.ShiftId, 2, Id(), "Shortage")), f.Manager));
        // Direct DB close also refused by trigger
        await f.RefuseSql("Significant cash discrepancy requires independent investigation", "INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by,disposition_policy_revision_id) VALUES(@b,@shift,2,now(),@mgr,@pol)", ("shift", f.ShiftId), ("mgr", f.Manager), ("pol", closePol1));

        // Independent supervisor records investigation
        var invId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.RecordDiscrepancyInvestigationAsync(a, new(invId, Id().ToString("N")), new(invId, invId, f.ShiftId, 2, "Miscounted change", "Reviewed CCTV and cash slip; confirmed 20.00 short", discRev)), f.Manager);
        var closeApp = Id();
        await f.Call("approve-close", (s, a) => s.ApproveCloseAsync(a, Request(), new(f.ShiftId, 2, closeApp, "Shortage investigated")), f.Manager);

        // Close still blocked until NextShiftTransfer is independently verified!
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(f.At(2), closeApp, "Shortage investigated"))));
        var transferId = Id();
        var badTransfer = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-cash-operation", (s, a) => s.VerifyNextShiftTransferAsync(a, new(badTransfer, Id().ToString("N")), new(badTransfer, badTransfer, f.ShiftId, 2, "Wrong count", closePol1, 9000)), f.Manager));
        await f.Call("approve-cash-operation", (s, a) => s.VerifyNextShiftTransferAsync(a, new(transferId, Id().ToString("N")), new(transferId, transferId, f.ShiftId, 2, "Sealed pouch #101 with 80.00", closePol1, 8000)), f.Manager);
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(f.At(2), closeApp, "Shortage investigated")));

        // 2) Shift 2 opens under Hybrid policy: verified prior-shift transfer (8000) + approved additional funding (2000) = 10000
        var openPol = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishOpeningFloatPolicyAsync(a, new(openPol, Id().ToString("N")), new(openPol, openPol, f.Drawer, null, 5000, true, "Hybrid opening", "Hybrid", true)), f.Manager);
        var addFundId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.ApproveOpeningAdditionalFundingAsync(a, new(addFundId, Id().ToString("N")), new(addFundId, addFundId, f.Drawer, f.Cashier, 2000, "Weekend change top-up")), f.Manager);

        var shift2 = Id();
        // Wrong count refused
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift2, f.Drawer, f.Terminal, 9000, new(openPol, 9000, "Wrong count", transferId, addFundId)))));
        // Exact hybrid count accepted
        await f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift2, f.Drawer, f.Terminal, 10000, new(openPol, 10000, "Counted pouch #101 + 20.00 top-up", transferId, addFundId))));

        // 3) Close Shift 2 under RetainedFloat mode (retain 5000 after dropping 5000)
        var closePol2 = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishClosingDispositionPolicyAsync(a, new(closePol2, Id().ToString("N")), new(closePol2, closePol2, f.Drawer, closePol1, true, "Retain 50.00 float", "RetainedFloat", 5000)), f.Manager);
        var dropOp = Id(); var dropApp = Id();
        await f.ApproveDrawer(new(shift2, 1, dropOp, "Drop", 5000, dropApp, "Mid-shift drop"));
        await f.Call("drawer-operation-intent", (s, a) => s.BeginDrawerOperationAsync(a, Request(), new(new Custody(shift2, f.Terminal, 2, 1), dropOp, "Drop", 5000, dropApp, "Mid-shift drop")));
        await f.Call("drawer-operation-complete", (s, a) => s.CompleteDrawerOperationAsync(a, Request(), new(new Custody(shift2, f.Terminal, 2, 2), dropOp)));
        await f.Call("count", (s, a) => s.CountAsync(a, Request(), new(new Custody(shift2, f.Terminal, 2, 3), 5000)));
        var ack2 = Id();
        await f.Call("approve-cash-operation", (s, a) => s.AcknowledgeDropRecipientAsync(a, new(ack2, Id().ToString("N")), new(ack2, ack2, shift2, 4, dropOp, "Received 50.00 drop")), f.Manager);
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(new Custody(shift2, f.Terminal, 2, 4), null, "Retained float close")));

        // 4) Shift 3 cannot reuse already-accepted transferId or already-consumed addFundId!
        var shift3 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift3, f.Drawer, f.Terminal, 8000, new(openPol, 8000, "Double claim attempt", transferId, null)))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift3, f.Drawer, f.Terminal, 7000, new(openPol, 7000, "Double add-fund attempt", null, addFundId)))));
        // Shift 3 opens cleanly on fixed float (5000) under Hybrid mode, drops 5000, and closes under TreasuryDeposit mode!
        await f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift3, f.Drawer, f.Terminal, 5000, new(openPol, 5000, "Counted 50.00 fixed float"))));
        var closePol3 = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishClosingDispositionPolicyAsync(a, new(closePol3, Id().ToString("N")), new(closePol3, closePol3, f.Drawer, closePol2, true, "Bank treasury deposit", "TreasuryDeposit", 0)), f.Manager);
        var drop3 = Id(); var dropApp3 = Id();
        await f.ApproveDrawer(new(shift3, 1, drop3, "Drop", 5000, dropApp3, "Deposit drop"));
        await f.Call("drawer-operation-intent", (s, a) => s.BeginDrawerOperationAsync(a, Request(), new(new Custody(shift3, f.Terminal, 3, 1), drop3, "Drop", 5000, dropApp3, "Deposit drop")));
        await f.Call("drawer-operation-complete", (s, a) => s.CompleteDrawerOperationAsync(a, Request(), new(new Custody(shift3, f.Terminal, 3, 2), drop3)));
        await f.Call("count", (s, a) => s.CountAsync(a, Request(), new(new Custody(shift3, f.Terminal, 3, 3), 0)));
        var ack3 = Id();
        await f.Call("approve-cash-operation", (s, a) => s.AcknowledgeDropRecipientAsync(a, new(ack3, Id().ToString("N")), new(ack3, ack3, shift3, 4, drop3, "Drop received for bank deposit")), f.Manager);
        // Close refused before treasury deposit verification
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(new Custody(shift3, f.Terminal, 3, 4), null, "Treasury deposit close"))));
        var depId = Id();
        var depositReview = Assert.Single(await f.ReadWork("sales", "approve-cash-operation", (s, w, t) => s.ClosingCustodyReviewAsync(w, t), f.Manager));
        Assert.Equal(0L, depositReview.CountedCentavos);
        Assert.Equal(5000L, depositReview.AcknowledgedDropCentavos);
        Assert.Equal(closePol3, depositReview.PolicyRevisionId);
        var badDeposit = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("approve-cash-operation", (s, a) => s.RecordClosingTreasuryDepositAsync(a, new(badDeposit, Id().ToString("N")), new(badDeposit, badDeposit, shift3, 4, "Wrong amount", closePol3, 4000)), f.Manager));
        await f.Call("approve-cash-operation", (s, a) => s.RecordClosingTreasuryDepositAsync(a, new(depId, Id().ToString("N")), new(depId, depId, shift3, 4, "BPI-SLIP-20261204-01", closePol3, 5000)), f.Manager);
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(new Custody(shift3, f.Terminal, 3, 4), null, "Treasury deposit close")));
    }
}
#endif
