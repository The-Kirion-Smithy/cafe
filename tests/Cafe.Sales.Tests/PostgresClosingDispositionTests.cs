#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Full_turnover_close_requires_applied_drop_and_independent_recipient_ack()
    {
        await using var f=await Fixture.Create();await f.Open();
        var revision=Id();var policyRequest=new SalesRequest(revision,Id().ToString("N"));
        await f.Call("approve-cash-operation",(s,a)=>s.PublishClosingDispositionPolicyAsync(a,policyRequest,new(revision,revision,f.Drawer,null,true,"Full turnover to manager")),f.Manager);
        Assert.Equal("FullTurnover",Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.ClosingDispositionPoliciesAsync(w,t),f.Manager)).Mode);
        var op=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,op,"Drop",10000,approval,"Full shift turnover"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),op,"Drop",10000,approval,"Full shift turnover")));
        await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,Request(),new(f.At(2),op)));
        await f.Count(3,0);
        var queued=Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.ClosingDropQueueAsync(w,t),f.Manager));
        Assert.Equal(op,queued.OperationId);Assert.False(queued.Acknowledged);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"Full turnover"))));
        await f.RefuseSql("Full turnover disposition incomplete","INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by,disposition_policy_revision_id) VALUES(@b,@shift,4,now(),NULL,@policy)",("shift",f.ShiftId),("policy",revision));
        await f.RefuseSql("Invalid independent recipient acknowledgment","INSERT INTO sales_drop_recipient_ack(branch_id,ack_id,shift_id,operation_id,count_version,amount_centavos,recipient_actor,evidence_reference) VALUES(@b,@ack,@shift,@op,4,10000,@cashier,'Forged self receipt')",("ack",Id()),("shift",f.ShiftId),("op",op),("cashier",f.Cashier));
        var ack=Id();var ackRequest=new SalesRequest(ack,Id().ToString("N"));
        var command=new AcknowledgeDropRecipient(ack,ack,f.ShiftId,4,op,"Received 100.00 in vault");
        await f.Call("approve-cash-operation",(s,a)=>s.AcknowledgeDropRecipientAsync(a,ackRequest,command),f.Manager);
        Assert.True((await f.Call("approve-cash-operation",(s,a)=>s.AcknowledgeDropRecipientAsync(a,ackRequest,command),f.Manager)).Replayed);
        Assert.True(Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.ClosingDropQueueAsync(w,t),f.Manager)).Acknowledged);
        await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"Full turnover")));
        Assert.Equal(revision,await f.Scalar<Guid>("SELECT disposition_policy_revision_id FROM sales_close WHERE branch_id=@b AND shift_id=@shift",("shift",f.ShiftId)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='drawer_drop'"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_drop_recipient_ack WHERE branch_id=@b AND operation_id=@op AND amount_centavos=10000",("op",op)));
    }
}
#endif
