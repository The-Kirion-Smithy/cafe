using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;

public sealed record CommitBookingStock(Guid SourceId,Guid BookingId,long ExpectedBookingVersion,Guid CommitmentId,Guid VariantId,Guid RevisionId,int Quantity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ModifierRevisionId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ModifierSelection>? Modifiers {get;init;}
}
public sealed record ReleaseBookingStock(Guid SourceId,Guid BookingId,long ExpectedBookingVersion,string Reason);
public sealed record BookingStockView(Guid CommitmentId,Guid BookingId,Guid RevisionId,string Snapshot,bool Released,long BookingVersion);

public sealed partial class SalesTransactions
{
    public Task<List<BookingStockView>> BookingStockAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        BookingStockEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="booking.read")throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("SELECT c.commitment_id,c.booking_id,c.revision_id,(c.snapshot-'demand')::text,r.commitment_id IS NOT NULL,b.version FROM sales_booking_stock c JOIN sales_booking b USING(branch_id,booking_id) LEFT JOIN sales_booking_stock_release r USING(branch_id,commitment_id) WHERE c.branch_id=@b ORDER BY c.created_at DESC,c.commitment_id LIMIT @limit OFFSET @offset",
            x=>new BookingStockView(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetString(3),x.GetBoolean(4),x.GetInt64(5)),("limit",limit),("offset",offset));
    }
    private static void BookingStockEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Booking stock is development/qualification only");
#endif
    }
    public Task<MutationOutcome> CommitBookingStockAsync(BranchScope scope,SalesRequest r,CommitBookingStock c,CancellationToken ct=default)
    {
        BookingStockEnabled();
        return Run(scope,r,"booking-reserve",c.BookingId,c,async(w,s,t)=>{
            if(await access.RequireAsync(scope.SessionId,scope.BranchId,"sales","menu.read",t) is null)throw new UnauthorizedAccessException();
            Must(c.SourceId==r.SourceId&&c.Quantity is >=1 and <=10000,"Exact source and supported quantity required");
            await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND version=@version AND state='Reserved' AND starts_at>now() FOR UPDATE",x=>x.GetGuid(0),("id",Id(c.BookingId)),("version",c.ExpectedBookingVersion));
            await RequireBookingStockReleased(s,c.BookingId);
            var item=await s.One("SELECT revision_id,description,unit_centavos,location_id,item_id,units_per_item,recipe_version_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND enabled FOR SHARE",x=>new Catalog(x.GetGuid(0),x.GetString(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetDecimal(5),x.IsDBNull(6)?null:x.GetGuid(6)),("id",Id(c.VariantId)));
            Must(item.Revision==c.RevisionId&&item.Unit>0,"Original published variant revision required");
            var cartLine=new CartLine(c.VariantId,c.RevisionId,c.Quantity){ModifierRevisionId=c.ModifierRevisionId,Modifiers=c.Modifiers};
            var modifiers=await FreezeModifiers(s,cartLine,c.Quantity);
            var unit=checked(item.Unit+modifiers.UnitCentavos);var label=await FreezeMenuLabel(s,c.VariantId);
            var description=(label is null?item.Description:label.ProductName+" — "+label.Size)+modifiers.Suffix;
            IReadOnlyList<Demand> demand;
            if(item.RecipeVersion is Guid version)
            {
                var recipe=await s.One("SELECT min_sale_increment,yield_qty,lines_json FROM erp_recipe_version WHERE branch_id=@b AND version_id=@id",x=>new Recipe(x.GetDecimal(0),x.GetDecimal(1),JsonSerializer.Deserialize<List<Ingredient>>(x.GetString(2),Json)??throw new InvalidOperationException("Recipe missing")),("id",version));
                demand=ReadyRecipe.Publish(new(version,StockStrategy.RecipeDriven,Guid.Empty,recipe.Increment,recipe.Yield,recipe.Ingredients.Select(x=>new Demand(x.ItemId,x.Quantity)).ToArray())).Freeze(c.Quantity);
                foreach(var d in demand)
                    Must(await s.One("SELECT EXISTS(SELECT 1 FROM erp_item i JOIN erp_location l USING(branch_id) WHERE i.branch_id=@b AND i.item_id=@item AND l.location_id=@location AND i.active AND l.active)",x=>x.GetBoolean(0),("item",d.ItemId),("location",item.Location)),"Inactive recipe configuration");
            }
            else demand=new[]{new Demand(item.Item,Quantity(checked(item.PerItem*c.Quantity)))};
            var components=demand.Select(x=>new Component(item.Location,x.ItemId,x.Quantity)).Concat(modifiers.Components);
            var stock=new List<StockDemand>();
            foreach(var group in components.GroupBy(x=>new StockKey(x.LocationId,x.ItemId)).OrderBy(x=>x.Key.LocationId).ThenBy(x=>x.Key.ItemId))
            {
                var v=await s.One("SELECT version FROM erp_stock_balance WHERE branch_id=@b AND location_id=@location AND item_id=@item FOR UPDATE",x=>x.GetInt64(0),("location",group.Key.LocationId),("item",group.Key.ItemId));
                stock.Add(new(group.Key,Quantity(group.Sum(x=>x.Quantity)),v));
            }
            await erp.ReserveAsync(w,new(r.SourceId,Id(c.CommitmentId),c.CommitmentId,stock),t);
            var snapshot=JsonSerializer.Serialize(new{c.VariantId,c.RevisionId,c.Quantity,description,unitCentavos=unit,quotedTotalCentavos=checked(unit*c.Quantity),item.RecipeVersion,menuLabel=label,cartLine,modifierOptions=modifiers.Options.Select(x=>new{x.GroupId,x.Group,x.OptionId,x.Option,x.UnitCentavos}),demand=stock},Json);
            await s.Change("INSERT INTO sales_booking_stock(branch_id,commitment_id,booking_id,revision_id,snapshot,actor) VALUES(@b,@commitment,@booking,@revision,CAST(@snapshot AS jsonb),@actor)",("commitment",c.CommitmentId),("booking",c.BookingId),("revision",c.RevisionId),("snapshot",snapshot),("actor",s.Actor));
            await s.Change("UPDATE sales_booking SET version=version+1 WHERE branch_id=@b AND booking_id=@id AND version=@version",("id",c.BookingId),("version",c.ExpectedBookingVersion));
            await w.AppendEventAsync("sales.booking-stock",JsonSerializer.Serialize(new{c.BookingId,c.CommitmentId},Json),t);
            return new{c.BookingId,c.CommitmentId,version=checked(c.ExpectedBookingVersion+1),state="StockReserved",quotedTotalCentavos=checked(unit*c.Quantity)};
        },ct);
    }
    private static async Task RequireBookingStockReleased(Sql s,Guid booking)
    {
        await RequireBookingNotConverted(s,booking);
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking_stock c LEFT JOIN sales_booking_stock_release r USING(branch_id,commitment_id) WHERE c.branch_id=@b AND c.booking_id=@id AND r.commitment_id IS NULL)",x=>x.GetBoolean(0),("id",booking)),"Release existing booking stock before changing its promise");
#else
        await Task.CompletedTask;
#endif
    }
    private async Task ReleaseBookingStockCore(PlatformWork w,Sql s,Guid booking,Guid source,string reason,CancellationToken ct)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var active=await s.Read("SELECT c.commitment_id FROM sales_booking_stock c LEFT JOIN sales_booking_stock_release r USING(branch_id,commitment_id) WHERE c.branch_id=@b AND c.booking_id=@id AND r.commitment_id IS NULL ORDER BY c.commitment_id",x=>x.GetGuid(0),("id",booking));
        Must(active.Count<=1,"Ambiguous booking commitment");
        foreach(var id in active)
        {
            await erp.ReleaseAsync(w,new(source,id,DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8))),ct);
            await s.Change("INSERT INTO sales_booking_stock_release(branch_id,commitment_id,source_id,actor,reason) VALUES(@b,@id,@source,@actor,@reason)",("id",id),("source",source),("actor",s.Actor),("reason",reason));
            await w.AppendEventAsync("sales.booking-stock-release",JsonSerializer.Serialize(new{bookingId=booking,commitmentId=id},Json),ct);
        }
#else
        await Task.CompletedTask;
#endif
    }
    public Task<MutationOutcome> ReleaseBookingStockAsync(BranchScope scope,SalesRequest r,ReleaseBookingStock c,CancellationToken ct=default)
    {
        BookingStockEnabled();
        return Run(scope,r,"booking-revise",c.BookingId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId,"Source identity required");
            var future=await s.One("SELECT starts_at>now() FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND version=@version FOR UPDATE",x=>x.GetBoolean(0),("id",Id(c.BookingId)),("version",c.ExpectedBookingVersion));
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking_stock c LEFT JOIN sales_booking_stock_release r USING(branch_id,commitment_id) WHERE c.branch_id=@b AND c.booking_id=@id AND r.commitment_id IS NULL)",x=>x.GetBoolean(0),("id",c.BookingId)),"No active stock commitment");
            await ReleaseBookingStockCore(w,s,c.BookingId,r.SourceId,Reason(c.Reason),t);
            // Started calendar history is sealed by the existing trigger. Release stock without rewriting that history.
            if(future)await s.Change("UPDATE sales_booking SET version=version+1 WHERE branch_id=@b AND booking_id=@id AND version=@version",("id",c.BookingId),("version",c.ExpectedBookingVersion));
            return new{c.BookingId,version=future?checked(c.ExpectedBookingVersion+1):c.ExpectedBookingVersion,state="StockReleased"};
        },ct);
    }
}
