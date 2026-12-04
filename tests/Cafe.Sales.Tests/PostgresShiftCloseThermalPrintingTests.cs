#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System.Security.Cryptography;
using System.Text;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    private static string Sha256Hex(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Shift_close_automatically_creates_immutable_summary_original_print_job_and_handles_recovery_and_isolation()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g1,@m,@b,'sales','report.read'),(@g2,@m,@b,'sales','register.manage'),(@g3,@c,@b,'sales','shift.read'),(@g4,@r,@b,'sales','open'),(@g5,@r,@b,'sales','confirm'),(@g6,@r,@b,'sales','cash-intent'),(@g7,@r,@b,'sales','cash-complete'),(@g8,@r,@b,'sales','shift.read'),(@g9,@r,@b,'sales','close'),(@g10,@c,@b,'sales','evidence-submit'),(@g11,@m,@b,'sales','evidence-resolve') ON CONFLICT DO NOTHING""",
            ("g1",Id()),("g2",Id()),("g3",Id()),("g4",Id()),("g5",Id()),("g6",Id()),("g7",Id()),("g8",Id()),("g9",Id()),("g10",Id()),("g11",Id()),("m",f.Manager),("c",f.Cashier),("r",f.ReplacementDriver));

        // Printer config validation: reject auto_print_shift_close=false, reject nonexistent terminal, accept 80mm, update to 58mm, reject stale revision, accept None.
        var badAutoId=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(badAutoId,"p-auto-off"),new(badAutoId,badAutoId,f.Terminal,null,"BluetoothClassic","Star","AA:BB",80,576,48,"CP437",false)),f.Manager));
        var bogusTermRev=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(bogusTermRev,"p-bogus"),new(bogusTermRev,bogusTermRev,Id(),null,"BluetoothClassic","Star","AA:BB",80,576,48,"CP437",true)),f.Manager));

        var cfgRev1=Id();
        await f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(cfgRev1,"p-cfg1"),new(cfgRev1,cfgRev1,f.Terminal,null,"BluetoothClassic","Star TSP100","AA:BB:CC:DD:EE:FF",80,576,48,"CP437",true)),f.Manager);
        var cfgRevStale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(cfgRevStale,"p-stale"),new(cfgRevStale,cfgRevStale,f.Terminal,null,"None",null,null,58,384,32,"UTF8",true)),f.Manager));
        var cfgRev2=Id();
        await f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(cfgRev2,"p-cfg2"),new(cfgRev2,cfgRev2,f.Terminal,cfgRev1,"None",null,null,58,384,32,"UTF8",true)),f.Manager);
        var cfgs=await f.ReadWork("sales","shift.read",(s,w,t)=>s.PrinterConfigsAsync(w,20,0,t));
        Assert.Single(cfgs);Assert.Equal(58,cfgs[0].PaperWidthMm);Assert.Equal("None",cfgs[0].TransportKind);

        // Request test print uses active 58mm width, rejects nonexistent terminal, rejects read-only grant, verifies verbatim SHA-256!
        var tpBadTerm=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Exec("sales","register.manage",(s,a)=>s.RequestThermalTestPrintAsync(a,new(tpBadTerm,"tp-bad"),new(tpBadTerm,Id(),Id(),"Bad terminal")),f.Manager));
        var tpReadOnly=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("shift.read",(s,a)=>s.RequestThermalTestPrintAsync(a,new(tpReadOnly,"tp-ro"),new(tpReadOnly,Id(),f.Terminal,"Read only"))));
        var tpWrongBound=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("close",(s,a)=>s.RequestThermalTestPrintAsync(a,new(tpWrongBound,"tp-wb"),new(tpWrongBound,Id(),f.Terminal,"Wrong terminal"),boundTerminalId:Id())));
        var tpSrc=Id();var tpJobId=Id();
        await f.Call("close",(s,a)=>s.RequestThermalTestPrintAsync(a,new(tpSrc,"tp-ok"),new(tpSrc,tpJobId,f.Terminal,"Morning 58mm test"),boundTerminalId:f.Terminal));
        var tpJob=Assert.Single(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t)));
        Assert.Equal("TestPrint",tpJob.DocumentKind);
        Assert.Contains("58mm ESC/POS Printer Connectivity Test",tpJob.PayloadJson);
        Assert.Equal(Sha256Hex(tpJob.PayloadJson),tpJob.PayloadSha256);

        // Restore 80mm printer config before shift close.
        var cfgRev3=Id();
        await f.Exec("sales","register.manage",(s,a)=>s.SavePrinterConfigAsync(a,new(cfgRev3,"p-cfg3"),new(cfgRev3,cfgRev3,f.Terminal,cfgRev2,"BluetoothClassic","Star TSP100","AA:BB:CC:DD:EE:FF",80,576,48,"CP437",true)),f.Manager);

        // Make shift cross midnight by setting opening business_date to yesterday!
        await f.Sql("UPDATE sales_shift SET business_date=business_date-1,opened_at=now()-interval '10 hours' WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId));
        var shiftDay=await f.Scalar<DateOnly>("SELECT business_date FROM sales_shift WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId));

        // Second cashier opens a SEPARATE drawer/shift and rings a 10000 cash sale — must NEVER leak into first cashier's close summary!
        var drawer2=Id();var term2=Id();var shift2=Id();var sale2=Id();
        await f.Sql("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled) VALUES(@b,@d,@t,true)",("d",drawer2),("t",term2));
        await f.Call("open",(s,a)=>s.OpenAsync(a,new(Id(),"s2-open"),new(shift2,drawer2,term2,5000)),f.ReplacementDriver);
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,new(Id(),"s2-conf"),new(new(shift2,term2,1,1),sale2,f.Variant,f.Revision,1)),f.ReplacementDriver);
        var ex2=Id();
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,new(Id(),"s2-ci"),new(new(shift2,term2,1,1),sale2,1,ex2,10000)),f.ReplacementDriver);
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,new(Id(),"s2-cc"),new(new(shift2,term2,1,2),sale2,1,ex2)),f.ReplacementDriver);

        // First cashier:
        // 1) Sale 1 = 20000 fulfilled mixed payment (12000 GCASH + 8000 Cash) -> shift version 1 -> 3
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

        // 2) Sale 2 (10000) paid cash and VOIDED via CompleteVoidAsync -> shift version 3 -> 7
        var saleCashVoid=Id();var exPayV=Id();var exRefV=Id();var voidApp=Id();
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,new(Id(),"v1-c"),new(f.At(3),saleCashVoid,f.Variant,f.Revision,1)));
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,new(Id(),"v1-ci"),new(f.At(3),saleCashVoid,1,exPayV,10000)));
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,new(Id(),"v1-cc"),new(f.At(4),saleCashVoid,1,exPayV)));
        await f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,new(Id(),"v1-ap"),new(saleCashVoid,2,exRefV,voidApp,"Customer changed mind")),f.Manager);
        await f.Call("void-intent",(s,a)=>s.BeginVoidAsync(a,new(Id(),"v1-vi"),new(f.At(5),saleCashVoid,2,exRefV,voidApp,"Customer changed mind")));
        await f.Call("void-complete",(s,a)=>s.CompleteVoidAsync(a,new(Id(),"v1-vc"),new(f.At(6),saleCashVoid,2,exRefV,voidApp,"Customer changed mind")));

        // 3) Sale 3 (10000) UNPAID void via VoidUnpaidAsync -> shift version stays 7
        var saleUnpaid=Id();var unpaidApp=Id();
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,new(Id(),"u1-c"),new(f.At(7),saleUnpaid,f.Variant,f.Revision,1)));
        await f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,new(Id(),"u1-ap"),new(saleUnpaid,1,Guid.Empty,unpaidApp,"Mistake entry")),f.Manager);
        await f.Call("void-unpaid",(s,a)=>s.VoidUnpaidAsync(a,new(Id(),"u1-vc"),new(f.At(7),saleUnpaid,1,unpaidApp,"Mistake entry")));

        // 4) Sale 4 (20000 bill) PARTIALLY PAID 12000 GCash then reversed via CompleteMixedRefundAsync -> MUST NOT produce phantom 8000 net sales! (shift version 7 -> 9)
        var salePartial=Id();var partialTender=Id();
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,new(Id(),"mp-c"),new(f.At(7),salePartial,f.Variant,f.Revision,2)));
        await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,new(Id(),"mp-ev"),new(f.At(7),salePartial,1,partialTender,"GCASH","GCASH-PARTIAL-77",12000)));
        await f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,new(Id(),"mp-evr"),new(salePartial,2,partialTender,true,"Partial GCash")),f.Manager);
        var partialJournal=await f.Scalar<Guid>("SELECT journal_id FROM erp_journal WHERE branch_id=@b AND source_event_id=@t AND posting_type='tender_clearing'",("t",partialTender));
        var mixedCmd=new ReverseMixedTenders(Id(),salePartial,3,Id(),[new(partialTender,partialJournal,12000,Id(),null,"GCASH-REF-77")],"Refund partial GCash",shiftDay);
        await f.ApproveMixed(mixedCmd);
        await f.Call("mixed-reversal-intent",(s,a)=>s.BeginMixedRefundAsync(a,new(Id(),"mp-ri"),new(f.At(7),mixedCmd)));
        await f.Call("mixed-reversal-complete",(s,a)=>s.CompleteMixedRefundAsync(a,new(Id(),"mp-rc"),new(f.At(8),mixedCmd)));

        // 5) Drawer operations: CashIn (+3000), CashOut (-1000), Drop (-2000), Expense (-1500) -> shift version 9 -> 17
        long v=9;
        foreach(var (kind,amt,reason) in new[]{("CashIn",3000L,"Change replenishment"),("CashOut",1000L,"Petty cash"),("Drop",2000L,"Safe drop"),("Expense",1500L,"Ice supply")})
        {
            var opId=Id();var opApp=Id();
            await f.ApproveDrawer(new(f.ShiftId,v,opId,kind,amt,opApp,reason));
            await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,new(Id(),$"op-{kind}-i"),new(f.At(v),opId,kind,amt,opApp,reason)));
            await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,new(Id(),$"op-{kind}-c"),new(f.At(v+1),opId)));
            v+=2;
        }

        // Blind count confidentiality: zero summaries exist before shift close!
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t)));
        // Expected cash = 10000 opening + 8000 (Sale1 cash) + 10000 (Sale2 cash) - 10000 (Sale2 refund) + 3000 (CashIn) - 1000 (CashOut) - 2000 (Drop) - 1500 (Expense) = 16500.
        // Count actual = 16000 (-500 shortage).
        await f.Count(v,16000);v++;
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t)));
        var closeApp=Id();
        await f.Call("approve-close",(s,a)=>s.ApproveCloseAsync(a,new(Id(),"app-cl"),new(f.ShiftId,v,closeApp,"Verified -500 shortage")),f.Manager);
        var closeReq=new SalesRequest(Id(),"close-exact-key");
        await f.Call("close",(s,a)=>s.CloseAsync(a,closeReq,new(f.At(v),closeApp,"Verified -500 shortage")));
        // Exact closure replay must not create a second summary or second original print job!
        var replay=await f.Call("close",(s,a)=>s.CloseAsync(a,closeReq,new(f.At(v),closeApp,"Verified -500 shortage")));
        Assert.True(replay.Replayed);

        // Verify immutable summary totals: NO phantom net sales from partial-paid voided order, exact drawer ops, overnight crossing, two-cashier isolation!
        var summaries=await f.ReadWork("sales","report.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t),f.Manager);
        var row=Assert.Single(summaries);var doc=row.Summary;
        Assert.True(doc.CrossesMidnight);
        Assert.Equal(10000L,doc.OpeningFloatCentavos);
        Assert.Equal(3,doc.TransactionCount);
        Assert.Equal(1,doc.PaidOrderCount);
        Assert.Equal(2,doc.VoidedPaidOrderCount);
        Assert.Equal(1,doc.UnpaidVoidOrderCount);
        // Gross = confirmed tenders (8000+10000 cash + 12000+12000 gcash = 42000), Refunds = 10000+12000 = 22000, Net = 20000 (exact fulfilled order!)
        Assert.Equal(42000L,doc.GrossSalesCentavos);
        Assert.Equal(22000L,doc.RefundsCentavos);
        Assert.Equal(20000L,doc.NetSalesCentavos);
        Assert.Equal(18000L,doc.TotalCashTendersCentavos);
        Assert.Equal(24000L,doc.TotalNonCashTendersCentavos);
        Assert.Equal(10000L,doc.CashRefundsCentavos);
        Assert.Equal(12000L,doc.NonCashRefundsCentavos);
        Assert.Equal(3000L,doc.CashInCentavos);
        Assert.Equal(1000L,doc.CashOutCentavos);
        Assert.Equal(2000L,doc.CashDropCentavos);
        Assert.Equal(1500L,doc.CashExpensesCentavos);
        Assert.Equal(16500L,doc.ExpectedClosingCashCentavos);
        Assert.Equal(16000L,doc.ActualCountedCashCentavos);
        Assert.Equal(-500L,doc.SignedVarianceCentavos);
        Assert.Equal("ApprovedShortage",doc.ReconciliationStatus);
        Assert.Equal(f.Manager,doc.ApprovingSupervisorId);

        // Replacement cashier cannot read first cashier's close summary!
        Assert.Empty(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ShiftCloseSummariesAsync(w,f.ShiftId,20,0,t),f.ReplacementDriver));

        // Verify exactly 1 original thermal print job was auto-enqueued with EXACT verbatim SHA-256!
        var shiftJobs=(await f.ReadWork("sales","shift.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t))).Where(j=>j.DocumentKind=="ShiftClose").ToList();
        var origJob=Assert.Single(shiftJobs);
        Assert.False(origJob.IsReprint);Assert.Equal(0,origJob.CopyNumber);Assert.Equal("Pending",origJob.Status);
        Assert.Equal(row.SummarySha256,origJob.PayloadSha256);
        Assert.Equal(Sha256Hex(origJob.PayloadJson),origJob.PayloadSha256);

        // Read-only grants (shift.read / report.read) MUST BE REFUSED on ALL mutating print operations!
        var roSrc=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("shift.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(roSrc,"ro-1"),new(roSrc,origJob.JobId,"Failed","Nope"))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("report.read",(s,a)=>s.ReportPrintOutcomeAsync(a,new(roSrc,"ro-2"),new(roSrc,origJob.JobId,"Failed","Nope")),f.Manager));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("report.read",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(roSrc,"ro-3"),new(roSrc,Id(),f.ShiftId,"Read only reprint")),f.Manager));

        // ErrorDetail on Submitted or Delivered MUST BE REFUSED!
        var badErrSrc=Id();
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(badErrSrc,"bad-err"),new(badErrSrc,origJob.JobId,"Submitted","Should reject"),boundTerminalId:f.Terminal)));

        // Simulate printer disconnected -> Failed -> shift stays Closed -> safe Retry -> Submitted -> Uncertain -> refuse blind retry -> ConfirmedNotPrinted -> Retry -> Delivered!
        var r1=Id();await f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r1,"pr-1"),new(r1,origJob.JobId,"Failed","Bluetooth printer disconnected"),boundTerminalId:f.Terminal));
        Assert.Equal("Closed",await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId)));
        var rt1=Id();await f.Call("close",(s,a)=>s.RetryPrintJobAsync(a,new(rt1,"pr-2"),new(rt1,origJob.JobId,"Reconnected printer"),boundTerminalId:f.Terminal));
        var r2=Id();await f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r2,"pr-3"),new(r2,origJob.JobId,"Submitted",null),boundTerminalId:f.Terminal));
        var r3=Id();await f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r3,"pr-4"),new(r3,origJob.JobId,"Uncertain","Socket reset after write"),boundTerminalId:f.Terminal));
        var rtBad=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.RetryPrintJobAsync(a,new(rtBad,"pr-5"),new(rtBad,origJob.JobId,"Blind retry"),boundTerminalId:f.Terminal)));
        var res1=Id();await f.Call("close",(s,a)=>s.ResolveUncertainPrintJobAsync(a,new(res1,"pr-6"),new(res1,origJob.JobId,"ConfirmedNotPrinted","Paper tray empty, nothing printed"),boundTerminalId:f.Terminal));
        var rt2=Id();await f.Call("close",(s,a)=>s.RetryPrintJobAsync(a,new(rt2,"pr-7"),new(rt2,origJob.JobId,"Loaded 80mm paper roll"),boundTerminalId:f.Terminal));
        var r4=Id();await f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(r4,"pr-8"),new(r4,origJob.JobId,"Delivered",null),boundTerminalId:f.Terminal));

        // Audited COPY/REPRINT by supervisor (approve-close); replacement cashier denied; shift cashier CAN see & print/resolve manager-requested reprint!
        var badRep=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("close",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(badRep,"rep-bad"),new(badRep,Id(),f.ShiftId,"Snooping")),f.ReplacementDriver));
        var repSrc=Id();var repJobId=Id();
        await f.Call("approve-close",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(repSrc,"rep-1"),new(repSrc,repJobId,f.ShiftId,"Owner binder copy")),f.Manager);
        var cashierVisible=await f.ReadWork("sales","shift.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t));
        var copy=Assert.Single(cashierVisible,j=>j.JobId==repJobId);
        Assert.True(copy.IsReprint);Assert.Equal(1,copy.CopyNumber);
        Assert.Equal(row.SummarySha256,copy.PayloadSha256);
        Assert.Equal(Sha256Hex(copy.PayloadJson),copy.PayloadSha256);

        // Cashier reports Uncertain on manager-requested reprint, then supervisor resolves ConfirmedDelivered -> LastError MUST be cleared to NULL!
        var repUnc=Id();await f.Call("close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(repUnc,"rep-unc"),new(repUnc,repJobId,"Uncertain","Slow paper cut"),boundTerminalId:f.Terminal));
        var repRes=Id();await f.Call("approve-close",(s,a)=>s.ResolveUncertainPrintJobAsync(a,new(repRes,"rep-res"),new(repRes,repJobId,"ConfirmedDelivered","Verified printed paper copy")),f.Manager);
        var resolvedCopy=Assert.Single(await f.ReadWork("sales","report.read",(s,w,t)=>s.ThermalPrintJobsAsync(w,f.Terminal,null,20,0,t),f.Manager),j=>j.JobId==repJobId);
        Assert.Equal("Delivered",resolvedCopy.Status);
        Assert.Null(resolvedCopy.LastError);

        // Cross-branch isolation: second branch actor cannot read or mutate branch 1 summaries, configs, or print jobs!
        var branch2=Id();
        await f.Sql("""
            INSERT INTO branches("Id") VALUES(@b2);
            INSERT INTO branch_members("BranchId","ActorId","Enabled") VALUES(@b2,@m,true);
            INSERT INTO branch_features("BranchId","Feature","Enabled") VALUES(@b2,'sales',true);
            INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES
              (@g1,@m,@b2,'sales','report.read'),(@g2,@m,@b2,'sales','register.manage'),(@g3,@m,@b2,'sales','approve-close');
            """,("b2",branch2),("m",f.Manager),("g1",Id()),("g2",Id()),("g3",Id()));
        var xb1=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve-close",(s,a)=>s.ReportPrintOutcomeAsync(a,new(xb1,"xb-1"),new(xb1,origJob.JobId,"Failed","Cross branch")),f.Manager,branch2));
        var xb2=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve-close",(s,a)=>s.RetryPrintJobAsync(a,new(xb2,"xb-2"),new(xb2,origJob.JobId,"Cross branch")),f.Manager,branch2));
        var xb3=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve-close",(s,a)=>s.ResolveUncertainPrintJobAsync(a,new(xb3,"xb-3"),new(xb3,origJob.JobId,"ConfirmedDelivered","Cross branch")),f.Manager,branch2));
        var xbSrc=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve-close",(s,a)=>s.RequestShiftCloseReprintAsync(a,new(xbSrc,"xb-4"),new(xbSrc,Id(),f.ShiftId,"Cross branch")),f.Manager,branch2));

        // Database-level immutability triggers on summary, print job (DELETE + immutable columns + attempt_count decrement), and events!
        await f.RefuseSql("Audit","DELETE FROM sales_shift_close_summary WHERE branch_id=@b AND summary_id=@id",("id",row.SummaryId));
        await f.RefuseSql("Audit","DELETE FROM sales_thermal_print_job WHERE branch_id=@b AND job_id=@id",("id",origJob.JobId));
        await f.RefuseSql("immutable","UPDATE sales_thermal_print_job SET payload_json='{}' WHERE branch_id=@b AND job_id=@id",("id",origJob.JobId));
        await f.RefuseSql("immutable","UPDATE sales_thermal_print_job SET attempt_count=0 WHERE branch_id=@b AND job_id=@id",("id",origJob.JobId));
        await f.RefuseSql("Audit","DELETE FROM sales_thermal_print_event WHERE branch_id=@b AND job_id=@id",("id",origJob.JobId));
    }
}
#endif
