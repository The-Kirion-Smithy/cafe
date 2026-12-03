#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Booking_modifiers_transfer_to_sale_without_double_reservation_and_failed_conversion_keeps_promise()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'erp','catalog_write')""",("id",Id()),("actor",f.Manager));
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','menu.read')""",("id",Id()),("actor",f.Cashier));
        await f.Sql("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Coffee','each',true,0); INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Bar',true,0)",("i",f.Stock.ItemId),("l",f.Stock.LocationId));
        var modifierRevision=Id();var group=Id();var option=Id();
        await f.ConfigureModifiers(new(modifierRevision,f.Variant,modifierRevision,null,new[]{new ModifierGroup(group,"Extra",1,1,new[]{new ModifierOption(option,"Coffee",50,new[]{new ModifierIngredient(f.Stock.LocationId,f.Stock.ItemId,0.5m)})})}));
        var resource=Id();await f.Call("booking-resource-save",(s,a)=>s.SaveBookingResourceAsync(a,Request(),new(resource,null,"Event cart","CoffeeCart",10,true)),f.Manager);
        var booking=Id();var start=DateTimeOffset.UtcNow.AddDays(2);await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),new(booking,resource,0,"CoffeeCart","Customer","555",start,start.AddHours(1),2,"Venue","No deposit")));
        var commitment=Id();var stockRequest=Request();
        var promise=new CommitBookingStock(stockRequest.SourceId,booking,1,commitment,f.Variant,f.Revision,4){ModifierRevisionId=modifierRevision,Modifiers=new[]{new ModifierSelection(group,new[]{option})}};
        await f.Call("booking-reserve",(s,a)=>s.CommitBookingStockAsync(a,stockRequest,promise));
        Assert.Equal(6m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        var request=Request();var conversion=new ConvertBooking(request.SourceId,booking,2,commitment,f.At(99),f.SaleId,Id(),Id());
        await f.Sql("DELETE FROM branch_grants WHERE \"BranchId\"=@b AND \"ActorId\"=@actor AND \"Feature\"='sales' AND \"Action\"='booking-revise'",("actor",f.Cashier));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,request,conversion)));
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','booking-revise')""",("id",Id()),("actor",f.Cashier));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,request,conversion)));
        Assert.Equal(6m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_booking_stock_release WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        var adopted=Request();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,adopted,conversion with{SourceId=adopted.SourceId,Custody=f.At(1),ReservationSourceId=stockRequest.SourceId})));
        conversion=conversion with{Custody=f.At(1)};
        var sale=Read<SaleView>(await f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,request,conversion)));
        Assert.Equal(40200,sale.TotalCentavos);Assert.True((await f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,request,conversion))).Replayed);
        Assert.Equal(6m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_booking_stock_release WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_booking_conversion WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_tender WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,Request(),new(booking,3,"Cannot cancel linked sale through calendar"))));
        await f.Intent(50000);await f.Complete(Request());await f.Ack();await f.Prepare();
        Assert.Equal(4m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(600m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cogs)));
        var later=Id();await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),new(later,resource,0,"CoffeeCart","Later customer","555",start.AddHours(2),start.AddHours(3),2,"Venue","No deposit")));
        var laterRequest=Request();var laterCommitment=Id();await f.Call("booking-reserve",(s,a)=>s.CommitBookingStockAsync(a,laterRequest,promise with{SourceId=laterRequest.SourceId,BookingId=later,CommitmentId=laterCommitment,Quantity=2}));
        var changed=Id();await f.ConfigureModifiers(new(changed,f.Variant,changed,modifierRevision,Array.Empty<ModifierGroup>()));
        var stale=Request();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,stale,new(stale.SourceId,later,2,laterCommitment,f.At(3),Id(),Id(),Id()))));
        Assert.Equal(3m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_booking_stock_release WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        await f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,Request(),new(later,2,"Cancel stale promise")));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
    }
}
#endif
