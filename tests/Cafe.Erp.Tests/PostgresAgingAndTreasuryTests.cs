#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Aging_uses_explicit_due_dates_only_and_treasury_methods_enforce_immutable_revisions()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        await MapFinance(f,"ar_invoice",f.Receivable,f.TenderControl);
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,10000,1,'Synthetic approved credit rule',@manager,now())",("manager",f.Manager));
        async Task<Guid> MakeAr(string reference,long amount)
        {
            var docId=Id();
            var cmd=new OriginateReceivable(Id(),docId,f.Customer,reference,amount,1,Id(),"Approved obligation",Day);
            await f.Tx("erp",(w,t)=>f.Service.RequestReceivableAsync(w,new(Id(),cmd),t),"ar_originate");
            await f.Tx("erp",(w,t)=>f.Service.ApproveReceivableAsync(w,new(Id(),f.Actor,cmd),t),"approve_finance",f.ManagerSession);
            await f.Tx("erp",(w,t)=>f.Service.OriginateReceivableAsync(w,cmd,t),"ar_originate");
            return docId;
        }
        var ar1=await MakeAr("AR-01",1000);
        var ar2=await MakeAr("AR-02",2000);
        var ar3=await MakeAr("AR-03",3000);
        var asOf=Day.AddDays(100);
        // Without explicit due dates, every document stays in no_due_date (never inferred).
        var initial=await f.Tx("erp",(w,t)=>f.Service.AgingReportAsync(w,"AR",asOf,50,0,t),"finance_read");
        Assert.Equal(6000m,initial.TotalOutstandingCentavos);Assert.Equal(6000m,initial.NoDueDateCentavos);Assert.Equal(0m,initial.CurrentCentavos);
        // Due date before document business date is refused.
        var badRev=Id();
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SetDocumentDueDateAsync(w,new(badRev,badRev,ar3,null,Day.AddDays(-1),"Invalid"),t),"settle_document"));
        // Set explicit due dates relative to asOf = Day+100: ar1 due Day+5 (95d overdue), ar2 due Day+60 (40d overdue), ar3 due Day+110 (current).
        var r1=Id();var r2=Id();var r3=Id();
        await f.Tx("erp",(w,t)=>f.Service.SetDocumentDueDateAsync(w,new(r1,r1,ar1,null,Day.AddDays(5),"Net 5"),t),"settle_document");
        await f.Tx("erp",(w,t)=>f.Service.SetDocumentDueDateAsync(w,new(r2,r2,ar2,null,Day.AddDays(60),"Net 60"),t),"settle_document");
        await f.Tx("erp",(w,t)=>f.Service.SetDocumentDueDateAsync(w,new(r3,r3,ar3,null,Day.AddDays(110),"Net 110"),t),"settle_document");
        // Stale prior revision refused.
        var stale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SetDocumentDueDateAsync(w,new(stale,stale,ar3,null,Day.AddDays(120),"Stale"),t),"settle_document"));
        var aged=await f.Tx("erp",(w,t)=>f.Service.AgingReportAsync(w,"AR",asOf,50,0,t),"finance_read");
        Assert.Equal(0m,aged.NoDueDateCentavos);Assert.Equal(3000m,aged.CurrentCentavos);Assert.Equal(2000m,aged.Days31To60Centavos);Assert.Equal(1000m,aged.DaysOver90Centavos);
        // Settle ar3 completely -> disappears from open aging.
        await f.Tx("erp",(w,t)=>f.Service.AllocateAsync(w,new(Id(),Id(),ar3,f.Customer,SettlementKind.ReceivableCollection,3000,0,Day),t),"settle_document");
        var afterSettle=await f.Tx("erp",(w,t)=>f.Service.AgingReportAsync(w,"AR",asOf,50,0,t),"finance_read");
        Assert.Equal(3000m,afterSettle.TotalOutstandingCentavos);Assert.Equal(0m,afterSettle.CurrentCentavos);Assert.Equal(2,afterSettle.TotalDocumentCount);

        // Treasury payment methods: publish, duplicate active code refused, revise/disable frees code, inactive account refused.
        var m1=Id();var mr1=Id();
        var save1=new SaveTreasuryMethod(mr1,mr1,m1,null,"bank_bpi","BPI Corporate Transfer",f.Cash,true,true);
        await f.Tx("erp",(w,t)=>f.Service.SaveTreasuryMethodAsync(w,save1,t),"approve_finance");
        await f.Tx("erp",(w,t)=>f.Service.SaveTreasuryMethodAsync(w,save1,t),"approve_finance"); // exact replay
        var m2=Id();var mr2=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveTreasuryMethodAsync(w,new(mr2,mr2,m2,null,"BANK_BPI","Duplicate",f.Cash,true,true),t),"approve_finance"));
        var mr1Disable=Id();
        await f.Tx("erp",(w,t)=>f.Service.SaveTreasuryMethodAsync(w,new(mr1Disable,mr1Disable,m1,mr1,"BANK_BPI","BPI Retired",f.Cash,true,false),t),"approve_finance");
        await f.Tx("erp",(w,t)=>f.Service.SaveTreasuryMethodAsync(w,new(mr2,mr2,m2,null,"BANK_BPI","BPI Replacement",f.Cash,true,true),t),"approve_finance");
        var methods=await f.Tx("erp",(w,t)=>f.Service.TreasuryMethodsAsync(w,50,0,t),"finance_read");
        Assert.Equal(2,methods.Count);
        Assert.Single(methods,x=>x.MethodId==m1&&!x.Enabled);
        Assert.Single(methods,x=>x.MethodId==m2&&x.Enabled&&x.Code=="BANK_BPI");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.AgingReportAsync(w,"AR",asOf,50,0,t),"stock_read"));
    }
}
#endif
