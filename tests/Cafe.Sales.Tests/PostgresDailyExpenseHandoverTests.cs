#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Cafe.Api.Platform;
using Npgsql;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Outstanding_daily_expense_requires_explicit_close_handover_and_successor_retains_attribution()
    {
        await using var f=await Fixture.Create();await f.Open();
        var category=Id();var categoryRequest=new SalesRequest(category,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseCategoryAsync(a,categoryRequest,new(category,category,"Daily supplies")),f.Manager);
        foreach(var scope in new[]{"Daily","Shift"})
        {
            var rev=Id();var policyRequest=new SalesRequest(rev,Id().ToString("N"));
            await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseAllowanceAsync(a,policyRequest,new(rev,rev,category,scope,null,1000,true,"Synthetic cap")),f.Manager);
        }
        var schedule=Id();var scheduleRequest=new SalesRequest(schedule,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishDailyExpenseScheduleAsync(a,scheduleRequest,new(schedule,schedule,category,null,250,"Daily cleaning",true,"Owner daily list")),f.Manager);
        var first=Id();var firstRequest=Request();
        await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,firstRequest,new(firstRequest.SourceId,first,f.At(1),category,250,"Daily cleaning","synthetic-ref",schedule)));
        var forged=await Assert.ThrowsAsync<PostgresException>(()=>f.Sql("""
            INSERT INTO sales_expense_request(branch_id,request_id,category_id,shift_id,custody_epoch,terminal_id,requested_by,
              amount_centavos,description,evidence_reference,reason,schedule_revision_id,scheduled_business_date,carried_from_request_id)
            SELECT branch_id,@new,category_id,shift_id,custody_epoch,terminal_id,requested_by,
              amount_centavos,description,evidence_reference,reason,schedule_revision_id,scheduled_business_date,request_id
            FROM sales_expense_request WHERE branch_id=@b AND request_id=@old
            """,("new",Id()),("old",first)));
        Assert.True(forged.SqlState=="P0001",forged.ToString());
        Assert.Contains("Invalid daily expense successor",forged.MessageText,StringComparison.Ordinal);
        await f.Count(1,10000);
        var pending=Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.ClosingDailyExpensesAsync(w,t),f.Manager));
        Assert.Equal(first,pending.RequestId);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(2),null,"Balanced"))));
        await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(2),null,"Balanced",new[]{first})));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_daily_expense_handover WHERE branch_id=@b AND request_id=@id",("id",first)));
        Assert.Equal("HandedOver",(await f.Expenses()).Single(x=>x.RequestId==first).State);
        foreach(var action in new[]{"open","drawer-operation-intent","drawer-operation-complete"})
            await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@id,@actor,@b,'sales',@action)",("id",Id()),("actor",f.ReplacementDriver),("action",action));
        var secondShift=Id();
        var opened=Read<ShiftView>(await f.Call("open",(s,a)=>s.OpenAsync(a,Request(),new(secondShift,f.Drawer,f.Terminal,10000)),f.ReplacementDriver));
        // Simulate a successor shift opening on the next local business day.
        await f.Sql("UPDATE sales_shift SET business_date=@day WHERE branch_id=@b AND shift_id=@shift",("day",f.Day.AddDays(1)),("shift",secondShift));
        var custody=new Custody(secondShift,f.Terminal,opened.Epoch,1);
        var second=Id();var secondRequest=Request();
        await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,secondRequest,new(secondRequest.SourceId,second,custody,category,250,"Daily cleaning","successor-ref",schedule,f.Day)),f.ReplacementDriver);
        Assert.Equal(first,await f.Scalar<Guid>("SELECT carried_from_request_id FROM sales_expense_request WHERE branch_id=@b AND request_id=@id",("id",second)));
        var duplicate=Request();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,duplicate,new(duplicate.SourceId,Id(),custody,category,250,"Daily cleaning","duplicate-ref",schedule,f.Day)),f.ReplacementDriver));
        var approve=Request();var approval=Id();var context=new ApprovalContext();
        await f.Call("approve-cash-operation",(s,a)=>s.DecideExpenseRequestAsync(a,approve,new(approve.SourceId,second,1,approval,true,"Current successor receipt reviewed"),context),f.Manager,approval:context);
        var reason=await f.Scalar<string>("SELECT reason FROM sales_expense_request WHERE branch_id=@b AND request_id=@id",("id",second));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(custody,second,"Expense",250,approval,reason)),f.ReplacementDriver);
        await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,Request(),new(custody with{Version=2},second)),f.ReplacementDriver);
        var afterExecution=Request();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,afterExecution,new(afterExecution.SourceId,Id(),custody with{Version=3},category,250,"Daily cleaning","after-execution",schedule,f.Day)),f.ReplacementDriver));
        var newDay=Request();
        await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,newDay,new(newDay.SourceId,Id(),custody with{Version=3},category,250,"Daily cleaning","new-day-ref",schedule)),f.ReplacementDriver);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND movement_type='Expense'"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='cash_expense'"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_request WHERE branch_id=@b AND category_id=@category AND scheduled_business_date=@day",("category",category),("day",f.Day)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_request WHERE branch_id=@b AND category_id=@category AND scheduled_business_date=@day",("category",category),("day",f.Day.AddDays(1))));
    }
}
#endif
