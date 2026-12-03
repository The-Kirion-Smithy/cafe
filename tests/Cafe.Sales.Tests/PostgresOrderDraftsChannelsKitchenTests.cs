#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System.Text.Json;
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Channel_policies_parked_drafts_and_kitchen_station_routing_enforce_invariants()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id1,@actor,@b,'erp','catalog_write'),(@id2,@actor,@b,'erp','catalog_read'),(@id3,@actor,@b,'sales','kitchen.read'),(@id4,@actor,@b,'sales','delivery-rate-publish'),(@id5,@cashier,@b,'sales','confirm-delivery') ON CONFLICT DO NOTHING""",
            ("id1",Id()),("id2",Id()),("id3",Id()),("id4",Id()),("id5",Id()),("actor",f.Manager),("cashier",f.Cashier));
        // Publish channel policy: Counter & DineIn enabled, Takeout & Delivery disabled, kitchen station BAR.
        var pRev=Id();
        var pub=new PublishChannelPolicy(pRev,f.Variant,pRev,null,true,true,false,false,"bar");
        await f.Exec("erp","catalog_write",(s,a)=>s.PublishChannelPolicyAsync(a,new(pRev,"cp16-p1"),pub),f.Manager);
        Assert.True((await f.Exec("erp","catalog_write",(s,a)=>s.PublishChannelPolicyAsync(a,new(pRev,"cp16-p1"),pub),f.Manager)).Replayed);
        var rateId=Id();
        await f.Call("delivery-rate-publish",(s,a)=>s.PublishDeliveryRateAsync(a,new(Id(),"cp16-r1"),new(rateId,"Standard",500)),f.Manager);
        // Delivery confirmation refuses variant disabled for delivery channel.
        var delSale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,new(Id(),"cp16-del"),new(f.At(1),delSale,new[]{new CartLine(f.Variant,f.Revision,1)},rateId,"Customer","0917","Address"))));
        // Parking a Takeout draft is refused because Takeout is disabled.
        var badDraft=Id();var badSrc=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ParkOrderDraftAsync(a,new(badSrc,"cp16-d0"),new(badSrc,badDraft,null,"Takeout",null,null,new[]{new CartLine(f.Variant,f.Revision,1)}))));
        // Parking a DineIn draft succeeds without reserving stock or creating sales_order.
        var draftId=Id();var parkSrc=Id();
        await f.Call("confirm-cart",(s,a)=>s.ParkOrderDraftAsync(a,new(parkSrc,"cp16-d1"),new(parkSrc,draftId,null,"DineIn","T-04","Less ice",new[]{new CartLine(f.Variant,f.Revision,2)})));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",f.Stock.LocationId),("i",f.Stock.ItemId)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        // Update draft version 0 -> 1; stale version 0 refused.
        var updSrc=Id();
        await f.Call("confirm-cart",(s,a)=>s.ParkOrderDraftAsync(a,new(updSrc,"cp16-d2"),new(updSrc,draftId,0,"DineIn","T-05","Extra hot",new[]{new CartLine(f.Variant,f.Revision,1)})));
        var staleSrc=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ParkOrderDraftAsync(a,new(staleSrc,"cp16-d3"),new(staleSrc,draftId,0,"DineIn","T-06",null,new[]{new CartLine(f.Variant,f.Revision,1)}))));
        // Close (Resume) draft once; second close refused.
        var closeSrc=Id();
        await f.Call("confirm-cart",(s,a)=>s.CloseOrderDraftAsync(a,new(closeSrc,"cp16-d4"),new(closeSrc,draftId,1,"Resumed")));
        var closeAgain=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.CloseOrderDraftAsync(a,new(closeAgain,"cp16-d5"),new(closeAgain,draftId,2,"Cancelled"))));
        // Confirm real counter order -> freezes kitchenStation=BAR in bill_snapshot and routes to BAR station queue.
        await f.Confirm();
        var bill=await f.Scalar<string>("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@b");
        using(var doc=JsonDocument.Parse(bill))
            Assert.Equal("BAR",doc.RootElement.GetProperty("lines")[0].GetProperty("kitchenStation").GetString());
        var barQueue=await f.ReadWork("sales","kitchen.read",(s,w,t)=>s.KitchenStationQueueAsync(w,"bar",50,0,t),f.Manager);
        Assert.Single(barQueue);Assert.Equal("BAR",barQueue[0].Station);
        var hotQueue=await f.ReadWork("sales","kitchen.read",(s,w,t)=>s.KitchenStationQueueAsync(w,"HOT_KITCHEN",50,0,t),f.Manager);
        Assert.Empty(hotQueue);
    }
}
#endif
