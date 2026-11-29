using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    public Task<List<MenuRow>> MenuAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        if(w.Scope.Feature!="sales"||w.Scope.Action!="menu_read")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT c.variant_id,c.revision_id,c.description,c.unit_centavos,(b.quantity-b.reserved-b.allocated>=c.units_per_item) FROM sales_catalog c JOIN erp_stock_balance b ON b.branch_id=c.branch_id AND b.location_id=c.location_id AND b.item_id=c.item_id WHERE c.branch_id=@branch AND c.enabled ORDER BY c.description,c.variant_id LIMIT @limit OFFSET @offset",
            r=>new MenuRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetBoolean(4)),Page(limit,offset));
    }

    public Task<List<LocationRow>> LocationsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT location_id,name,active,version FROM erp_location WHERE branch_id=@branch ORDER BY name,location_id LIMIT @limit OFFSET @offset",
            r=>new LocationRow(r.GetGuid(0),r.GetString(1),r.GetBoolean(2),r.GetInt64(3)),Page(limit,offset));
    }
    public Task<List<ItemRow>> ItemsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT item_id,name,base_unit,active,version FROM erp_item WHERE branch_id=@branch ORDER BY name,item_id LIMIT @limit OFFSET @offset",
            r=>new ItemRow(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetInt64(4)),Page(limit,offset));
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
        c=c with{Name=Label(c.Name),BaseUnit=Label(c.BaseUnit).ToLowerInvariant()};
        if(c.BaseUnit is not ("g" or "ml" or "each"))throw new ArgumentException("Use g, ml or each; unit conversions are not enabled");
        return Execute(w,"proc_item_save",c.SourceId,c,async s=>{
            if(c.ExpectedVersion is null)
                await s.Changed("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@branch,@id,@name,@unit,@active,0)",("id",c.ItemId),("name",c.Name),("unit",c.BaseUnit),("active",c.Active));
            else
            {
                if(!c.Active && await s.One("SELECT EXISTS(SELECT 1 FROM erp_stock_balance WHERE branch_id=@branch AND item_id=@id AND (quantity<>0 OR value_centavos<>0) UNION ALL SELECT 1 FROM sales_catalog WHERE branch_id=@branch AND item_id=@id AND enabled)",r=>r.GetBoolean(0),("id",c.ItemId)))
                    throw new InvalidOperationException("Item has stock or an enabled menu variant");
                await s.Changed("UPDATE erp_item SET name=@name,active=@active,version=version+1 WHERE branch_id=@branch AND item_id=@id AND base_unit=@unit AND version=@version",("id",c.ItemId),("name",c.Name),("active",c.Active),("unit",c.BaseUnit),("version",c.ExpectedVersion));
            }
            return Document();
        },ct);
    }
    public Task<List<RecipeRow>> RecipesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"catalog_read");
        return new Sql(w,ct).Read("SELECT recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,created_at FROM erp_recipe_version WHERE branch_id=@branch ORDER BY created_at DESC,version_id LIMIT @limit OFFSET @offset",
            r=>new RecipeRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetDecimal(3),r.GetDecimal(4),JsonSerializer.Deserialize<List<RecipeIngredient>>(r.GetString(5),Json)??throw new InvalidOperationException("Missing recipe lines"),new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero)),Page(limit,offset));
    }
    public Task<ErpResult> PublishRecipeAsync(PlatformWork w,PublishRecipe c,CancellationToken ct)
    {
        Scope(w,"catalog_write");Required(c.RecipeId);Required(c.VersionId);
        if(c.VersionId!=c.SourceId || c.Ingredients is null || c.Ingredients.Count is <1 or >100)throw new ArgumentException("Source-bound version and 1–100 ingredient lines required");
        var lines=c.Ingredients.Select(x=>new RecipeIngredient(Required(x.ItemId),Quantity(x.Quantity))).GroupBy(x=>x.ItemId)
            .Select(g=>new RecipeIngredient(g.Key,Quantity(g.Sum(x=>x.Quantity)))).OrderBy(x=>x.ItemId).ToArray();
        c=c with{Description=Label(c.Description),MinimumSaleIncrement=Quantity(c.MinimumSaleIncrement),Yield=Quantity(c.Yield),Ingredients=lines};
        ReadyRecipe.Publish(new(c.VersionId,StockStrategy.RecipeDriven,Guid.Empty,c.MinimumSaleIncrement,c.Yield,lines.Select(x=>new Demand(x.ItemId,x.Quantity)).ToArray()));
        return Execute(w,"proc_recipe_publish",c.SourceId,c,async s=>{
            foreach(var line in lines)
                await s.One("SELECT item_id FROM erp_item WHERE branch_id=@branch AND item_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",line.ItemId));
            await s.Changed("INSERT INTO erp_recipe_version(branch_id,recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,source_id,actor,created_at) VALUES(@branch,@recipe,@version,@name,@increment,@yield,@lines,@source,@actor,now())",
                ("recipe",c.RecipeId),("version",c.VersionId),("name",c.Description),("increment",c.MinimumSaleIncrement),("yield",c.Yield),("lines",JsonSerializer.Serialize(lines,Json)),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }
}
