#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Catalog_and_menu_use_frozen_recipe_demand_not_placeholder_stock()
    {
        await using var f=await Fixture.Create();
        var placeholder=await NamedStock(f,true);
        var beans=new SaveItem(Id(),Id(),"Beans","g",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,beans,t),"stock_setup");
        var ingredient=new StockKey(placeholder.LocationId,beans.ItemId);
        await f.Tx("erp",(w,t)=>f.Service.CreateStockKeyAsync(w,new(Id(),ingredient),t),"stock_setup");
        await f.Receive(new(Id(),ingredient,36,360,0,Day));
        var rev=Id();
        var recipe=new PublishRecipe(rev,Id(),rev,"Espresso",1,1,new[]{new RecipeIngredient(beans.ItemId,0.018m){Unit="kg"}});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var ready=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"));
        Assert.Equal("ready",ready.ReadinessStatus);
        Assert.Equal(new RecipeDemandRow(beans.ItemId,"g",18),Assert.Single(ready.DemandPerMinimumIncrement));
        // Existing persisted binding, no new binding write API. Fixture inserts its
        // real existing schema row and immutable revision trigger records the binding.
        var variant=Id();var priceRev=Id();
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Espresso',2500,@l,@i,1,true,@recipe)",
            ("v",variant),("r",priceRev),("l",placeholder.LocationId),("i",placeholder.ItemId),("recipe",rev));
        var menu=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.True(menu.Available);Assert.Equal("available",menu.AvailabilityStatus);Assert.Equal(1,menu.CheckedSaleQuantity);
        Assert.Equal(1,menu.MinimumCheckoutQuantity);Assert.Equal("available",menu.MinimumCheckoutAvailabilityStatus);
        Assert.Equal(priceRev,menu.RevisionId);Assert.Equal(2500L,menu.UnitCentavos);
        var catalog=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(rev,catalog.RecipeVersionId);Assert.Equal("recipe_driven",catalog.StockStrategy);Assert.True(catalog.Available);
        // Reservation consumes the available floor, not physical quantity.
        await f.Reserve(new(Id(),Id(),rev,new[]{new StockDemand(ingredient,36,1)}));
        menu=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.False(menu.Available);Assert.Equal("insufficient_stock",menu.AvailabilityStatus);
        Assert.Equal(36m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",beans.ItemId)));
        Assert.Equal(priceRev,menu.RevisionId);Assert.Equal(2500L,menu.UnitCentavos);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("sales",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"menu_read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.MenuAsync(w,50,0,t),"catalog_read"));
    }

    [Fact]
    public async Task Recipe_readiness_reports_exact_increment_and_refuses_missing_stock_or_unsupported_one()
    {
        await using var f=await Fixture.Create();var placeholder=await NamedStock(f,true);
        var item=new SaveItem(Id(),Id(),"Milk","ml",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item,t),"stock_setup");
        var version=Id();var recipe=new PublishRecipe(version,Id(),version,"Batch",2,2,new[]{new RecipeIngredient(item.ItemId,1){Unit="L"}});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var row=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"));
        Assert.Equal("ready",row.ReadinessStatus);Assert.Equal(1000m,Assert.Single(row.DemandPerMinimumIncrement).Quantity);
        Assert.Equal(2,row.MinimumCheckoutQuantity);Assert.Equal("ready",row.CheckoutReadinessStatus);
        var variant=Id();
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Batch',100,@l,@i,1,true,@recipe)",
            ("v",variant),("r",Id()),("l",placeholder.LocationId),("i",placeholder.ItemId),("recipe",version));
        var menu=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.False(menu.Available);Assert.Equal("quantity_one_not_supported",menu.AvailabilityStatus);
        Assert.Equal(2,menu.MinimumCheckoutQuantity);Assert.Equal("missing_stock_key",menu.MinimumCheckoutAvailabilityStatus);
        var next=Id();await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{SourceId=next,VersionId=next,MinimumSaleIncrement=1},t),"catalog_write");
        await f.Run("UPDATE sales_catalog SET revision_id=@r,recipe_version_id=@recipe WHERE branch_id=@b AND variant_id=@v",("r",Id()),("recipe",next),("v",variant));
        menu=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.False(menu.Available);Assert.Equal("missing_stock_key",menu.AvailabilityStatus);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item with{SourceId=Id(),ExpectedVersion=0,Active=false},t),"stock_setup");
        menu=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.Equal("inactive_or_missing_ingredient",menu.AvailabilityStatus);
        Assert.All(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"),
            x=>Assert.Equal("inactive_or_missing_ingredient",x.ReadinessStatus));
    }

    [Fact]
    public async Task Catalog_minimum_integer_checkout_quantity_is_exact_and_preserves_frozen_recipe_revision()
    {
        await using var f=await Fixture.Create();
        var key=await NamedStock(f,true);
        await f.Receive(new(Id(),key,100,1000,0,Day));
        var rev=Id();
        var recipe=new PublishRecipe(rev,Id(),rev,"Exact fractional increment",0.3m,0.3m,new[]{new RecipeIngredient(key.ItemId,3)});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var variant=Id();var priceRev=Id();
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Fractional increment',2500,@l,@i,1,true,@recipe)",
            ("v",variant),("r",priceRev),("l",key.LocationId),("i",key.ItemId),("recipe",rev));
        var row=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.False(row.Available);Assert.Equal("quantity_one_not_supported",row.AvailabilityStatus);
        Assert.Equal(3,row.MinimumCheckoutQuantity);Assert.Equal("available",row.MinimumCheckoutAvailabilityStatus);
        var frozen=ReadyRecipe.Publish(new RecipeVersion(rev,StockStrategy.RecipeDriven,Guid.Empty,0.3m,0.3m,new[]{new Demand(key.ItemId,3)})).Freeze(3);
        Assert.Equal(30m,Assert.Single(frozen).Quantity);
        var reserve=new ReserveStock(Id(),Id(),priceRev,new[]{new StockDemand(key,30,1)});
        await f.Reserve(reserve);
        // A new publication must not silently replace the bound immutable version.
        var next=Id();
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{SourceId=next,VersionId=next,Ingredients=new[]{new RecipeIngredient(key.ItemId,9)}},t),"catalog_write");
        var catalog=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CatalogAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(rev,catalog.RecipeVersionId);Assert.Equal(priceRev,catalog.RevisionId);Assert.Equal("available",catalog.MinimumCheckoutAvailabilityStatus);
        Assert.Equal(2500L,catalog.UnitCentavos);
        // Synthetic fixture exercises existing persisted revision transition, not a write API.
        await f.Run("UPDATE sales_catalog SET revision_id=@r,recipe_version_id=@recipe WHERE branch_id=@b AND variant_id=@v",("r",Id()),("recipe",next),("v",variant));
        row=Assert.Single(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        Assert.Equal("insufficient_stock",row.MinimumCheckoutAvailabilityStatus);
        Assert.Equal(priceRev,await f.Scalar<Guid>("SELECT snapshot_id FROM erp_reservation_order WHERE branch_id=@b AND order_id=@o",("o",reserve.OrderId)));
        Assert.Equal(-30m,Assert.Single((await f.Consume(new(Id(),reserve.OrderId,Day))).Effects).QuantityDelta);
        Assert.Equal(70m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        var noInteger=Id();
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,new(noInteger,Id(),noInteger,"No supported checkout quantity",0.999983m,0.999983m,new[]{new RecipeIngredient(key.ItemId,1)}),t),"catalog_write");
        var invalid=Assert.Single((await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read")).Where(x=>x.VersionId==noInteger));
        Assert.Equal("ready",invalid.ReadinessStatus);Assert.Null(invalid.MinimumCheckoutQuantity);Assert.Equal("unsupported_checkout_quantity",invalid.CheckoutReadinessStatus);
    }

    [Fact]
    public async Task Historical_stock_journal_evidence_handles_multi_ingredient_cost_and_mixed_mappings()
    {
        await using var f=await Fixture.Create();
        var first=await NamedStock(f,true);var second=await NamedStock(f);
        await f.Receive(new(Id(),first,10,1000,0,Day));
        await f.Receive(new(Id(),second,10,2000,0,Day));
        var order=Id();await f.Reserve(new(Id(),order,Id(),new[]{new StockDemand(first,2,1),new StockDemand(second,3,1)}));
        var consumed=await f.Consume(new(Id(),order,Day));
        Assert.Equal(800L,consumed.CostCentavos);Assert.Equal(2,consumed.Effects.Count);
        var initial=await f.Tx("erp",(w,t)=>f.Service.LedgerReconciliationAsync(w,t),"journal_read");
        Assert.Equal(2200m,initial.StockValueCentavos);Assert.Equal(0,initial.HistoricalStockJournalMismatchCount);
        Assert.Equal("matched",initial.InventoryStatus);
        var replacement=Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'inventory-next',true,'synthetic')",("id",replacement));
        await f.Run("UPDATE erp_posting_map SET debit_account_id=@id WHERE branch_id=@b AND posting_type='inventory_receipt'",("id",replacement));
        await f.Receive(new(Id(),first,1,100,3,Day));
        var mixed=await f.Tx("erp",(w,t)=>f.Service.LedgerReconciliationAsync(w,t),"journal_read");
        Assert.Equal(2300m,mixed.StockValueCentavos);Assert.Equal(2300m,mixed.StockMovementValueCentavos);
        Assert.Equal(2,mixed.HistoricalInventoryAccountCount);Assert.Equal(0,mixed.HistoricalStockJournalMismatchCount);
        Assert.Equal("historical_mapping_ambiguous",mixed.InventoryStatus);Assert.True(mixed.HasFinancialReconciliationExceptions);
    }

    [Fact]
    public async Task Statement_running_balance_uses_complete_history_and_distinguishes_recorded_date()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,2,600);
        await f.Request(pr);await f.Approve(new(Id(),pr.RequestId,0));
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,600);await f.Order(po);
        var rr=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,2,0,0,Day.AddDays(-1));await f.ReceivePo(rr);
        var invoice=new MatchSupplierInvoice(Id(),Id(),rr.ReceiptId,f.Supplier,"STMT-DATES",600,Day.AddDays(-1));await f.Invoice(invoice);
        var allocation=new AllocateSettlement(Id(),Id(),invoice.InvoiceId,f.Supplier,SettlementKind.PayablePayment,250,0,Day);
        await f.Allocate(allocation);
        var page=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day.AddDays(-1),Day,1,1,t),"finance_read");
        var entry=Assert.Single(page.Entries);Assert.Equal(350m,entry.RunningBalanceCentavos);
        Assert.Equal(Day.AddDays(-1),entry.DocumentBusinessDate);Assert.Equal(Day,entry.ActualPaidDate);
        Assert.Equal(allocation.AllocationId,entry.AllocationId);
        var recorded=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.AllocationsAsync(w,50,0,t),"finance_read"));
        Assert.Equal(recorded.RecordedAt,entry.RecordedAt);Assert.Equal(f.Actor,recorded.ActorId);
        var origin=Assert.Single((await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day.AddDays(-1),Day,1,0,t),"finance_read")).Entries);
        Assert.Null(origin.ActualPaidDate);Assert.Equal(600m,origin.RunningBalanceCentavos);
        var day=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day,Day,1,0,t),"finance_read");
        Assert.Equal(600m,day.OpeningCentavos);Assert.Equal(350m,Assert.Single(day.Entries).RunningBalanceCentavos);
        var reconciliation=await f.Tx("erp",(w,t)=>f.Service.LedgerReconciliationAsync(w,t),"journal_read");
        Assert.Equal(0m,reconciliation.StockMovementDifferenceCentavos);
        Assert.Equal(0,reconciliation.HistoricalStockJournalMismatchCount);Assert.Equal(0,reconciliation.AllocationJournalMismatchCount);
        Assert.False(reconciliation.HasFinancialReconciliationExceptions);
        Assert.Equal("matched",reconciliation.InventoryStatus);Assert.Equal(0,reconciliation.ControlMismatchCount);
        Assert.Equal(0,reconciliation.DocumentAllocationMismatchCount);
        var payable=Assert.Single(reconciliation.Controls,x=>x.Kind=="AP");
        Assert.Equal(0m,payable.DifferenceCentavos);Assert.Equal("matched",payable.Status);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day,Day,50,0,t),"stock_read"));
        var ar=await f.SeedExistingAr(500);
        var collection=new AllocateSettlement(Id(),Id(),ar,f.Customer,SettlementKind.ReceivableCollection,200,0,Day);
        await f.Allocate(collection);
        var arPage=await f.Tx("erp",(w,ct)=>f.Service.PartyStatementAsync(w,f.Customer,"AR",Day,Day,1,1,ct),"finance_read");
        Assert.Equal(300m,arPage.ClosingCentavos);
        var collectionEntry=Assert.Single(arPage.Entries);
        Assert.Equal(300m,collectionEntry.RunningBalanceCentavos);
        Assert.False(collectionEntry.SettlementBeforeDocument);
        Assert.Equal(0,(await f.Tx("erp",(w,ct)=>f.Service.LedgerReconciliationAsync(w,ct),"journal_read")).AllocationJournalMismatchCount);
        Assert.Equal(collection.AllocationId,collectionEntry.AllocationId);
        Assert.Equal(Day,collectionEntry.ActualPaidDate);
        // A later approved mapping is not a reason to reinterpret old stock postings.
        var replacement=Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'replacement-inventory',true,'synthetic')",("id",replacement));
        await f.Run("UPDATE erp_posting_map SET debit_account_id=@id WHERE branch_id=@b AND posting_type='inventory_receipt'",("id",replacement));
        var remapped=await f.Tx("erp",(w,ct)=>f.Service.LedgerReconciliationAsync(w,ct),"journal_read");
        Assert.True(remapped.HistoricalInventoryMappingMismatch);
        Assert.Equal("historical_mapping_ambiguous",remapped.InventoryStatus);
        Assert.True(remapped.HasFinancialReconciliationExceptions);

    }
}
#endif
