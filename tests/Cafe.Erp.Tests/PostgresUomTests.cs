#if ERP_PLATFORM
using System.Security.Cryptography;
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    private static readonly JsonSerializerOptions UomJson=new(JsonSerializerDefaults.Web);
    private static string UomDigest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,UomJson)));

    // Supplemental persisted legacy-codec regression in the successor. This is not
    // the predecessor-binary upgrade qualification required by R01 C01.
    [Fact]
    public async Task Legacy_outer_and_inner_receipts_use_unchanged_digest_and_replay()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,1000,101);
        var legacy=new {pr.SourceId,pr.RequestId,pr.SupplierId,pr.Key,pr.Quantity,pr.ApprovedCeilingCentavos};
        var key=Id().ToString("D");
        MutationIdentity Identity(string digest)=>new("purchase-request",key,pr.SourceId,pr.RequestId.ToString("D"),digest);
        await using(var db=f.Db())
        {
            var access=new BranchAccess(db);
            var scope=await access.RequireAsync(f.Session,f.Branch,"erp","purchase_request",default)??throw new UnauthorizedAccessException();
            var result=await new PlatformTransactions(db,access).ExecuteMutationAsync(scope,Identity(UomDigest(legacy)),async(w,ct)=>{
                var value=await f.Service.CreateRequestAsync(w,pr,ct);
                await w.AppendEventAsync("erp.purchase-request",JsonSerializer.Serialize(new{resourceId=pr.RequestId},UomJson),ct);
                return JsonSerializer.Serialize(value,UomJson);
            },default);
            Assert.False(result.Replayed);
        }
        var expected=UomDigest(new {actor=f.Actor,branch=f.Branch,feature="erp",action="purchase_request",operation="proc_request",command=legacy});
        Assert.Equal(expected,await f.Scalar<string>("SELECT digest FROM erp_operation_receipt WHERE branch_id=@b AND source_event_id=@id",("id",pr.SourceId)));
        await using(var db=f.Db())
        {
            var prior=await db.Receipts.AsNoTracking().SingleAsync(x=>x.BranchId==f.Branch&&x.SourceId==pr.SourceId);
            Assert.Equal(UomDigest(legacy),prior.Digest);
            var access=new BranchAccess(db);
            var scope=await access.RequireAsync(f.Session,f.Branch,"erp","purchase_request",default)??throw new UnauthorizedAccessException();
            var tx=new PlatformTransactions(db,access);
            var replay=await tx.ExecuteMutationAsync(scope,Identity(UomDigest(pr)),(w,ct)=>throw new InvalidOperationException("Outer replay executed callback"),default);
            Assert.True(replay.Replayed);Assert.Equal(prior.Result,replay.Json);
            await Assert.ThrowsAsync<MutationConflictException>(()=>tx.ExecuteMutationAsync(scope,Identity(UomDigest(pr with{Quantity=1,Unit="kg"})),
                (w,ct)=>throw new InvalidOperationException("Conflicting outer replay executed callback"),default));
        }
        await f.Request(pr);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Request(pr with{Quantity=1,Unit="kg"}));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_purchase_request WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b AND operation='proc_request'"));
    }

    [Fact]
    public async Task Standard_recipe_units_freeze_base_quantities_and_keep_legacy_replay_digest()
    {
        await using var f=await Fixture.Create();
        var beans=new SaveItem(Id(),Id(),"Beans","g",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,beans,t),"stock_setup");
        var source=Id();
        var legacy=new PublishRecipe(source,Id(),source,"Old recipe",1,1,new[]{new RecipeIngredient(beans.ItemId,18)});
        var oldShape=new {legacy.SourceId,legacy.RecipeId,legacy.VersionId,legacy.Description,legacy.MinimumSaleIncrement,legacy.Yield,
            Ingredients=new[]{new {ItemId=beans.ItemId,Quantity=18m}}};
        Assert.Equal(UomDigest(oldShape),UomDigest(legacy));
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,legacy,t),"catalog_write");
        var expected=UomDigest(new {actor=f.Actor,branch=f.Branch,feature="erp",action="catalog_write",operation="proc_recipe_publish",command=oldShape});
        Assert.Equal(expected,await f.Scalar<string>("SELECT digest FROM erp_operation_receipt WHERE branch_id=@b AND source_event_id=@id",("id",source)));
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,legacy,t),"catalog_write");

        var newSource=Id();
        var recipe=new PublishRecipe(newSource,legacy.RecipeId,newSource,"New recipe",1,1,new[]{
            new RecipeIngredient(beans.ItemId,1){Unit="kg"},new RecipeIngredient(beans.ItemId,18){Unit="g"}});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var published=await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read");
        Assert.Equal(new RecipeIngredient(beans.ItemId,1018),Assert.Single(published.Single(x=>x.VersionId==newSource).Ingredients));
        Assert.Equal(new RecipeIngredient(beans.ItemId,18),Assert.Single(published.Single(x=>x.VersionId==source).Ingredients));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{
            Ingredients=new[]{new RecipeIngredient(beans.ItemId,1000){Unit="g"},recipe.Ingredients[1]}},t),"catalog_write"));
        foreach(var bad in new[]{new RecipeIngredient(beans.ItemId,1){Unit="L"},new RecipeIngredient(Id(),1){Unit="g"}})
        {
            var id=Id();
            await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{
                SourceId=id,VersionId=id,Ingredients=new[]{bad}},t),"catalog_write"));
        }
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_recipe_version WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Standard_piece_alias_and_mixed_legacy_recipe_lines_are_exact()
    {
        await using var f=await Fixture.Create();
        var cups=new SaveItem(Id(),Id(),"Cups","each",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,cups,t),"stock_setup");
        var source=Id();
        var recipe=new PublishRecipe(source,Id(),source,"Cup usage",1,1,new[]{
            new RecipeIngredient(cups.ItemId,2){Unit="piece"},new RecipeIngredient(cups.ItemId,1){Unit="each"},
            new RecipeIngredient(cups.ItemId,1)});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var published=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(new RecipeIngredient(cups.ItemId,4),Assert.Single(published.Ingredients));
        foreach(var bad in new[]{0m,-1m,0.0000001m,StockRules.MaxQuantity+0.000001m})
        {
            var id=Id();
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{
                SourceId=id,VersionId=id,Ingredients=new[]{new RecipeIngredient(cups.ItemId,bad){Unit="piece"}}},t),"catalog_write"));
        }
        var inexact=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{
            SourceId=inexact,VersionId=inexact,Yield=3,Ingredients=new[]{new RecipeIngredient(cups.ItemId,1){Unit="piece"}}},t),"catalog_write"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_recipe_version WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Standard_single_purchase_units_partial_receipts_keep_original_value_and_replay()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var item=new SaveItem(Id(),f.Key.ItemId,"Milk","ml",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item,t),"stock_setup");
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,12,101){Unit="L"};
        var oldPr=new {pr.SourceId,pr.RequestId,pr.SupplierId,pr.Key,pr.Quantity,pr.ApprovedCeilingCentavos};
        Assert.Equal(UomDigest(oldPr),UomDigest(pr with{Unit=null}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Request(pr with{Unit="kg"}));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Request(pr with{Unit="pack"}));
        // Entered precision is checked even if multiplying by 1000 could make it representable.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>f.Request(pr with{Quantity=0.0000001m}));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.CreateRequestAsync(w,pr,t),"stock_read"));
        await f.Request(pr);await f.Request(pr);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Request(pr with{Quantity=12000,Unit="ml"}));
        Assert.Equal(12000m,await f.Scalar<decimal>("SELECT quantity FROM erp_purchase_request WHERE branch_id=@b AND request_id=@id",("id",pr.RequestId)));
        var approval=new ApprovePurchaseRequest(Id(),pr.RequestId,0);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Approve(approval,true));
        await f.Approve(approval);
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,101);await f.Order(po);
        var first=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,5,0,0,Day){Unit="L"};
        var oldRr=new {first.SourceId,first.ReceiptId,first.OrderId,first.Quantity,first.ExpectedOrderVersion,first.ExpectedStockVersion,first.BusinessDate};
        Assert.Equal(UomDigest(oldRr),UomDigest(first with{Unit=null}));
        var r1=await f.ReceivePo(first);
        Assert.Equal(42L,r1.CostCentavos);Assert.Equal(5000m,Assert.Single(r1.Effects).QuantityDelta);
        Assert.Equal(r1.JournalId,(await f.ReceivePo(first)).JournalId);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(first with{Quantity=5000,Unit="ml"}));
        var second=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,7,1,1,Day){Unit="L"};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(second with{Quantity=8}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(second with{ExpectedStockVersion=0}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(second with{ExpectedOrderVersion=0}));
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(second));
        Assert.Equal(r1.JournalId,(await f.ReceivePo(first)).JournalId);
        Assert.Equal(5000m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Run("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        var r2=await f.ReceivePo(second);
        Assert.Equal(59L,r2.CostCentavos);Assert.Equal(7000m,Assert.Single(r2.Effects).QuantityDelta);
        Assert.Equal(12000m,await f.Scalar<decimal>("SELECT received_qty FROM erp_purchase_order WHERE branch_id=@b"));
        Assert.Equal(101L,await f.Scalar<long>("SELECT received_centavos FROM erp_purchase_order WHERE branch_id=@b"));
        Assert.Equal(12000m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(101L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b"));
        Assert.Equal(101m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a",("a",f.Inventory)));
    }

    [Fact]
    public async Task Standard_grouped_purchase_units_are_atomic_and_residual_cost_is_conserved()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var item=new SaveItem(Id(),f.Key.ItemId,"Milk","ml",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item,t),"stock_setup");
        var other=await NamedStock(f);
        var pr1=new PurchaseRequest(Id(),Guid.Parse("00000000-0000-0000-0000-000000000001"),f.Supplier,f.Key,12,101){Unit="L"};
        var pr2=new PurchaseRequest(Id(),Guid.Parse("00000000-0000-0000-0000-000000000002"),f.Supplier,other,1,201){Unit="kg"};
        var request=new CreatePurchaseBatch(Id(),Id(),f.Supplier,new[]{pr1,pr2});
        var oldShape=new {request.SourceId,request.BatchId,request.SupplierId,Lines=request.Lines.Select(x=>new {
            x.SourceId,x.RequestId,x.SupplierId,x.Key,x.Quantity,x.ApprovedCeilingCentavos}).ToArray()};
        Assert.Equal(UomDigest(oldShape),UomDigest(request with{Lines=request.Lines.Select(x=>x with{Unit=null}).ToArray()}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.CreatePurchaseBatchAsync(w,request with{
            Lines=new[]{pr1,pr2 with{Unit="L"}}},t),"purchase_request"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_purchase_request WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b AND operation IN ('proc_request','proc_batch_request')"));
        await f.Tx("erp",(w,t)=>f.Service.CreatePurchaseBatchAsync(w,request,t),"purchase_request");
        await f.Tx("erp",(w,t)=>f.Service.CreatePurchaseBatchAsync(w,request with{Lines=request.Lines.Reverse().ToArray()},t),"purchase_request");
        var approvals=new ApprovePurchaseBatch(Id(),request.BatchId,new[]{new ApprovePurchaseRequest(Id(),pr1.RequestId,0),new ApprovePurchaseRequest(Id(),pr2.RequestId,0)});
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.ApprovePurchaseBatchAsync(w,approvals,t),"approve_purchase"));
        await f.Tx("erp",(w,t)=>f.Service.ApprovePurchaseBatchAsync(w,approvals,t),"approve_purchase",f.ManagerSession);
        var po1=new CreatePurchaseOrder(Id(),Guid.Parse("00000000-0000-0000-0000-000000000003"),pr1.RequestId,1,101);
        var po2=new CreatePurchaseOrder(Id(),Guid.Parse("00000000-0000-0000-0000-000000000004"),pr2.RequestId,1,201);
        var order=new OrderPurchaseBatch(Id(),Id(),request.BatchId,new[]{po1,po2});
        await f.Tx("erp",(w,t)=>f.Service.OrderPurchaseBatchAsync(w,order,t),"purchase_order");
        var rr1=new ReceivePurchaseOrder(Id(),Id(),po1.OrderId,5,0,0,Day){Unit="L"};
        var rr2=new ReceivePurchaseOrder(Id(),Id(),po2.OrderId,250,0,0,Day){Unit="g"};
        var first=new ReceivePurchaseBatch(Id(),Id(),order.BatchId,new[]{rr1,rr2});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,first with{
            Lines=new[]{rr1,rr2 with{Quantity=2,Unit="kg"}}},t),"purchase_receive"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b AND operation IN ('proc_receipt','proc_batch_receipt')"));
        var received=await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,first,t),"purchase_receive");
        Assert.Equal(92L,received.CostCentavos);Assert.Equal(2,received.RelatedJournalIds!.Count);
        var replay=await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,first with{Lines=first.Lines.Reverse().ToArray()},t),"purchase_receive");
        Assert.Equal(received.RelatedJournalIds!.ToArray(),replay.RelatedJournalIds!.ToArray());
        var final=new ReceivePurchaseBatch(Id(),Id(),order.BatchId,new[]{
            new ReceivePurchaseOrder(Id(),Id(),po1.OrderId,7,1,1,Day){Unit="L"},
            new ReceivePurchaseOrder(Id(),Id(),po2.OrderId,0.75m,1,1,Day){Unit="kg"}});
        Assert.Equal(210L,(await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,final,t),"purchase_receive")).CostCentavos);
        Assert.Equal(12000m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",f.Key.ItemId)));
        Assert.Equal(1000m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",other.ItemId)));
        Assert.Equal(302m,await f.Scalar<decimal>("SELECT sum(value_centavos) FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(4L,await f.Scalar<long>("SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b"));
    }
}
#endif
