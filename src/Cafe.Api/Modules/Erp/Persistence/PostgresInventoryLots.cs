using System.Text;
using System.Text.RegularExpressions;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record RecordStockLot(Guid SourceId,Guid LotId,StockKey Key,Guid MovementId,string LotCode,decimal Quantity,DateOnly? ManufacturedDate,DateOnly? ExpiryDate);
public sealed record RecordLotDepletion(Guid SourceId,Guid DepletionId,Guid LotId,Guid MovementId,string Kind,decimal Quantity,string Reason);
public sealed record StockLotRow(Guid LotId,Guid LocationId,Guid ItemId,string? LocationName,string? ItemName,string? BaseUnit,Guid MovementId,string LotCode,
    decimal InitialQuantity,decimal DepletedQuantity,decimal RemainingQuantity,DateOnly? ManufacturedDate,DateOnly? ExpiryDate,int? DaysUntilExpiry,string Status);

public sealed partial class PostgresErpTransactions
{
    private static void InventoryLotsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Inventory lot/expiry tracking requires development/qualification profile");
#endif
    }
    private static string NormalizeLotCode(string code)
    {
        if(string.IsNullOrWhiteSpace(code))throw new ArgumentException("Lot code required");
        var v=code.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(!Regex.IsMatch(v,"\\A[A-Z0-9._:/-]{1,64}\\z",RegexOptions.CultureInvariant))
            throw new ArgumentException("Lot code requires 1-64 ASCII letters, digits or . _ : / -");
        return v;
    }

    public Task<ErpResult> RecordStockLotAsync(PlatformWork w,RecordStockLot c,CancellationToken ct)
    {
        InventoryLotsEnabled();Scope(w,"stock_manage");Key(c.Key);Required(c.LotId);Required(c.MovementId);
        if(c.SourceId!=c.LotId)throw new ArgumentException("Source-bound lot identity required");
        if(c.ManufacturedDate is DateOnly mfg&&(mfg==DateOnly.MinValue||mfg==DateOnly.MaxValue))throw new ArgumentException("Valid manufactured date required");
        if(c.ExpiryDate is DateOnly exp&&(exp==DateOnly.MinValue||exp==DateOnly.MaxValue))throw new ArgumentException("Valid expiry date required");
        if(c.ManufacturedDate is DateOnly m&&c.ExpiryDate is DateOnly e&&e<m)throw new ArgumentException("Expiry date cannot precede manufactured date");
        c=c with{LotCode=NormalizeLotCode(c.LotCode),Quantity=Quantity(c.Quantity)};
        return Execute(w,"proc_stock_lot_record",c.SourceId,c,async s=>{
            await s.One("SELECT b.version FROM erp_stock_balance b JOIN erp_item i USING(branch_id,item_id) JOIN erp_location l USING(branch_id,location_id) WHERE b.branch_id=@branch AND b.location_id=@location AND b.item_id=@item AND i.active AND l.active FOR UPDATE OF b",
                r=>r.GetInt64(0),("location",c.Key.LocationId),("item",c.Key.ItemId));
            var delta=await s.One("SELECT quantity_delta FROM erp_stock_movement WHERE branch_id=@branch AND movement_id=@mv AND location_id=@location AND item_id=@item",
                r=>r.GetDecimal(0),("mv",c.MovementId),("location",c.Key.LocationId),("item",c.Key.ItemId));
            if(delta<=0)throw new InvalidOperationException("Lot must link to a positive inbound stock movement");
            var allocated=await s.One("SELECT COALESCE(sum(initial_quantity),0) FROM erp_stock_lot WHERE branch_id=@branch AND movement_id=@mv",r=>r.GetDecimal(0),("mv",c.MovementId));
            if(allocated+c.Quantity>delta)throw new InvalidOperationException("Lot quantities cannot exceed inbound movement quantity");
            await s.Changed("INSERT INTO erp_stock_lot(branch_id,lot_id,location_id,item_id,movement_id,lot_code,initial_quantity,manufactured_date,expiry_date,source_id,actor) VALUES(@branch,@lot,@location,@item,@mv,@code,@qty,(@mfg::text)::date,(@exp::text)::date,@source,@actor)",
                ("lot",c.LotId),("location",c.Key.LocationId),("item",c.Key.ItemId),("mv",c.MovementId),("code",c.LotCode),("qty",c.Quantity),("mfg",c.ManufacturedDate),("exp",c.ExpiryDate),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public Task<ErpResult> RecordLotDepletionAsync(PlatformWork w,RecordLotDepletion c,CancellationToken ct)
    {
        InventoryLotsEnabled();Scope(w,"stock_manage");Required(c.DepletionId);Required(c.LotId);Required(c.MovementId);
        if(c.SourceId!=c.DepletionId)throw new ArgumentException("Source-bound depletion identity required");
        if(c.Kind is not ("consume" or "waste" or "return" or "transfer" or "adjustment"))throw new ArgumentException("Valid depletion kind required");
        c=c with{Quantity=Quantity(c.Quantity),Reason=Label(c.Reason)};
        return Execute(w,"proc_stock_lot_deplete",c.SourceId,c,async s=>{
            var lot=await s.One("SELECT location_id,item_id,initial_quantity FROM erp_stock_lot WHERE branch_id=@branch AND lot_id=@lot",
                r=>(Location:r.GetGuid(0),Item:r.GetGuid(1),Initial:r.GetDecimal(2)),("lot",c.LotId));
            await s.One("SELECT version FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@location AND item_id=@item FOR UPDATE",
                r=>r.GetInt64(0),("location",lot.Location),("item",lot.Item));
            var delta=await s.One("SELECT quantity_delta FROM erp_stock_movement WHERE branch_id=@branch AND movement_id=@mv AND location_id=@location AND item_id=@item",
                r=>r.GetDecimal(0),("mv",c.MovementId),("location",lot.Location),("item",lot.Item));
            if(delta>=0)throw new InvalidOperationException("Lot depletion must link to a negative outbound stock movement");
            var usedLot=await s.One("SELECT COALESCE(sum(quantity),0) FROM erp_stock_lot_depletion WHERE branch_id=@branch AND lot_id=@lot",r=>r.GetDecimal(0),("lot",c.LotId));
            if(usedLot+c.Quantity>lot.Initial)throw new InvalidOperationException("Depletion exceeds remaining lot quantity");
            var usedMovement=await s.One("SELECT COALESCE(sum(quantity),0) FROM erp_stock_lot_depletion WHERE branch_id=@branch AND movement_id=@mv",r=>r.GetDecimal(0),("mv",c.MovementId));
            if(usedMovement+c.Quantity>-delta)throw new InvalidOperationException("Depletion exceeds outbound movement quantity");
            await s.Changed("INSERT INTO erp_stock_lot_depletion(branch_id,depletion_id,lot_id,movement_id,kind,quantity,reason,source_id,actor) VALUES(@branch,@id,@lot,@mv,@kind,@qty,@reason,@source,@actor)",
                ("id",c.DepletionId),("lot",c.LotId),("mv",c.MovementId),("kind",c.Kind),("qty",c.Quantity),("reason",c.Reason),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public async Task<List<StockLotRow>> StockLotsAsync(PlatformWork w,DateOnly asOf,int expiringWithinDays,bool includeDepleted,int limit,int offset,CancellationToken ct)
    {
        InventoryLotsEnabled();Scope(w,"stock_read");
        if(asOf==DateOnly.MinValue||asOf==DateOnly.MaxValue)throw new ArgumentException("Valid as-of business date required");
        if(expiringWithinDays is <0 or >3650)throw new ArgumentException("Valid expiry horizon required");
        var cutoff=asOf.AddDays(expiringWithinDays);
        var args=Page(limit,offset).Concat(new (string,object?)[]{("day",asOf),("cutoff",cutoff),("includeDepleted",includeDepleted)}).ToArray();
        return await new Sql(w,ct).Read("""
            WITH lots AS (
              SELECT lt.lot_id,lt.location_id,lt.item_id,l.name loc_name,i.name item_name,i.base_unit,lt.movement_id,lt.lot_code,
                lt.initial_quantity,COALESCE((SELECT sum(d.quantity) FROM erp_stock_lot_depletion d WHERE d.branch_id=lt.branch_id AND d.lot_id=lt.lot_id),0) depleted,
                lt.manufactured_date,lt.expiry_date,lt.created_at
              FROM erp_stock_lot lt LEFT JOIN erp_location l USING(branch_id,location_id) LEFT JOIN erp_item i USING(branch_id,item_id)
              WHERE lt.branch_id=@branch
            )
            SELECT lot_id,location_id,item_id,loc_name,item_name,base_unit,movement_id,lot_code,initial_quantity,depleted,initial_quantity-depleted,
              manufactured_date,expiry_date,CASE WHEN expiry_date IS NULL THEN NULL ELSE (expiry_date-@day)::int END,
              CASE WHEN initial_quantity-depleted<=0 THEN 'depleted'
                WHEN expiry_date IS NULL THEN 'no_expiry'
                WHEN expiry_date<@day THEN 'expired'
                WHEN expiry_date<=@cutoff THEN 'expiring_soon'
                ELSE 'active' END
            FROM lots WHERE @includeDepleted OR initial_quantity-depleted>0
            ORDER BY expiry_date ASC NULLS LAST,created_at ASC,lot_id ASC LIMIT @limit OFFSET @offset
            """,r=>new StockLotRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.IsDBNull(3)?null:r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),r.IsDBNull(5)?null:r.GetString(5),
                r.GetGuid(6),r.GetString(7),r.GetDecimal(8),r.GetDecimal(9),r.GetDecimal(10),r.IsDBNull(11)?null:Day(r,11),r.IsDBNull(12)?null:Day(r,12),r.IsDBNull(13)?null:r.GetInt32(13),r.GetString(14)),args);
    }
}
