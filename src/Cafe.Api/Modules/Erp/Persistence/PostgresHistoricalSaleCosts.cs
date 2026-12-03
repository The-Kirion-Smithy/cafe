using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record HistoricalConsumptionLine(Guid MovementId,Guid LocationId,Guid ItemId,decimal ConsumedQuantity,
    decimal CostCentavos,decimal ReturnedCostCentavos,Guid? JournalId,DateOnly? JournalBusinessDate,bool JournalEvidenceValid);
public sealed record HistoricalSaleCost(Guid SaleId,string State,DateOnly SaleBusinessDate,long? OriginalBillCentavos,
    string CostCoverageStatus,decimal? ConsumedCostCentavos,decimal? ReturnedCostCentavos,decimal? NetInventoryCostCentavos,
    IReadOnlyList<HistoricalConsumptionLine> Components)
{
    public string Basis=>"immutable_consumption_and_linked_returns_by_sale_shift_date";
    public string Limitation=>"Original bill is not net revenue. Inventory cost is not complete business expense or profit; no current prices, recipe or account mapping inferred.";
}

public sealed partial class PostgresErpTransactions
{
    public async Task<List<HistoricalSaleCost>> HistoricalSaleCostsAsync(PlatformWork w,DateOnly from,DateOnly through,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");ReportDates(from,through);var s=new Sql(w,ct);
        if(await s.Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"sales","report.read",ct) is null)
            throw new UnauthorizedAccessException("Historical sales cost requires sales report and stock valuation access");
        var orders=await s.Read("""
            SELECT o.sale_id,o.state,sh.business_date,
                CASE WHEN jsonb_typeof(o.bill_snapshot->'total')='number' THEN
                    CASE WHEN (o.bill_snapshot->>'total')::numeric BETWEEN 1 AND 9223372036854775807
                        AND trunc((o.bill_snapshot->>'total')::numeric)=(o.bill_snapshot->>'total')::numeric
                    THEN (o.bill_snapshot->>'total')::bigint END END,ro.state
            FROM sales_order o JOIN sales_shift sh USING(branch_id,shift_id)
            LEFT JOIN erp_reservation_order ro ON ro.branch_id=o.branch_id AND ro.order_id=o.sale_id
            WHERE o.branch_id=@branch AND sh.business_date BETWEEN @from AND @through
            ORDER BY sh.business_date,o.sale_id LIMIT @limit OFFSET @offset
            """,r=>(Id:r.GetGuid(0),State:r.GetString(1),Day:Day(r,2),Bill:r.IsDBNull(3)?(long?)null:r.GetInt64(3),Reservation:r.IsDBNull(4)?null:r.GetString(4)),
            Page(limit,offset).Concat(new (string,object?)[]{("from",from),("through",through)}).ToArray());
        var report=new List<HistoricalSaleCost>();
        foreach(var order in orders)report.Add(await EvaluateOrderCostAsync(s,order.Id,order.State,order.Day,order.Bill,order.Reservation));
        return report;
    }
    private async Task<HistoricalSaleCost> EvaluateOrderCostAsync(Sql s,Guid orderId,string state,DateOnly day,long? bill,string? reservation)
    {
        var reserved=await s.Read("SELECT location_id,item_id,quantity,consumed,released FROM erp_stock_reservation WHERE branch_id=@branch AND order_id=@id",
            r=>(Location:r.GetGuid(0),Item:r.GetGuid(1),Quantity:r.GetDecimal(2),Consumed:r.GetDecimal(3),Released:r.GetDecimal(4)),("id",orderId));
        var components=await s.Read("""
            SELECT m.movement_id,m.location_id,m.item_id,-m.quantity_delta,-m.value_delta_centavos::numeric,
                COALESCE((SELECT sum(r.value_delta_centavos) FROM erp_stock_movement r WHERE r.branch_id=m.branch_id
                    AND r.original_movement_id=m.movement_id AND r.effect_kind='return'),0),m.journal_id,j.business_date,
                CASE WHEN m.value_delta_centavos=0 THEN m.journal_id IS NULL ELSE j.journal_id IS NOT NULL
                    AND j.source_event_id=m.event_source AND j.subject_id=m.subject_id AND j.posting_type='cost_of_goods' END
            FROM erp_stock_movement m LEFT JOIN erp_journal j USING(branch_id,journal_id)
            WHERE m.branch_id=@branch AND m.subject_id=@id AND m.effect_kind='consume'
            ORDER BY m.location_id,m.item_id,m.movement_id
            """,r=>new HistoricalConsumptionLine(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetDecimal(3),r.GetDecimal(4),r.GetDecimal(5),NullableGuid(r,6),r.IsDBNull(7)?null:Day(r,7),r.GetBoolean(8)),("id",orderId));
        var complete=reservation=="consumed"&&reserved.Count>0&&components.Count==reserved.Count&&
            reserved.All(r=>r.Quantity==r.Consumed&&r.Released==0&&components.Count(m=>m.LocationId==r.Location&&m.ItemId==r.Item&&m.ConsumedQuantity==r.Quantity)==1)&&
            components.All(m=>m.JournalEvidenceValid&&m.CostCentavos>=0&&m.ReturnedCostCentavos>=0&&m.ReturnedCostCentavos<=m.CostCentavos);
        foreach(var group in components.Where(x=>x.JournalId.HasValue).GroupBy(x=>x.JournalId))
            complete&=await s.One("SELECT count(*)=2 AND count(*) FILTER(WHERE debit_centavos>0)=1 AND count(*) FILTER(WHERE credit_centavos>0)=1 AND sum(debit_centavos)=@amount AND sum(credit_centavos)=@amount FROM erp_journal_line WHERE branch_id=@branch AND journal_id=@id",
                r=>r.GetBoolean(0),("id",group.Key),("amount",group.Sum(x=>x.CostCentavos)));
        decimal? cost=complete?components.Sum(x=>x.CostCentavos):null;
        decimal? returned=complete?components.Sum(x=>x.ReturnedCostCentavos):null;
        return new(orderId,state,day,bill,complete?"complete_consumption_evidence":"incomplete_consumption_evidence",cost,returned,cost-returned,components);
    }
}
