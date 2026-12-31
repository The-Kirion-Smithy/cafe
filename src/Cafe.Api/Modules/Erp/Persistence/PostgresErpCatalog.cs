using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    public async Task<List<MenuRow>> MenuAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        if(w.Scope.Feature!="sales"||w.Scope.Action!="menu_read")throw new UnauthorizedAccessException();
        var variants=await CatalogAvailability(new Sql(w,ct),limit,offset,true);
        // Cashier projection reveals no ingredient identities, quantities or financial stock values.
        return variants.Select(v=>new MenuRow(v.VariantId,v.RevisionId,v.Description,v.UnitCentavos,v.Available)
            {AvailabilityStatus=v.AvailabilityStatus,MinimumCheckoutQuantity=v.MinimumCheckoutQuantity,
                MinimumCheckoutAvailabilityStatus=v.MinimumCheckoutAvailabilityStatus}).ToList();
    }
    private static RecipeRow RecipeFrom(System.Data.Common.DbDataReader r)
    {
        IReadOnlyList<RecipeIngredient> ingredients;
        string status="not_evaluated";
        try
        {
            ingredients=JsonSerializer.Deserialize<List<RecipeIngredient>>(r.GetString(5),Json)??throw new JsonException("Missing recipe lines");
            // A published row is canonical, not a new entered-unit command.
            if(ingredients.Count is <1 or >100||ingredients.Any(x=>x is null||x.Unit is not null))
                throw new JsonException("Invalid published recipe lines");
        }
        catch(JsonException){ingredients=Array.Empty<RecipeIngredient>();status="invalid_recipe";}
        return new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetDecimal(3),r.GetDecimal(4),ingredients,
            new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero)){ReadinessStatus=status};
    }
    private const string RecipeFields="recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,created_at";
    private static ReadyRecipe Ready(RecipeRow row)
    {
        if(row.ReadinessStatus=="invalid_recipe")throw new InvalidOperationException("Invalid published recipe");
        return ReadyRecipe.Publish(new(row.VersionId,StockStrategy.RecipeDriven,Guid.Empty,
            row.MinimumSaleIncrement,row.Yield,row.Ingredients.Select(x=>new Demand(x.ItemId,x.Quantity)).ToArray()));
    }
    // Sales FreezeCart accepts integer quantities 1–10000. The smallest
    // integer multiple of the exact decimal increment is n/gcd(n,10^6).
    // No rounding and no client-side recipe or cart quantity authority.
    private static int? MinimumCheckout(ReadyRecipe ready)
    {
        var n=StockRules.MicroUnits(ready.MinimumSaleIncrement);
        var minimum=n/BigInteger.GreatestCommonDivisor(n,new BigInteger(1_000_000));
        if(minimum>10000)return null;
        try{ready.Freeze((int)minimum);return (int)minimum;}
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or OverflowException){return null;}
    }
    private sealed record IngredientAuthority(Guid ItemId,string BaseUnit,bool Active);
    private static Task<List<IngredientAuthority>> IngredientAuthorities(Sql s,Guid[] ids)=>s.Read(
        "SELECT item_id,base_unit,active FROM erp_item WHERE branch_id=@branch AND item_id=ANY(@ids)",
        r=>new IngredientAuthority(r.GetGuid(0),r.GetString(1),r.GetBoolean(2)),("ids",ids));
    private static async Task<List<CatalogRow>> CatalogAvailability(Sql s,int limit,int offset,bool enabledOnly)
    {
        var variants=await s.Read("SELECT variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id FROM sales_catalog WHERE branch_id=@branch AND (NOT @enabledOnly OR enabled) ORDER BY description,variant_id LIMIT @limit OFFSET @offset",
            r=>new CatalogRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetGuid(4),r.GetGuid(5),r.GetDecimal(6),r.GetBoolean(7))
                {RecipeVersionId=NullableGuid(r,8)},Page(limit,offset).Append(("enabledOnly",(object?)enabledOnly)).ToArray());
        for(var i=0;i<variants.Count;i++)
        {
            var v=variants[i];
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            var ov=await s.Read("SELECT strategy FROM sales_variant_stock_strategy p WHERE p.branch_id=@branch AND p.variant_id=@id AND NOT EXISTS(SELECT 1 FROM sales_variant_stock_strategy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetString(0),("id",v.VariantId));
            if(ov.Count==1)v=v with{StrategyOverride=ov[0]};
#endif
            var readiness=await Availability(s,v);
            variants[i]=v with{Available=readiness.One=="available",AvailabilityStatus=readiness.One,
                MinimumCheckoutQuantity=readiness.Minimum,MinimumCheckoutAvailabilityStatus=readiness.MinimumStatus};
        }
        return variants;
    }
    private sealed record CheckoutAvailability(string One,int? Minimum,string MinimumStatus);
    private static async Task<CheckoutAvailability> Availability(Sql s,CatalogRow v)
    {
        CheckoutAvailability Refuse(string status)=>new(status,null,status);
        if(!v.Enabled)return Refuse("disabled");
        if(v.UnitCentavos<=0)return Refuse("invalid_configuration");
        if(v.StockStrategy=="non_stock_service")return new("available",1,"available");
        IReadOnlyList<Demand> demand;int minimum=1;
        if(v.RecipeVersionId is Guid revision)
        {
            var rows=await s.Read("SELECT "+RecipeFields+" FROM erp_recipe_version WHERE branch_id=@branch AND version_id=@id",RecipeFrom,("id",revision));
            if(rows.Count!=1)return Refuse("missing_recipe");
            ReadyRecipe ready;
            try{ready=Ready(rows[0]);}
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or OverflowException){return Refuse("invalid_recipe");}
            var supported=MinimumCheckout(ready);
            if(supported is null)return new("quantity_one_not_supported",null,"unsupported_checkout_quantity");
            minimum=supported.Value;
            demand=ready.Freeze(minimum);
        }
        else
        {
            // Legacy packaged keys may predate catalog masters; Sales consumes
            // their persisted stock key. Never infer a recipe or a non-stock service.
            if(v.ItemId==Guid.Empty||!StockRules.Representable(v.UnitsPerItem)||v.UnitsPerItem<=0)return Refuse("invalid_configuration");
            demand=new[]{new Demand(v.ItemId,v.UnitsPerItem)};
        }
        // Keep the old one-unit field truthful even where a larger integer is
        // the first legal quantity; expose the minimum separately.
        CheckoutAvailability Result(string status)=>new(minimum==1?status:"quantity_one_not_supported",minimum,status);
        if(v.UnitCentavos>long.MaxValue/minimum)return Result("price_total_overflow");
        if(v.RecipeVersionId.HasValue)
        {
            var masters=await IngredientAuthorities(s,demand.Select(x=>x.ItemId).ToArray());
            if(masters.Count!=demand.Count||masters.Any(x=>!x.Active))return Result("inactive_or_missing_ingredient");
            if(!await s.One("SELECT EXISTS(SELECT 1 FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active)",r=>r.GetBoolean(0),("id",v.LocationId)))return Result("inactive_or_missing_location");
        }
        var available=await s.Read("SELECT item_id,quantity-reserved-allocated FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@location AND item_id=ANY(@ids)",
            r=>(Item:r.GetGuid(0),Quantity:r.GetDecimal(1)),("location",v.LocationId),("ids",demand.Select(x=>x.ItemId).ToArray()));
        if(available.Count!=demand.Count)return Result("missing_stock_key");
        return Result(demand.All(d=>available.Single(x=>x.Item==d.ItemId).Quantity>=d.Quantity)?"available":"insufficient_stock");
    }

    private static async Task<CatalogRow> CatalogConfiguration(Sql s,CatalogRow row,bool costs)
    {
        if(row.MinimumCheckoutQuantity is not int quantity)
            return row with{ConfigurationIssues=new[]{row.MinimumCheckoutAvailabilityStatus},CurrentCostStatus=costs?"configuration_not_ready":"not_authorized"};
        IReadOnlyList<Demand> demand;
        if(row.RecipeVersionId is Guid version)
        {
            var recipe=await s.One("SELECT "+RecipeFields+" FROM erp_recipe_version WHERE branch_id=@branch AND version_id=@id",RecipeFrom,("id",version));
            demand=Ready(recipe).Freeze(quantity);
        }
        else demand=new[]{new Demand(row.ItemId,row.UnitsPerItem)};
        var locationActive=await s.One("SELECT EXISTS(SELECT 1 FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active)",r=>r.GetBoolean(0),("id",row.LocationId));
        // Values/version are read only after the additional existing valuation-read check.
        var evidence=await s.Read("SELECT d.item_id,i.name,i.base_unit,i.active,b.quantity,b.quantity-b.reserved-b.allocated,"+
            (costs?"b.value_centavos,b.version":"NULL::bigint,NULL::bigint")+"""
             FROM unnest(@ids::uuid[]) d(item_id)
             LEFT JOIN erp_item i ON i.branch_id=@branch AND i.item_id=d.item_id
             LEFT JOIN erp_stock_balance b ON b.branch_id=@branch AND b.location_id=@location AND b.item_id=d.item_id
            """,r=>(Item:r.GetGuid(0),Name:r.IsDBNull(1)?null:r.GetString(1),Unit:r.IsDBNull(2)?null:r.GetString(2),
                Active:!r.IsDBNull(3)&&r.GetBoolean(3),OnHand:r.IsDBNull(4)?(decimal?)null:r.GetDecimal(4),
                Available:r.IsDBNull(5)?(decimal?)null:r.GetDecimal(5),Value:r.IsDBNull(6)?(long?)null:r.GetInt64(6),
                Version:r.IsDBNull(7)?(long?)null:r.GetInt64(7)),("ids",demand.Select(x=>x.ItemId).ToArray()),("location",row.LocationId));
        var lines=new List<CatalogIngredientReadiness>();
        foreach(var d in demand)
        {
            var e=evidence.Single(x=>x.Item==d.ItemId);
            var item=e.Active?"active":"inactive_or_missing_ingredient";
            var stock=!locationActive?"inactive_or_missing_location":e.OnHand is null?"missing_stock_key":
                e.Available<d.Quantity?"insufficient_stock":"available";
            long? cost=null;
            var costStatus=!costs?"not_authorized":!e.Active||!locationActive?"configuration_not_ready":
                e.OnHand is null?"missing_stock_key":e.OnHand==0?"no_current_stock":
                e.OnHand<d.Quantity?"insufficient_on_hand_evidence":"available";
            if(costStatus=="available")cost=StockRules.CurrentCost(new(e.OnHand!.Value,0,e.Value!.Value),d.Quantity);
            lines.Add(new(d.ItemId,e.Name,e.Unit,d.Quantity,item,stock,costStatus,cost,e.Version,
                costs?e.Available:null,costs&&e.Available.HasValue?Math.Max(0,d.Quantity-e.Available.Value):null));
        }
        var issues=lines.SelectMany(x=>new[]{x.ItemStatus,x.StockStatus}).Where(x=>x is not ("active" or "available")).Distinct().ToList();
        if(row.MinimumCheckoutAvailabilityStatus!="available")issues.Add(row.MinimumCheckoutAvailabilityStatus);
        var complete=lines.Count>0&&lines.All(x=>x.CurrentCostCentavos.HasValue);
        return row with{RequiredIngredients=lines,ConfigurationIssues=issues.Distinct().ToArray(),
            CurrentCostStatus=!costs?"not_authorized":complete?"available":"incomplete_stock_evidence",
            CurrentCostCentavos=complete?lines.Sum(x=>(decimal)x.CurrentCostCentavos!.Value):null};
    }

    public Task<List<LocationRow>> LocationsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT location_id,name,active,version,location_kind FROM erp_location WHERE branch_id=@branch ORDER BY name,location_id LIMIT @limit OFFSET @offset",
            r=>new LocationRow(r.GetGuid(0),r.GetString(1),r.GetBoolean(2),r.GetInt64(3),r.GetString(4)),Page(limit,offset));
    }
    public Task<List<ItemRow>> ItemsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT item_id,name,base_unit,active,version,category,item_type,brand FROM erp_item WHERE branch_id=@branch ORDER BY name,item_id LIMIT @limit OFFSET @offset",
            r=>new ItemRow(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetInt64(4),r.IsDBNull(5)?null:r.GetString(5),r.GetString(6),r.IsDBNull(7)?null:r.GetString(7)),Page(limit,offset));
    }
    private static async Task ActiveKey(Sql s,StockKey key)
    {
        await s.One("SELECT location_id FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",key.LocationId));
        await s.One("SELECT item_id FROM erp_item WHERE branch_id=@branch AND item_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",key.ItemId));
    }
    public Task<ErpResult> SaveLocationAsync(PlatformWork w,SaveLocation c,CancellationToken ct)
    {
        Scope(w,"stock_setup");Required(c.LocationId);
        if(c.ExpectedVersion is long v)Version(v);
        c=c with{Name=Label(c.Name)};
        return Execute(w,"proc_location_save",c.SourceId,c,async s=>{
            if(c.ExpectedVersion is null)
                await s.Changed("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@branch,@id,@name,@active,0)",("id",c.LocationId),("name",c.Name),("active",c.Active));
            else
            {
                if(!c.Active && await s.One("SELECT EXISTS(SELECT 1 FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@id AND (quantity<>0 OR value_centavos<>0) UNION ALL SELECT 1 FROM sales_catalog WHERE branch_id=@branch AND location_id=@id AND enabled)",r=>r.GetBoolean(0),("id",c.LocationId)))
                    throw new InvalidOperationException("Location has stock or an enabled menu variant");
                await s.Changed("UPDATE erp_location SET name=@name,active=@active,version=version+1 WHERE branch_id=@branch AND location_id=@id AND version=@version",("id",c.LocationId),("name",c.Name),("active",c.Active),("version",c.ExpectedVersion));
            }
            return Document();
        },ct);
    }
    public Task<ErpResult> SaveItemAsync(PlatformWork w,SaveItem c,CancellationToken ct)
    {
        Scope(w,"stock_setup");Required(c.ItemId);
        if(c.ExpectedVersion is long v)Version(v);
        var category=string.IsNullOrWhiteSpace(c.Category)?null:c.Category.Trim();
        if(category is not null && category.Length>80)throw new ArgumentException("Item category must be 80 characters or fewer");
        var brand=string.IsNullOrWhiteSpace(c.Brand)?null:c.Brand.Trim();
        if(brand is not null && brand.Length>80)throw new ArgumentException("Item brand must be 80 characters or fewer");
        var itemType=string.IsNullOrWhiteSpace(c.ItemType)?"ingredient":c.ItemType.Trim().ToLowerInvariant();
        if(itemType is not ("ingredient" or "packaged_retail" or "packaging" or "supply"))throw new ArgumentException("Item type must be ingredient, packaged_retail, packaging or supply");
        c=c with{Name=Label(c.Name),BaseUnit=Label(c.BaseUnit).ToLowerInvariant(),Category=category,ItemType=itemType,Brand=brand};
        if(c.BaseUnit is not ("g" or "ml" or "each"))throw new ArgumentException("Stock base unit must be g, ml or each");
        return Execute(w,"proc_item_save",c.SourceId,c,async s=>{
            if(c.ExpectedVersion is null)
                await s.Changed("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version,category,item_type,brand) VALUES(@branch,@id,@name,@unit,@active,0,@category,@itemType,@brand)",("id",c.ItemId),("name",c.Name),("unit",c.BaseUnit),("active",c.Active),("category",(object?)c.Category??DBNull.Value),("itemType",c.ItemType!),("brand",(object?)c.Brand??DBNull.Value));
            else
            {
                if(!c.Active && await s.One("SELECT EXISTS(SELECT 1 FROM erp_stock_balance WHERE branch_id=@branch AND item_id=@id AND (quantity<>0 OR value_centavos<>0) UNION ALL SELECT 1 FROM sales_catalog WHERE branch_id=@branch AND item_id=@id AND enabled)",r=>r.GetBoolean(0),("id",c.ItemId)))
                    throw new InvalidOperationException("Item has stock or an enabled menu variant");
                await s.Changed("UPDATE erp_item SET name=@name,active=@active,category=@category,item_type=@itemType,brand=@brand,version=version+1 WHERE branch_id=@branch AND item_id=@id AND base_unit=@unit AND version=@version",("id",c.ItemId),("name",c.Name),("active",c.Active),("category",(object?)c.Category??DBNull.Value),("itemType",c.ItemType!),("brand",(object?)c.Brand??DBNull.Value),("unit",c.BaseUnit),("version",c.ExpectedVersion));
            }
            return Document();
        },ct);
    }
    public async Task<List<RecipeRow>> RecipesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"catalog_read");var s=new Sql(w,ct);
        var rows=await s.Read("SELECT "+RecipeFields+" FROM erp_recipe_version WHERE branch_id=@branch ORDER BY created_at DESC,version_id LIMIT @limit OFFSET @offset",RecipeFrom,Page(limit,offset));
        var ids=rows.SelectMany(x=>x.Ingredients).Select(x=>x.ItemId).Distinct().ToArray();
        var masters=(await IngredientAuthorities(s,ids)).ToDictionary(x=>x.ItemId);
        for(var i=0;i<rows.Count;i++)
        {
            var row=rows[i];IReadOnlyList<Demand> demand;ReadyRecipe ready;
            try{ready=Ready(row);demand=ready.Freeze(row.MinimumSaleIncrement);}
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or OverflowException)
            {rows[i]=row with{ReadinessStatus="invalid_recipe",CheckoutReadinessStatus="invalid_recipe"};continue;}
            var active=demand.All(x=>masters.TryGetValue(x.ItemId,out var item)&&item.Active);
            var minimum=MinimumCheckout(ready);
            rows[i]=row with{
                ReadinessStatus=active?"ready":"inactive_or_missing_ingredient",
                MinimumCheckoutQuantity=minimum,
                CheckoutReadinessStatus=!active?"inactive_or_missing_ingredient":minimum.HasValue?"ready":"unsupported_checkout_quantity",
                DemandPerMinimumIncrement=demand.Select(x=>new RecipeDemandRow(x.ItemId,masters.TryGetValue(x.ItemId,out var item)?item.BaseUnit:null,x.Quantity)).ToArray(),
                DemandAtMinimumCheckout=minimum is int checkout?ready.Freeze(checkout).Select(x=>new RecipeDemandRow(x.ItemId,masters.TryGetValue(x.ItemId,out var item)?item.BaseUnit:null,x.Quantity)).ToArray():Array.Empty<RecipeDemandRow>()};
        }
        return rows;
    }
    // Only explicit entered units need a new authority lookup. Omitted units preserve
    // existing base-quantity contracts and historical semantic replay digests.
    private static async Task<decimal> EnteredQuantity(Sql s,Guid itemId,decimal quantity,string? unit)
    {
        if(unit is null)return Quantity(quantity);
        var baseUnit=await s.One("SELECT base_unit FROM erp_item WHERE branch_id=@branch AND item_id=@id AND active FOR SHARE",
            r=>r.GetString(0),("id",Required(itemId)));
        var target=baseUnit switch
        {
            "g"=>IngredientBaseUnit.Gram,"ml"=>IngredientBaseUnit.Milliliter,"each"=>IngredientBaseUnit.Each,
            _=>throw new InvalidOperationException("Unsupported authoritative stock base unit")
        };
        var entered=unit switch
        {
            "g"=>IngredientUnit.Gram,"kg"=>IngredientUnit.Kilogram,"ml"=>IngredientUnit.Milliliter,
            "L"=>IngredientUnit.Liter,"each"=>IngredientUnit.Each,"piece"=>IngredientUnit.Piece,
            _=>throw new ArgumentException("Unsupported entered unit")
        };
        return Quantity(IngredientQuantityRules.Normalize(quantity,entered,target));
    }
    public Task<ErpResult> PublishRecipeAsync(PlatformWork w,PublishRecipe c,CancellationToken ct)
    {
        Scope(w,"catalog_write");Required(c.RecipeId);Required(c.VersionId);
        if(c.VersionId!=c.SourceId || c.Ingredients is null || c.Ingredients.Count is <1 or >100)throw new ArgumentException("Source-bound version and 1–100 ingredient lines required");
        if(c.Ingredients.Any(x=>x is null))throw new ArgumentException("Ingredient lines required");
        RecipeIngredient[] Group(IEnumerable<RecipeIngredient> input)=>input.GroupBy(x=>x.ItemId)
            .Select(g=>new RecipeIngredient(g.Key,Quantity(g.Sum(x=>x.Quantity)))).OrderBy(x=>x.ItemId).ToArray();
        var explicitUnits=c.Ingredients.Any(x=>x.Unit is not null);
        // Keep the exact old canonical command projection when no unit is supplied.
        // Explicit-unit commands instead retain the submitted lines for replay identity.
        var lines=explicitUnits?null:Group(c.Ingredients.Select(x=>new RecipeIngredient(Required(x.ItemId),Quantity(x.Quantity))));
        c=c with{Description=Label(c.Description),MinimumSaleIncrement=Quantity(c.MinimumSaleIncrement),Yield=Quantity(c.Yield),Ingredients=lines??c.Ingredients};
        void CheckReadiness(RecipeIngredient[] normalized)=>ReadyRecipe.Publish(new(c.VersionId,StockStrategy.RecipeDriven,Guid.Empty,c.MinimumSaleIncrement,c.Yield,normalized.Select(x=>new Demand(x.ItemId,x.Quantity)).ToArray()));
        if(lines is not null)CheckReadiness(lines);
        return Execute(w,"proc_recipe_publish",c.SourceId,c,async s=>{
            var persisted=lines;
            if(persisted is null)
            {
                var normalized=new List<RecipeIngredient>();
                foreach(var line in c.Ingredients)
                    normalized.Add(new(Required(line.ItemId),await EnteredQuantity(s,line.ItemId,line.Quantity,line.Unit)));
                persisted=Group(normalized);
                CheckReadiness(persisted);
            }
            foreach(var line in persisted)
                await s.One("SELECT item_id FROM erp_item WHERE branch_id=@branch AND item_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",line.ItemId));
            await s.Changed("INSERT INTO erp_recipe_version(branch_id,recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,source_id,actor,created_at) VALUES(@branch,@recipe,@version,@name,@increment,@yield,@lines,@source,@actor,now())",
                ("recipe",c.RecipeId),("version",c.VersionId),("name",c.Description),("increment",c.MinimumSaleIncrement),("yield",c.Yield),("lines",JsonSerializer.Serialize(persisted,Json)),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }
}
