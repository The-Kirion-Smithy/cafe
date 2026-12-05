#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Replenishment_lead_time_uses_persisted_consumption_without_creating_commitments()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var demand=f.Demand(9,1);await f.Reserve(demand);await f.Consume(new(Id(),demand.OrderId,Day));
        var rev=Id();var policy=new SaveReplenishment(rev,rev,f.Key,null,2,4,true,9,3);
        await f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy,t),"stock_setup");
        await f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy,t),"stock_setup");
        var row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.ReplenishmentAsync(w,50,0,t),"stock_read"));
        Assert.Equal(9m,row.ConsumedQuantity);Assert.Equal(27m,row.LeadTimeDemand);
        Assert.Equal(1m,row.Available);Assert.Equal(26m,row.SuggestedPurchaseQuantity);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_purchase_request WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_replenishment_policy WHERE branch_id=@b"));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy with {ConsumptionWindowDays=null},t),"stock_setup"));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy with {ConsumptionWindowDays=0},t),"stock_setup"));
        var next=Id();await f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy with{SourceId=next,RevisionId=next,ExpectedRevisionId=rev,SupplierLeadTimeDays=null,ConsumptionWindowDays=null},t),"stock_setup");
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.ReplenishmentAsync(w,50,0,t),"stock_read"));
        Assert.Null(row.LeadTimeDemand);Assert.Null(row.ConsumedQuantity);Assert.Equal(3m,row.SuggestedPurchaseQuantity);
    }
    [Fact]
    public async Task Replenishment_uses_available_and_unreceived_orders_with_immutable_policy_revision()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);await f.SeedParties();
        async Task<ReplenishmentRow> Read()=>Assert.Single(await f.Tx("erp",(w,t)=>f.Service.ReplenishmentAsync(w,50,0,t),"stock_read"));
        Assert.Null((await Read()).SuggestedPurchaseQuantity);
        var revision=Id();var policy=new SaveReplenishment(revision,revision,f.Key,null,5.0000000m,12.0000000m,true);
        await f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy,t),"stock_setup");
        var first=await Read();Assert.Equal("low_stock",first.Status);Assert.Equal(12m,first.SuggestedPurchaseQuantity);
        var request=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,8,800);
        await f.Request(request);
        Assert.Equal(8m,(await Read()).PendingRequestQuantity);Assert.Equal(12m,(await Read()).SuggestedPurchaseQuantity);
        await f.Approve(new(Id(),request.RequestId,0));var order=new CreatePurchaseOrder(Id(),Id(),request.RequestId,1,800);await f.Order(order);
        var ordered=await Read();Assert.Equal(8m,ordered.OutstandingOrderQuantity);Assert.Equal(0m,ordered.PendingRequestQuantity);Assert.Equal(4m,ordered.SuggestedPurchaseQuantity);
        await f.ReceivePo(new(Id(),Id(),order.OrderId,2.5m,0,0,Day));
        var partial=await Read();Assert.Equal(2.5m,partial.Available);Assert.Equal(5.5m,partial.OutstandingOrderQuantity);Assert.Equal(4m,partial.SuggestedPurchaseQuantity);
        await f.Reserve(f.Demand(1,1));
        var reserved=await Read();Assert.Equal(2.5m,reserved.OnHand);Assert.Equal(1.5m,reserved.Available);Assert.Equal(5m,reserved.SuggestedPurchaseQuantity);
        var next=Id();await f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy with{SourceId=next,RevisionId=next,ExpectedRevisionId=revision,Enabled=false},t),"stock_setup");
        Assert.Equal("disabled",(await Read()).Status);Assert.Null((await Read()).SuggestedPurchaseQuantity);
        var stale=Id();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveReplenishmentAsync(w,policy with{SourceId=stale,RevisionId=stale},t),"stock_setup"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_replenishment_policy WHERE branch_id=@b"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.ReplenishmentAsync(w,50,0,t),"catalog_read"));
        await f.Run("DELETE FROM branch_grants WHERE \"BranchId\"=@b AND \"ActorId\"=@actor AND \"Feature\"='erp' AND \"Action\"='procurement_read'",("actor",f.Actor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(async()=>await Read());
    }
}
#endif
