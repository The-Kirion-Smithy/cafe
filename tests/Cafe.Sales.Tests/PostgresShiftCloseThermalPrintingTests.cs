#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Shift_close_automatically_creates_immutable_summary_original_print_job_and_handles_recovery_and_isolation()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g1,@m,@b,'sales','report.read'),(@g2,@m,@b,'sales','register.manage'),(@g3,@c,@b,'sales','shift.read'),(@g4,@r,@b,'sales','open'),(@g5,@r,@b,'sales','confirm'),(@g6,@r,@b,'sales','cash-intent'),(@g7,@r,@b,'sales','cash-complete'),(@g8,@r,@b,'sales','shift.read'),(@g9,@c,@b,'sales','evidence-submit'),(@g10,@m,@b,'sales','evidence-resolve') ON CONFLICT DO NOTHING""",
            ("g1",Id()),("g2",Id()),("g3",Id()),("g4",Id()),("g5",Id()),("g6",Id()),("g7",Id()),("g8",Id()),("g9",Id()),("g10",Id()),("m",f.Manager),("c",f.Cashier),("r",f.ReplacementDriver));
        // Configure 80mm Bluetooth Classic printer on terminal.
        var cfgRev=Id();
        await f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(cfgRev,"p-cfg1"),new(cfgRev,cfgRev,f.Terminal,null,"BluetoothClassic","Star TSP100","AA:BB:CC:DD:EE:FF",80,576,48,"CP437",true)),f.Manager);
        var cfgs=await f.ReadWork("sales","shift.read",(s,w,t)=>s.PrinterConfigsAsync(w,20,0,t));
        Assert.Single(cfgs);Assert.Equal(80,cfgs[0].PaperWidthMm);Assert.Equal(576,cfgs[0].DotWidth);

        // Make shift cross midnight by setting opening business_date to yesterday!
        await f.Sql("UPDATE sales_shift SET business_date=business_date-1,opened_at=now()-interval '10 hours' WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId));

        // Second cashier opens a SEPARATE drawer/shift and rings a 10000 cash sale — must NEVER leak into first cashier's close summary!
        var drawer2=Id();var term2=Id();var shift2=Id();var sale2=Id();
        await f.Sql("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled) VALUES(@b,@d,@t,true)",("d",drawer2),("t",term2));
        await f.Call("open",(s,a)=>s.OpenAsync(a,new(Id(),"s2-open"),new(shift2,drawer2,term2,5000)),f.ReplacementDriver);
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,new(Id(),"s2-conf"),new(new(shift2,term2,1,1),sale2,f.Variant,f.Revision,1)),f.ReplacementDriver);
        var ex2=Id();
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,new(Id(),"s2-ci"),new(new(shift2,term2,1,1),sale2,1,ex2,10000)),f.ReplacementDriver);
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,new(Id(),"s2-cc"),new(new(shift2,term2,1,2),sale2,1,ex2)),f.ReplacementDriver);

        // First cashier: Sale 1 = 20000 mixed payment (12000 GCASH + 8000 Cash) + executed cash expense 1500.
        await f.Confirm(2);
        var gcashTender=Id();
        await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,new(Id(),"s1-ev"),new(f.At(1),f.SaleId,1,gcashTender,"GCASH","GCASH-99881",12000)));
        await f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,new(Id(),"s1-evr"),new(f.SaleId,2,gcashTender,true,"Verified GCash")),f.Manager);
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,new(Id(),"s1-ci"),new(f.At(1),f.SaleId,3,f.ExchangeId,8000)));
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,new(Id(),"s1-cc"),new(f.At(2),f.SaleId,3,f.ExchangeId)));
        var outbox1=await f.Scalar<Guid>("SELECT outbox_id FROM sales_ticket WHERE branch_id=@b AND sale_id=@s",("s",f.SaleId));
        await f.Call("kitchen-ack",(s,a)=>s.AcknowledgeAsync(a,new(Id(),"s1-ack"),new(f.SaleId,4,outbox1)),f.Kitchen);
        await f.Prepare(5);
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,new(Id(),"s1-rdy"),new(f.SaleId,6)),f.Kitchen);
        await f.Call("fulfill",(s,a)=>s.FulfillAsync(a,new(Id(),"s1-ful"),new(f.SaleId,7)));
        // Execute approved cash expense 1500 (requires cash_expense mapping).
        var expAcc=Id();var cashAcc=await f.Scalar<Guid>("SELECT debit_account_id FROM erp_posting_map WHERE branch_id=@b AND posting_type='tender_cash'");
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@e,'5100-EXP',true,'expense'); INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,'cash_expense',@e,@c,true) ON CONFLICT(branch_id,posting_type) DO UPDATE SET debit_account_id=@e,credit_account_id=@c,policy_approved=true",("e",expAcc),("c",cashAcc));
        var opId=Id();var opApp=Id();
        await f.ApproveDrawer(new(f.ShiftId,3,opId,"Expense",1500,opApp,"Ice supply"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,new(Id(),"exp-i"),new(f.At(3),opId,"Expense",1500,opApp,"Ice supply")));
        await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,new(Id(),"exp-c"),new(f.At(4),opId)));

        // Blind count confidentiality: zero summaries exist before shift close!
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t)));
        // Expected cash = 10000 opening + 8000 cash sale - 1500 expense = 16500. Count actual = 16000 (-500 shortage).
        await f.Count(5,16000);
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t)));
        var closeApp=Id();
        await f.Call("approve-close",(s,a)=>s.ApproveCloseAsync(a,new(Id(),"app-cl"),new(f.ShiftId,6,closeApp,"Verified -500 shortage")),f.Manager);
        var closeReq=new SalesRequest(Id(),"close-exact-key");
        await f.Call("close",(s,a)=>s.CloseAsync(a,closeReq,new(f.At(6),closeApp,"Verified -500 shortage")));
        // Exact closure replay must not create a second summary or second original print job!
        var replay=await f.Call("close",(s,a)=>s.CloseAsync(a,closeReq,new(f.At(6),closeApp,"Verified -500 shortage")));
        Assert.True(replay.Replayed);

        // Verify immutable summary totals, overnight crossing, two-cashier isolation, and auto-queued original print job!
        var summaries=await f.ReadWork("sales","report.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t),f.Manager);
        var row=Assert.Single(summaries);var doc=row.Summary;
        Assert.True(doc.CrossesMidnight);
        Assert.Equal(10000L,doc.OpeningFloatCentavos);
        Assert.Equal(1,doc.TransactionCount);
        Assert.Equal(20000L,doc.GrossSalesCentavos);
        Assert.Equal(0L,doc.RefundsCentavos);
        Assert.Equal(20000L,doc.NetSalesCentavos);
        Assert.Equal(8000L,doc.TotalCashTendersCentavos);
        Assert.Equal(12000L,doc.TotalNonCashTendersCentavos);
        Assert.Equal(1500L,doc.CashExpensesCentavos);
        Assert.Equal(16500L,doc.ExpectedClosingCashCentavos);
        Assert.Equal(16000L,doc.ActualCountedCashCentavos);
        Assert.Equal(-500L,doc.SignedVarianceCentavos);
        Assert.Equal("ApprovedShortage",doc.ReconciliationStatus);
        Assert.Equal(f.Manager,doc.ApprovingSupervisorId);

        // Replacement cashier cannot read first cashier's close summary!
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t),f.ReplacementDriver));

        // Verify exactly 1 original thermal print job was auto-enqueued.
        var jobs=await f.ReadWork("sales","shift.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t));
        var origJob=Assert.Single(jobs);
        Assert.False(origJob.IsReprint);Assert.Equal(0,origJob.CopyNumber);Assert.Equal("Pending",origJob.Status);

        // Simulate printer disconnected -> Failed -> shift stays Closed -> safe Retry -> Submitted -> Uncertain (Bluetooth drop mid-write).
        var r1=Id();await f.Call("shift.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r1,"pr-1"),new(r1,origJob.JobId,"Failed","Bluetooth printer disconnected")));
        Assert.Equal("Closed",await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId)));
        var rt1=Id();await f.Call("shift.read",(s,a)=>s.RetryPrintJobAsync(a,new(rt1,"pr-2"),new(rt1,origJob.JobId,"Reconnected printer")));
        var r2=Id();await f.Call("shift.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r2,"pr-3"),new(r2,origJob.JobId,"Submitted",null)));
        var r3=Id();await f.Call("shift.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r3,"pr-4"),new(r3,origJob.JobId,"Uncertain","Socket reset after write")));
        // Blind retry of Uncertain job MUST be refused!
        var rtBad=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("shift.read",(s,a)=>s.RetryPrintJobAsync(a,new(rtBad,"pr-5"),new(rtBad,origJob.JobId,"Blind retry"))));
        // Explicit operator resolution: ConfirmedNotPrinted -> moves to Failed -> Retry -> Delivered!
        var res1=Id();await f.Call("shift.read",(s,a)=>s.ResolveUncertainPrintJobAsync(a,new(res1,"pr-6"),new(res1,origJob.JobId,"ConfirmedNotPrinted","Paper tray empty, nothing printed")));
        var rt2=Id();await f.Call("shift.read",(s,a)=>s.RetryPrintJobAsync(a,new(rt2,"pr-7"),new(rt2,origJob.JobId,"Loaded 80mm paper roll")));
        var r4=Id();await f.Call("shift.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r4,"pr-8"),new(r4,origJob.JobId,"Delivered",null)));

        // Audited COPY/REPRINT by manager uses exact original immutable summary; replacement cashier denied!
        var badRep=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("shift.read",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(badRep,"rep-bad"),new(badRep,Id(),f.ShiftId,"Snooping")),f.ReplacementDriver));
        var repSrc=Id();var repJobId=Id();
        await f.Call("report.read",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(repSrc,"rep-1"),new(repSrc,repJobId,f.ShiftId,"Owner binder copy")),f.Manager);
        var allJobs=await f.ReadWork("sales","report.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t),f.Manager);
        Assert.Equal(2,allJobs.Count);
        var copy=Assert.Single(allJobs,j=>j.JobId==repJobId);
        Assert.True(copy.IsReprint);Assert.Equal(1,copy.CopyNumber);Assert.Equal(row.SummarySha256,copy.PayloadSha256);
    }
}
#endif
