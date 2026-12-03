#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System.Text.Json;
using Cafe.Api.Modules.Sales;
using Npgsql;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Menu_codes_are_unique_until_explicitly_cleared_and_sale_labels_remain_historical()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'erp','catalog_write')""",("id",Id()),("actor",f.Manager));
        var revision=Id();var initial=new PublishMenuLabel(revision,f.Variant,revision,null,"Latte","Coffee","Small",null,null);
        await f.ConfigureLabel(initial);
        var coded=Id();var label=initial with{SourceId=coded,RevisionId=coded,ExpectedRevisionId=revision,Sku=" latte-s ",Barcode=" 12345 "};
        await f.ConfigureLabel(label);Assert.True((await f.ConfigureLabel(label)).Replayed);
        var other=Id();await f.Sql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@b,@v,@r,'Other',10000,@l,@i,1,false)",("v",other),("r",Id()),("l",f.Stock.LocationId),("i",f.Stock.ItemId));
        var collision=Id();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ConfigureLabel(label with{SourceId=collision,RevisionId=collision,ExpectedRevisionId=null,VariantId=other,Sku="OTHER"}));
        var databaseFailure=await Assert.ThrowsAsync<PostgresException>(()=>f.Sql("INSERT INTO sales_menu_label(branch_id,variant_id,revision_id,product_name,category,size,barcode,actor) VALUES(@b,@v,@r,'Other','Coffee','Large','12345',@actor)",("v",other),("r",Id()),("actor",f.Manager)));
        Assert.Contains("Current SKU or barcode already assigned",databaseFailure.MessageText);
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM sales_menu_label WHERE branch_id=@b"));
        await f.Confirm();
        var bill=await f.Scalar<string>("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@b");
        using(var json=JsonDocument.Parse(bill))
        {
            var line=json.RootElement.GetProperty("lines")[0];Assert.Equal("Latte — Small",line.GetProperty("description").GetString());
            var frozen=line.GetProperty("menuLabel");Assert.Equal("Coffee",frozen.GetProperty("category").GetString());Assert.Equal("LATTE-S",frozen.GetProperty("sku").GetString());Assert.Equal("12345",frozen.GetProperty("barcode").GetString());
        }
        var cleared=Id();await f.ConfigureLabel(label with{SourceId=cleared,RevisionId=cleared,ExpectedRevisionId=coded,Category="Changed",Size="Renamed",Sku=null,Barcode=null});
        var reassigned=Id();await f.ConfigureLabel(label with{SourceId=reassigned,RevisionId=reassigned,ExpectedRevisionId=null,VariantId=other});
        Assert.Equal(bill,await f.Scalar<string>("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(4L,await f.Scalar<long>("SELECT count(*) FROM sales_menu_label WHERE branch_id=@b"));
        var stale=Id();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ConfigureLabel(label with{SourceId=stale,RevisionId=stale}));
    }
}
#endif
