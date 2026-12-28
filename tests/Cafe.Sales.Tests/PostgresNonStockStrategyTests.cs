#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Non_stock_service_variant_sells_prepares_and_fulfills_without_inventory_reservation_or_consumption()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g1,@m,@b,'erp','catalog_write'),(@g2,@m,@b,'erp','catalog_read') ON CONFLICT DO NOTHING""",("g1",Id()),("g2",Id()),("m",f.Manager));
        // Deplete all stock balance so a stock-tracked variant would fail checkout.
        await f.Sql("UPDATE erp_stock_balance SET quantity=0,reserved=0,allocated=0,value_centavos=0 WHERE branch_id=@b AND location_id=@l AND item_id=@i",("l",f.Stock.LocationId),("i",f.Stock.ItemId));
        // Setting recipe_driven on a variant with no recipe binding is refused.
        var badRec=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReadWork("erp","catalog_write",(s,w,t)=>new PostgresErpTransactions().PublishVariantStrategyAsync(w,new(badRec,badRec,f.Variant,null,"recipe_driven","No recipe"),t),f.Manager));
        // Publish non_stock_service strategy on variant.
        var stratRev=Id();
        await f.ReadWork("erp","catalog_write",(s,w,t)=>new PostgresErpTransactions().PublishVariantStrategyAsync(w,new(stratRev,stratRev,f.Variant,null,"non_stock_service","Service fee / corkage"),t),f.Manager);
        // Catalog availability now reports available=true & StockStrategy=non_stock_service despite 0 stock!
        var cat=await f.ReadWork("erp","catalog_read",(s,w,t)=>new PostgresErpTransactions().CatalogAsync(w,50,0,t),f.Manager);
        var row=Assert.Single(cat,x=>x.VariantId==f.Variant);
        Assert.Equal("non_stock_service",row.StockStrategy);Assert.True(row.Available);Assert.Equal("available",row.AvailabilityStatus);
        // Full POS lifecycle: confirm -> cash intent -> cash complete -> kitchen ack -> prepare -> ready -> fulfill with ZERO stock reservation/consumption!
        await f.Confirm(2);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_reservation_order WHERE branch_id=@b AND order_id=@sale",("sale",f.SaleId)));
        await f.Intent(20000);
        await f.Complete(new(Id(),"cp19-cash"));
        await f.Ack();
        await f.Prepare(3);
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,new(Id(),"cp19-ready"),new(f.SaleId,4)),f.Kitchen);
        await f.Call("fulfill",(s,a)=>s.FulfillAsync(a,new(Id(),"cp19-fulfill"),new(f.SaleId,5)));
        Assert.Equal("Fulfilled",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b AND sale_id=@sale",("sale",f.SaleId)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b AND subject_id=@sale",("sale",f.SaleId)));
    }
}
#endif
