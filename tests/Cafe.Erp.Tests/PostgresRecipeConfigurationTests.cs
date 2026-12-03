#if ERP_PLATFORM
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Recipe_configuration_freezes_supported_demand_and_gates_current_location_cost()
    {
        await using var f=await Fixture.Create();var key=await NamedStock(f,true);
        await f.Receive(new(Id(),key,100,105,0,Day));
        var version=Id();
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,new(version,Id(),version,"Fractional recipe",0.3m,0.3m,new[]{new RecipeIngredient(key.ItemId,3)}),t),"catalog_write");
        var variant=Id();var revision=Id();
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Configured',2500,@l,@i,1,true,@recipe)",
            ("v",variant),("r",revision),("l",key.LocationId),("i",key.ItemId),("recipe",version));
        var recipe=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(3m,Assert.Single(recipe.DemandPerMinimumIncrement).Quantity);
        Assert.Equal(30m,Assert.Single(recipe.DemandAtMinimumCheckout).Quantity);
        var row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(3,row.MinimumCheckoutQuantity);Assert.Equal(version,row.RecipeVersionId);Assert.Equal(revision,row.RevisionId);
        var ingredient=Assert.Single(row.RequiredIngredients);
        Assert.Equal(key.ItemId,ingredient.ItemId);Assert.Equal("Ingredient",ingredient.Name);Assert.Equal("g",ingredient.BaseUnit);
        Assert.Equal(30m,ingredient.RequiredQuantity);Assert.Equal(100m,ingredient.AvailableQuantity);Assert.Equal(0m,ingredient.ShortageQuantity);
        // 105 * 30 / 100 = 31.5, same exact half-even centavo allocation as consumption.
        Assert.Equal(32L,ingredient.CurrentCostCentavos);Assert.Equal(32m,row.CurrentCostCentavos);
        Assert.Equal("available",row.CurrentCostStatus);Assert.Empty(row.ConfigurationIssues);
        var reserve=f.Demand(80,1);await f.Reserve(reserve);
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        ingredient=Assert.Single(row.RequiredIngredients);
        Assert.Equal(20m,ingredient.AvailableQuantity);Assert.Equal(10m,ingredient.ShortageQuantity);
        Assert.Contains("insufficient_stock",row.ConfigurationIssues);
        Assert.Equal(32m,row.CurrentCostCentavos); // A current-cost preview is not a reservation.
        Assert.Equal(100m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Run("""DELETE FROM branch_grants WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='erp' AND "Action"='stock_read'""",("actor",f.Actor));
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        ingredient=Assert.Single(row.RequiredIngredients);
        Assert.Equal("not_authorized",row.CurrentCostStatus);Assert.Null(row.CurrentCostCentavos);
        Assert.Null(ingredient.CurrentCostCentavos);Assert.Null(ingredient.StockVersion);Assert.Null(ingredient.AvailableQuantity);Assert.Null(ingredient.ShortageQuantity);
        Assert.Equal(30m,ingredient.RequiredQuantity);
        var menu=await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read");
        var cashierJson=JsonSerializer.Serialize(menu,UomJson);
        Assert.DoesNotContain("currentCost",cashierJson);Assert.DoesNotContain("requiredIngredients",cashierJson);
    }

    [Fact]
    public async Task Recipe_configuration_requires_each_local_key_and_never_prices_empty_stock_as_zero()
    {
        await using var f=await Fixture.Create();var key=await NamedStock(f,true);
        var other=await NamedStock(f);await f.Receive(new(Id(),other,5,500,0,Day));
        var version=Id();
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,new(version,Id(),version,"Local prerequisites",1,1,new[]{new RecipeIngredient(key.ItemId,1),new RecipeIngredient(other.ItemId,1)}),t),"catalog_write");
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Local',100,@l,@i,1,true,@recipe)",
            ("v",Id()),("r",Id()),("l",key.LocationId),("i",key.ItemId),("recipe",version));
        var row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Null(row.CurrentCostCentavos);Assert.Equal("incomplete_stock_evidence",row.CurrentCostStatus);
        Assert.Equal("no_current_stock",Assert.Single(row.RequiredIngredients,x=>x.ItemId==key.ItemId).CostStatus);
        Assert.Equal("missing_stock_key",Assert.Single(row.RequiredIngredients,x=>x.ItemId==other.ItemId).StockStatus);
        await f.Tx("erp",(w,t)=>f.Service.CreateStockKeyAsync(w,new(Id(),new(key.LocationId,other.ItemId)),t),"stock_setup");
        await f.Receive(new(Id(),key,2,0,0,Day));
        await f.Receive(new(Id(),new(key.LocationId,other.ItemId),2,0,0,Day));
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(0m,row.CurrentCostCentavos);Assert.Equal("available",row.CurrentCostStatus);
        Assert.All(row.RequiredIngredients,x=>Assert.Equal(0L,x.CurrentCostCentavos));
        await f.Run("UPDATE erp_item SET active=false WHERE branch_id=@b AND item_id=@id",("id",other.ItemId));
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Contains("inactive_or_missing_ingredient",row.ConfigurationIssues);Assert.Null(row.CurrentCostCentavos);
        await f.Run("UPDATE erp_location SET active=false WHERE branch_id=@b AND location_id=@id",("id",key.LocationId));
        row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Contains("inactive_or_missing_location",row.ConfigurationIssues);
        Assert.All(row.RequiredIngredients,x=>Assert.Equal("inactive_or_missing_location",x.StockStatus));
    }
}
#endif
