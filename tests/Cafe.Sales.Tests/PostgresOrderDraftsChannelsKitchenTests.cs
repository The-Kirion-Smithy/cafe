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

    [Fact]
    public async Task M01_F02_F03_Recipe_driven_drink_routes_to_BAR_deducts_all_ingredients_and_refuses_shortage()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id1,@m,@b,'erp','catalog_write'),(@id2,@m,@b,'erp','catalog_read'),(@id3,@m,@b,'sales','kitchen.read'),(@id4,@m,@b,'erp','stock_setup'),(@id5,@m,@b,'erp','execute') ON CONFLICT DO NOTHING""",
            ("id1",Id()),("id2",Id()),("id3",Id()),("id4",Id()),("id5",Id()),("m",f.Manager));
        // Create 4 real ingredients: Coffee Beans (g), Whole Milk (ml), Syrup (ml), 16oz Cup (each)
        var beans=Id();var milk=Id();var syrup=Id();var cup=Id();
        var loc=f.Stock.LocationId;
        await f.Sql("""
            INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@loc,'Main Bar',true,0) ON CONFLICT DO NOTHING;
            INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES
              (@b,@beans,'Benguet Arabica Beans','g',true,0),
              (@b,@milk,'Fresh Whole Milk','ml',true,0),
              (@b,@syrup,'Condensed Milk Syrup','ml',true,0),
              (@b,@cup,'16oz Cold Cup','each',true,0);
            INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES
              (@b,@loc,@beans,200,0,0,40000,1),
              (@b,@loc,@milk,600,0,0,12000,1),
              (@b,@loc,@syrup,300,0,0,15000,1),
              (@b,@loc,@cup,50,0,0,15000,1);
            """,("beans",beans),("milk",milk),("syrup",syrup),("cup",cup),("loc",loc));
        // Publish immutable recipe: 18g beans, 180ml milk, 30ml syrup, 1 cup per drink (yield 1, inc 1)
        var recipeId=Id();var recipeVer=Id();
        var linesJson=JsonSerializer.Serialize(new object[]{
            new{itemId=beans,quantity=18m},
            new{itemId=milk,quantity=180m},
            new{itemId=syrup,quantity=30m},
            new{itemId=cup,quantity=1m},
        });
        await f.Sql("INSERT INTO erp_recipe_version(branch_id,recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,source_id,actor,created_at) VALUES(@b,@rid,@vid,'Spanish Latte 16oz Recipe',1,1,@lines,@vid,@actor,now())",
            ("rid",recipeId),("vid",recipeVer),("lines",linesJson),("actor",f.Manager));
        // Atomic draft-then-enable variant bound to recipe (anchor = real primary ingredient beans, NO fake packaged item)
        var variantId=Id();var revId=Id();
        await f.Sql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@vid,@rev,'Spanish Latte (16oz Iced)',16500,@loc,@beans,1,true,@rver)",
            ("vid",variantId),("rev",revId),("loc",loc),("beans",beans),("rver",recipeVer));
        var lblRev=Id();
        await f.Exec("erp","catalog_write",(s,a)=>s.PublishMenuLabelAsync(a,new(lblRev,"f03-lbl"),new(lblRev,variantId,lblRev,null,"Spanish Latte","Espresso & Coffee","16oz Iced",null,null)),f.Manager);
        var polRev=Id();
        await f.Exec("erp","catalog_write",(s,a)=>s.PublishChannelPolicyAsync(a,new(polRev,"f03-pol"),new(polRev,variantId,polRev,null,true,true,true,true,"BAR")),f.Manager);

        // Confirm 3 drinks: requires 54g beans, 540ml milk, 90ml syrup, 3 cups (milk left = 60ml < 180ml!)
        var saleId=Id();
        await f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,new(Id(),"f03-sale1"),new(f.At(1),saleId,new[]{new CartLine(variantId,revId,3)})));

        // Verify BAR routing (never UNASSIGNED!)
        var barQ=await f.ReadWork("sales","kitchen.read",(s,w,t)=>s.KitchenStationQueueAsync(w,"BAR",50,0,t),f.Manager);
        var line=Assert.Single(barQ);
        Assert.Equal("BAR",line.Station);
        Assert.Equal(3,line.Quantity);
        Assert.Contains("Spanish Latte",line.Description);
        Assert.Empty(await f.ReadWork("sales","kitchen.read",(s,w,t)=>s.KitchenStationQueueAsync(w,"UNASSIGNED",50,0,t),f.Manager));
        Assert.Empty(await f.ReadWork("sales","kitchen.read",(s,w,t)=>s.KitchenStationQueueAsync(w,"HOT_KITCHEN",50,0,t),f.Manager));

        // Verify exact persisted ingredient reservations
        Assert.Equal(54m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",loc),("i",beans)));
        Assert.Equal(540m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",loc),("i",milk)));
        Assert.Equal(90m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",loc),("i",syrup)));
        Assert.Equal(3m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",loc),("i",cup)));

        // Verify insufficient-stock refusal: 4th drink needs 180ml milk, only 60ml available -> refused atomically!
        var shortSale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,new(Id(),"f03-short"),new(f.At(1),shortSale,new[]{new CartLine(variantId,revId,1)}))));
        Assert.Equal(540m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",loc),("i",milk)));
    }
}
#endif
