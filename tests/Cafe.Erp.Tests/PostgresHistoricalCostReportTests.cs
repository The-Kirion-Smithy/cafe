#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Historical_sale_cost_reads_original_consumption_and_linked_return_without_current_prices()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        await f.Run("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','report.read')""",("id",Id()),("actor",f.Actor));
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var reservation=f.Demand(2,1);
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',1,'{\"total\":2500}'::jsonb)",("sale",reservation.OrderId),("shift",f.Shift));
        await f.Reserve(reservation);var consume=await f.Consume(new(Id(),reservation.OrderId,Day));
        var row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.HistoricalSaleCostsAsync(w,Day,Day,50,0,t),"stock_read"));
        Assert.Equal(2500L,row.OriginalBillCentavos);Assert.Equal(200m,row.ConsumedCostCentavos);
        Assert.Equal("complete_consumption_evidence",row.CostCoverageStatus);
        Assert.Equal(200m,row.NetInventoryCostCentavos);Assert.Equal(0m,row.ReturnedCostCentavos);
        Assert.Equal(consume.Effects[0].MovementId,Assert.Single(row.Components).MovementId);
        await f.Return(new(Id(),consume.Effects[0].MovementId,2,3,Id(),f.Manager,"Returned original issue",Day));
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.HistoricalSaleCostsAsync(w,Day,Day,50,0,t),"stock_read"));
        Assert.Equal(200m,row.ConsumedCostCentavos);Assert.Equal(200m,row.ReturnedCostCentavos);Assert.Equal(0m,row.NetInventoryCostCentavos);
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',1,'{}'::jsonb)",("sale",Id()),("shift",f.Shift));
        var missing=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.HistoricalSaleCostsAsync(w,Day,Day,50,0,t),"stock_read"),r=>r.SaleId!=reservation.OrderId);
        Assert.Null(missing.OriginalBillCentavos);Assert.Null(missing.ConsumedCostCentavos);Assert.Null(missing.NetInventoryCostCentavos);
        Assert.Equal("incomplete_consumption_evidence",missing.CostCoverageStatus);
        await f.Run("""DELETE FROM branch_grants WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='sales' AND "Action"='report.read'""",("actor",f.Actor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.HistoricalSaleCostsAsync(w,Day,Day,50,0,t),"stock_read"));
    }
}
#endif
