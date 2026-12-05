#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Inventory_lot_accepts_undated_inbound_batch()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        var recv=await f.Receive(new(Id(),f.Key,1,100,0,Day));
        var movement=Assert.Single(recv.Effects).MovementId;
        var lot=Id();
        await f.Tx("erp",(w,t)=>f.Service.RecordStockLotAsync(w,new(lot,lot,f.Key,movement,"undated-1",1m,null,null),t),"stock_manage");
        var rows=await f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day,7,false,50,0,t),"stock_read");
        var row=Assert.Single(rows);
        Assert.Equal("UNDATED-1",row.LotCode);
        Assert.Null(row.ManufacturedDate);
        Assert.Null(row.ExpiryDate);
    }

    [Fact]
    public async Task Inventory_lots_enforce_movement_conservation_fefo_order_and_expiry_status()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        var recv=await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var inboundMove=Assert.Single(recv.Effects).MovementId;
        var lotEarly=Id();var lotLate=Id();
        var rec1=new RecordStockLot(lotEarly,lotEarly,f.Key,inboundMove,"batch-a1",6m,Day.AddDays(-2),Day.AddDays(3));
        await f.Tx("erp",(w,t)=>f.Service.RecordStockLotAsync(w,rec1,t),"stock_manage");
        // Exact source replay is idempotent.
        await f.Tx("erp",(w,t)=>f.Service.RecordStockLotAsync(w,rec1,t),"stock_manage");
        await f.Tx("erp",(w,t)=>f.Service.RecordStockLotAsync(w,new(lotLate,lotLate,f.Key,inboundMove,"batch-b2",4m,Day.AddDays(-1),Day.AddDays(20)),t),"stock_manage");
        // Over-allocating the inbound movement fails closed.
        var excess=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordStockLotAsync(w,new(excess,excess,f.Key,inboundMove,"batch-c3",0.000001m,null,Day.AddDays(30)),t),"stock_manage"));
        var fefo=await f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day,7,false,50,0,t),"stock_read");
        Assert.Equal(2,fefo.Count);
        Assert.Equal("BATCH-A1",fefo[0].LotCode);Assert.Equal("expiring_soon",fefo[0].Status);Assert.Equal(3,fefo[0].DaysUntilExpiry);
        Assert.Equal("BATCH-B2",fefo[1].LotCode);Assert.Equal("active",fefo[1].Status);Assert.Equal(20,fefo[1].DaysUntilExpiry);
        // After expiry date, lot reports expired.
        var later=await f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day.AddDays(5),7,false,50,0,t),"stock_read");
        Assert.Equal("expired",later[0].Status);Assert.Equal(-2,later[0].DaysUntilExpiry);
        // Consume 5 units and attribute to early lot.
        var d1=f.Demand(5,1);await f.Reserve(d1);var c1=await f.Consume(new(Id(),d1.OrderId,Day));
        var outMove1=Assert.Single(c1.Effects).MovementId;
        var dep1=Id();
        await f.Tx("erp",(w,t)=>f.Service.RecordLotDepletionAsync(w,new(dep1,dep1,lotEarly,outMove1,"consume",5m,"Order consumption"),t),"stock_manage");
        // Over-depleting outbound movement or inbound movement refused.
        var depBad=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordLotDepletionAsync(w,new(depBad,depBad,lotEarly,outMove1,"consume",1m,"Excess"),t),"stock_manage"));
        var depIn=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordLotDepletionAsync(w,new(depIn,depIn,lotEarly,inboundMove,"consume",1m,"Inbound"),t),"stock_manage"));
        // Deplete final 1 unit against second outbound movement -> depleted.
        var d2=f.Demand(1,3);await f.Reserve(d2);var c2=await f.Consume(new(Id(),d2.OrderId,Day));
        var outMove2=Assert.Single(c2.Effects).MovementId;
        var dep2=Id();
        await f.Tx("erp",(w,t)=>f.Service.RecordLotDepletionAsync(w,new(dep2,dep2,lotEarly,outMove2,"consume",1m,"Final unit"),t),"stock_manage");
        var activeOnly=await f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day,7,false,50,0,t),"stock_read");
        Assert.Single(activeOnly);Assert.Equal("BATCH-B2",activeOnly[0].LotCode);
        var withDepleted=await f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day,7,true,50,0,t),"stock_read");
        Assert.Equal(2,withDepleted.Count);Assert.Equal("depleted",withDepleted[0].Status);Assert.Equal(0m,withDepleted[0].RemainingQuantity);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.StockLotsAsync(w,Day,7,false,50,0,t),"journal_read"));
    }
}
#endif
