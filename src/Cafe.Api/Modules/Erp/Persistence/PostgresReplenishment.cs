using Cafe.Api.Platform;
using System.Text.Json.Serialization;
namespace Cafe.Api.Modules.Erp;
public sealed record SaveReplenishment(Guid SourceId,Guid RevisionId,StockKey Key,Guid? ExpectedRevisionId,decimal ReorderQuantity,decimal TargetQuantity,bool Enabled,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? SupplierLeadTimeDays=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? ConsumptionWindowDays=null);
public sealed record ReplenishmentRow(Guid LocationId,Guid ItemId,string? LocationName,string? ItemName,string? BaseUnit,Guid? RevisionId,decimal? ReorderQuantity,decimal? TargetQuantity,bool? Enabled,decimal OnHand,decimal Reserved,decimal Allocated,decimal Available,decimal OutstandingOrderQuantity,decimal PendingRequestQuantity,decimal? SuggestedPurchaseQuantity,string Status,
    int? SupplierLeadTimeDays=null,int? ConsumptionWindowDays=null,decimal? ConsumedQuantity=null,decimal? LeadTimeDemand=null);
public sealed partial class PostgresErpTransactions
{
    private static void ReplenishmentEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Replenishment policy requires development/qualification profile");
#endif
    }
    public Task<ErpResult> SaveReplenishmentAsync(PlatformWork w,SaveReplenishment c,CancellationToken ct)
    {
        ReplenishmentEnabled();Scope(w,"stock_setup");Key(c.Key);Required(c.RevisionId);
        if(c.SupplierLeadTimeDays.HasValue!=c.ConsumptionWindowDays.HasValue || c.SupplierLeadTimeDays is <0 or >3650 || c.ConsumptionWindowDays is <1 or >3650)
            throw new ArgumentException("Configure both supplier lead time (0–3650 days) and consumption window (1–3650 days), or neither");
        if(c.SourceId!=c.RevisionId||c.ReorderQuantity<0||c.TargetQuantity<c.ReorderQuantity||c.TargetQuantity>=1000000000000000000m||decimal.Round(c.ReorderQuantity,6)!=c.ReorderQuantity||decimal.Round(c.TargetQuantity,6)!=c.TargetQuantity)
            throw new ArgumentException("Source-bound revision and exact base-unit thresholds required");
        c=c with{ReorderQuantity=c.ReorderQuantity==0?0:Quantity(c.ReorderQuantity),TargetQuantity=c.TargetQuantity==0?0:Quantity(c.TargetQuantity)};
        return Execute(w,"proc_replenishment_policy",c.SourceId,c,async s=>{
            await s.One("SELECT b.version FROM erp_stock_balance b JOIN erp_item i USING(branch_id,item_id) JOIN erp_location l USING(branch_id,location_id) WHERE b.branch_id=@branch AND b.location_id=@location AND b.item_id=@item AND i.active AND l.active FOR UPDATE OF b",r=>r.GetInt64(0),("location",c.Key.LocationId),("item",c.Key.ItemId));
            var prior=await s.Read("SELECT revision_id FROM erp_replenishment_policy p WHERE p.branch_id=@branch AND p.location_id=@location AND p.item_id=@item AND NOT EXISTS(SELECT 1 FROM erp_replenishment_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("location",c.Key.LocationId),("item",c.Key.ItemId));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Replenishment revision changed");
            await s.Changed("INSERT INTO erp_replenishment_policy(branch_id,revision_id,location_id,item_id,prior_revision_id,reorder_quantity,target_quantity,enabled,actor,supplier_lead_time_days,consumption_window_days) VALUES(@branch,@id,@location,@item,@prior,@reorder,@target,@enabled,@actor,NULLIF(@lead,-1),NULLIF(@window,-1))",("id",c.RevisionId),("location",c.Key.LocationId),("item",c.Key.ItemId),("prior",c.ExpectedRevisionId),("reorder",c.ReorderQuantity),("target",c.TargetQuantity),("enabled",c.Enabled),("actor",s.Actor),("lead",c.SupplierLeadTimeDays??-1),("window",c.ConsumptionWindowDays??-1));
            return Document();
        },ct);
    }
    public async Task<List<ReplenishmentRow>> ReplenishmentAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        ReplenishmentEnabled();Scope(w,"stock_read");var s=new Sql(w,ct);
        if(await s.Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"erp","procurement_read",ct) is null)throw new UnauthorizedAccessException();
        return await s.Read("""
            SELECT b.location_id,b.item_id,l.name,i.name,i.base_unit,p.revision_id,p.reorder_quantity,p.target_quantity,p.enabled,
              b.quantity,b.reserved,b.allocated,b.quantity-b.reserved-b.allocated,
              COALESCE(o.quantity,0),COALESCE(q.quantity,0),
              CASE WHEN p.enabled AND i.active AND l.active THEN CASE WHEN b.quantity-b.reserved-b.allocated<=greatest(p.reorder_quantity,d.demand)
                THEN greatest(0,greatest(p.target_quantity,d.demand)-(b.quantity-b.reserved-b.allocated)-COALESCE(o.quantity,0)) ELSE 0 END ELSE NULL END,
              CASE WHEN p.revision_id IS NULL THEN 'unconfigured' WHEN NOT p.enabled THEN 'disabled'
                WHEN NOT COALESCE(i.active,false) OR NOT COALESCE(l.active,false) THEN 'inactive_configuration'
                WHEN b.quantity-b.reserved-b.allocated<=greatest(p.reorder_quantity,d.demand) THEN 'low_stock' ELSE 'sufficient' END,
              p.supplier_lead_time_days,p.consumption_window_days,
              CASE WHEN p.consumption_window_days IS NOT NULL THEN c.quantity END,d.demand
            FROM erp_stock_balance b LEFT JOIN erp_item i USING(branch_id,item_id) LEFT JOIN erp_location l USING(branch_id,location_id)
            LEFT JOIN erp_replenishment_policy p ON p.branch_id=b.branch_id AND p.location_id=b.location_id AND p.item_id=b.item_id
              AND NOT EXISTS(SELECT 1 FROM erp_replenishment_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            LEFT JOIN LATERAL(SELECT sum(greatest(0,ordered_qty-received_qty)) quantity FROM erp_purchase_order o WHERE o.branch_id=b.branch_id AND o.location_id=b.location_id AND o.item_id=b.item_id) o ON true
            LEFT JOIN LATERAL(SELECT sum(quantity) quantity FROM erp_purchase_request q WHERE q.branch_id=b.branch_id AND q.location_id=b.location_id AND q.item_id=b.item_id AND q.state IN ('requested','approved')) q ON true
            LEFT JOIN LATERAL(SELECT COALESCE(sum(-m.quantity_delta),0) quantity FROM erp_stock_movement m
              WHERE m.branch_id=b.branch_id AND m.location_id=b.location_id AND m.item_id=b.item_id AND m.effect_kind='consume'
                AND m.occurred_at>=transaction_timestamp()-make_interval(days=>p.consumption_window_days)
                AND m.occurred_at<=transaction_timestamp()) c ON true
            LEFT JOIN LATERAL(SELECT ceil(c.quantity*p.supplier_lead_time_days/p.consumption_window_days*1000000)/1000000 demand) d ON true
            WHERE b.branch_id=@branch ORDER BY b.location_id,b.item_id LIMIT @limit OFFSET @offset
            """,r=>new ReplenishmentRow(r.GetGuid(0),r.GetGuid(1),r.IsDBNull(2)?null:r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),NullableGuid(r,5),r.IsDBNull(6)?null:r.GetDecimal(6),r.IsDBNull(7)?null:r.GetDecimal(7),r.IsDBNull(8)?null:r.GetBoolean(8),r.GetDecimal(9),r.GetDecimal(10),r.GetDecimal(11),r.GetDecimal(12),r.GetDecimal(13),r.GetDecimal(14),r.IsDBNull(15)?null:r.GetDecimal(15),r.GetString(16),r.IsDBNull(17)?null:r.GetInt32(17),r.IsDBNull(18)?null:r.GetInt32(18),r.IsDBNull(19)?null:r.GetDecimal(19),r.IsDBNull(20)?null:r.GetDecimal(20)),Page(limit,offset));
    }
}
