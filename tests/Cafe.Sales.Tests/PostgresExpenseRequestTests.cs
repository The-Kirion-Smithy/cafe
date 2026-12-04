#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Cafe.Api.Platform;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Expense_request_approval_is_not_cash_and_original_execution_posts_once()
    {
        await using var f=await Fixture.Create();await f.Open();
        var category=Id();var categoryRequest=new SalesRequest(category,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseCategoryAsync(a,categoryRequest,new(category,category,"Supplies")),f.Manager);
        foreach(var (scope,limit) in new[]{("Daily",1000L),("Shift",500L)})
        {
            var revision=Id();var requestPolicy=new SalesRequest(revision,Id().ToString("N"));
            await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseAllowanceAsync(a,requestPolicy,new(revision,revision,category,scope,null,limit,true,"Synthetic spending limit")),f.Manager);
        }
        var request=Request();var expense=Id();
        var submit=new SubmitExpenseRequest(request.SourceId,expense,f.At(1),category,250,"Cleaning supplies","synthetic-receipt");
        await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,request,submit));
        Assert.True((await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,request,submit))).Replayed);
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','approve-cash-operation')""",("id",Id()),("actor",f.Cashier));
        var self=Request();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve-cash-operation",(s,a)=>s.DecideExpenseRequestAsync(a,self,new(self.SourceId,expense,1,Id(),true,"Self"),new())));
        var decision=Request();var approval=Id();var context=new ApprovalContext();
        var approve=new DecideExpenseRequest(decision.SourceId,expense,1,approval,true,"Receipt checked");
        await f.Call("approve-cash-operation",(s,a)=>s.DecideExpenseRequestAsync(a,decision,approve,context),f.Manager,approval:context);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='cash_expense'"));
        Assert.Equal("Approved",Assert.Single(await f.Expenses()).State);
        var reason=await f.Scalar<string>("SELECT reason FROM sales_expense_request WHERE branch_id=@b AND request_id=@id",("id",expense));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),expense,"Expense",251,approval,reason))));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),expense,"Expense",250,approval,reason)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        var completion=Request();
        Task<MutationOutcome> Finish()=>f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,completion,new(f.At(2),expense)));
        Assert.NotNull(Read<DrawerOperationView>(await Finish()).JournalId);Assert.True((await Finish()).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND source_id=@id AND amount_centavos=250 AND direction=-1",("id",expense)));
        Assert.Equal(250m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Expense)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b"));

        var rejectId=Id();var r=Request();await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,r,submit with{SourceId=r.SourceId,RequestId=rejectId,Custody=f.At(3)}));
        var reject=Request();await f.Call("approve-cash-operation",(s,a)=>s.DecideExpenseRequestAsync(a,reject,new(reject.SourceId,rejectId,3,null,false,"Unsupported expense"),new()),f.Manager);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(3),rejectId,"Expense",250,approval,reason))));
        var withdrawn=Id();var w=Request();await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,w,submit with{SourceId=w.SourceId,RequestId=withdrawn,Custody=f.At(3)}));
        var withdraw=Request();await f.Call("drawer-operation-complete",(s,a)=>s.WithdrawExpenseRequestAsync(a,withdraw,new(withdraw.SourceId,withdrawn,f.At(3),"No longer required")));
        Assert.Equal("Executed",(await f.Expenses()).Single(x=>x.RequestId==expense).State);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_decision WHERE branch_id=@b AND kind='Rejected'"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_decision WHERE branch_id=@b AND kind='Withdrawn'"));
    }
    [Fact]
    public async Task Expense_allowances_reserve_daily_and_shift_capacity_without_posting_cash()
    {
        await using var f=await Fixture.Create();await f.Open();
        var category=Id();var categoryRequest=new SalesRequest(category,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseCategoryAsync(a,categoryRequest,new(category,category,"Supplies")),f.Manager);
        async Task Policy(string scope,long limit,Guid? prior=null)
        {
            var rev=Id();var r=new SalesRequest(rev,Id().ToString("N"));
            await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseAllowanceAsync(a,r,new(rev,rev,category,scope,prior,limit,true,"Owner limit")),f.Manager);
        }
        async Task<Guid> Submit(long amount)
        {
            var request=Request();var expense=Id();
            await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,request,new(request.SourceId,expense,f.At(1),category,amount,"Supplies","synthetic-receipt")));
            return expense;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(1));
        await Policy("Daily",400);await Policy("Shift",300);
        var first=await Submit(250);
        Assert.Equal(2, (await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.ExpenseAllowancesAsync(w,t),f.Manager)).Count);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(60));
        var reject=Request();await f.Call("approve-cash-operation",(s,a)=>s.DecideExpenseRequestAsync(a,reject,new(reject.SourceId,first,1,null,false,"Not needed"),new()),f.Manager);
        await Submit(300);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(1));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='cash_expense'"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_request WHERE branch_id=@b"));
    }
    [Fact]
    public async Task Daily_schedule_is_unique_per_branch_day_and_stays_an_explicit_request()
    {
        await using var f=await Fixture.Create();await f.Open();
        var category=Id();var categoryRequest=new SalesRequest(category,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseCategoryAsync(a,categoryRequest,new(category,category,"Daily supplies")),f.Manager);
        foreach(var scope in new[]{"Daily","Shift"})
        {
            var rev=Id();var policyRequest=new SalesRequest(rev,Id().ToString("N"));
            await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseAllowanceAsync(a,policyRequest,new(rev,rev,category,scope,null,1000,true,"Synthetic cap")),f.Manager);
        }
        var scheduleId=Id();var scheduleRequest=new SalesRequest(scheduleId,Id().ToString("N"));
        var schedule=new PublishDailyExpenseSchedule(scheduleId,scheduleId,category,null,250,"Daily cleaning",true,"Owner daily list");
        await f.Call("approve-cash-operation",(s,a)=>s.PublishDailyExpenseScheduleAsync(a,scheduleRequest,schedule),f.Manager);
        Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.DailyExpenseSchedulesAsync(w,t),f.Manager));
        async Task<MutationOutcome> Submit(Guid revision,long amount,string description)
        {
            var request=Request();return await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,request,new(request.SourceId,Id(),f.At(1),category,amount,description,"synthetic-receipt",revision)));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(scheduleId,251,"Daily cleaning"));
        var first=await Submit(scheduleId,250,"Daily cleaning");
        Assert.True(Read<System.Text.Json.JsonElement>(first).TryGetProperty("requestId",out _));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(scheduleId,250,"Daily cleaning"));
        var next=Id();var nextRequest=new SalesRequest(next,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishDailyExpenseScheduleAsync(a,nextRequest,schedule with{SourceId=next,RevisionId=next,ExpectedRevisionId=scheduleId}),f.Manager);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(next,250,"Daily cleaning"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_request WHERE branch_id=@b AND schedule_revision_id IS NOT NULL"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
    }
    [Fact]
    public async Task Optional_transaction_limit_restricts_each_expense_without_replacing_daily_and_shift_caps()
    {
        await using var f=await Fixture.Create();await f.Open();
        var category=Id();var categoryRequest=new SalesRequest(category,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseCategoryAsync(a,categoryRequest,new(category,category,"Daily supplies")),f.Manager);
        foreach(var (scope,limit) in new[]{("Daily",500L),("Shift",500L),("Transaction",200L)})
        {
            var rev=Id();var r=new SalesRequest(rev,Id().ToString("N"));
            await f.Call("approve-cash-operation",(s,a)=>s.PublishExpenseAllowanceAsync(a,r,new(rev,rev,category,scope,null,limit,true,"Owner limit")),f.Manager);
        }
        async Task Submit(long amount)
        {
            var r=Request();await f.Call("drawer-operation-complete",(s,a)=>s.SubmitExpenseRequestAsync(a,r,new(r.SourceId,Id(),f.At(1),category,amount,"Supplies","synthetic-receipt")));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(201));
        await Submit(200);await Submit(200);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Submit(101));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM sales_expense_request WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
    }
}
#endif
