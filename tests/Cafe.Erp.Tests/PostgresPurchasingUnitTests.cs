#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Purchasing_units_persist_exact_history_and_existing_order_can_receive_retired_revision()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);await f.SeedParties();
        var revision=Id();var definition=new PublishPurchasingUnit(revision,revision,f.Key.ItemId,f.Supplier,"Bag of 250 g",250);
        await f.Tx("erp",(w,t)=>f.Service.PublishPurchasingUnitAsync(w,definition,t),"stock_setup");
        var request=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,4,101){PurchasingUnitRevisionId=revision};
        await f.Request(request);await f.Approve(new(Id(),request.RequestId,0));
        var order=new CreatePurchaseOrder(Id(),Id(),request.RequestId,1,101);await f.Order(order);
        var retired=new RetirePurchasingUnit(Id(),revision);
        await f.Tx("erp",(w,t)=>f.Service.RetirePurchasingUnitAsync(w,retired,t),"stock_setup");
        await f.Request(request); // Semantic replay before current-definition validation.
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Request(request with{SourceId=Id(),RequestId=Id()}));
        var receipt=new ReceivePurchaseOrder(Id(),Id(),order.OrderId,1.5m,0,0,Day){PurchasingUnitRevisionId=revision};
        await f.ReceivePo(receipt);await f.ReceivePo(receipt);
        await f.ReceivePo(new(Id(),Id(),order.OrderId,2.5m,1,1,Day){PurchasingUnitRevisionId=revision});
        Assert.Equal(1000m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(101L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        var history=await f.Tx("erp",(w,t)=>f.Service.PurchasingUnitUsesAsync(w,100,0,t),"procurement_read");
        Assert.Equal(4,history.Count);Assert.Equal(2,history.Count(x=>x.Kind=="receipt"));
        Assert.Equal(375m,Assert.Single(history,x=>x.DocumentId==receipt.ReceiptId).BaseQuantity);
        Assert.Equal(1.5m,Assert.Single(history,x=>x.DocumentId==receipt.ReceiptId).EnteredQuantity);
        Assert.True(Assert.Single(await f.Tx("erp",(w,t)=>f.Service.PurchasingUnitsAsync(w,50,0,t),"stock_read")).Retired);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.PurchasingUnitsAsync(w,50,0,t),"catalog_read"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Request(request with{SourceId=Id(),RequestId=Id(),Quantity=0.000001m}));
    }
}
#endif
