#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System.Text.Json;
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Required_modifiers_freeze_price_ingredients_and_kitchen_description_with_original_consumption()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'erp','catalog_write')""",("id",Id()),("actor",f.Manager));
        await f.Sql("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Coffee','each',true,0); INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Bar',true,0)",("i",f.Stock.ItemId),("l",f.Stock.LocationId));
        var revision=Id();var group=Id();var option=Id();
        var configuration=new PublishModifiers(revision,f.Variant,revision,null,new[]{new ModifierGroup(group,"Extra",1,1,new[]{new ModifierOption(option,"Coffee",50,new[]{new ModifierIngredient(f.Stock.LocationId,f.Stock.ItemId,0.5m)})})});
        await f.ConfigureModifiers(configuration);Assert.True((await f.ConfigureModifiers(configuration)).Replayed);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Confirm()); // Required selection cannot be bypassed by old single-item command.
        var line=new CartLine(f.Variant,f.Revision,2){ModifierRevisionId=revision,Modifiers=new[]{new ModifierSelection(group,new[]{option})}};
        var command=new ConfirmCart(f.At(1),f.SaleId,new[]{line});var request=Request();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),command with{Lines=new[]{line with{Modifiers=new[]{new ModifierSelection(group,new[]{option,option})}}}})));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        var sale=Read<SaleView>(await f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,request,command)));
        Assert.Equal(20100,sale.TotalCentavos);Assert.Equal(3m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        var bill=await f.Scalar<string>("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@b");
        using(var json=JsonDocument.Parse(bill))
        {
            var frozen=json.RootElement.GetProperty("lines")[0];Assert.Equal(revision,frozen.GetProperty("modifierRevisionId").GetGuid());
            Assert.Equal(50,frozen.GetProperty("modifiers")[0].GetProperty("unitCentavos").GetInt64());
            Assert.Contains("Extra: Coffee",frozen.GetProperty("description").GetString());
        }
        var next=Id();await f.ConfigureModifiers(configuration with{SourceId=next,RevisionId=next,ExpectedRevisionId=revision,Groups=Array.Empty<ModifierGroup>()});
        Assert.True((await f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,request,command))).Replayed);
        Assert.Equal(bill,await f.Scalar<string>("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),command with{SaleId=Id()})));
        await f.Intent();await f.Complete(Request());await f.Ack();await f.Prepare();
        Assert.Equal(7m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(300m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cogs)));
    }

    [Fact]
    public async Task Optional_modifiers_allow_direct_unmodified_cart_tap_while_rejecting_stale_revision()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'erp','catalog_write')""",("id",Id()),("actor",f.Manager));
        await f.Sql("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Coffee','each',true,0); INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Bar',true,0)",("i",f.Stock.ItemId),("l",f.Stock.LocationId));
        var revision=Id();var group=Id();var option=Id();
        await f.ConfigureModifiers(new PublishModifiers(revision,f.Variant,revision,null,new[]{new ModifierGroup(group,"Add-ons",0,1,new[]{new ModifierOption(option,"Extra Shot",3500,new[]{new ModifierIngredient(f.Stock.LocationId,f.Stock.ItemId,0.5m)})})}));

        // Direct tap with no modifiers and null ModifierRevisionId succeeds when all groups are optional (Minimum == 0)
        var directLine=new CartLine(f.Variant,f.Revision,1);
        var sale=Read<SaleView>(await f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),new ConfirmCart(f.At(1),Id(),new[]{directLine}))));
        Assert.Equal(10000,sale.TotalCentavos);

        // Passing an explicit stale non-null ModifierRevisionId still fails closed
        var staleLine=new CartLine(f.Variant,f.Revision,1){ModifierRevisionId=Id()};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),new ConfirmCart(f.At(1),Id(),new[]{staleLine}))));
    }
}
#endif
