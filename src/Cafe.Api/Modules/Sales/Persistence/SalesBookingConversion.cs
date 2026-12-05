using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;
public sealed record ConvertBooking(Guid SourceId,Guid BookingId,long ExpectedBookingVersion,Guid CommitmentId,Custody Custody,Guid SaleId,Guid ReleaseSourceId,Guid ReservationSourceId);
public sealed record BookingConversionRow(Guid BookingId,Guid CommitmentId,Guid SaleId,string SaleState,long SaleVersion,long TotalCentavos);
public sealed partial class SalesTransactions
{
    private sealed record BookingPromise(CartLine? CartLine,Guid VariantId,Guid RevisionId,int Quantity,long QuotedTotalCentavos);
    private static async Task RequireBookingNotConverted(Sql s,Guid booking)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking_conversion WHERE branch_id=@b AND booking_id=@id)",r=>r.GetBoolean(0),("id",Id(booking))),"Booking already converted; manage the linked sale through original sale authorities");
#else
        await Task.CompletedTask;
#endif
    }
    public Task<MutationOutcome> ConvertBookingAsync(BranchScope scope,SalesRequest r,ConvertBooking c,CancellationToken ct=default)
    {
        BookingStockEnabled();if(scope.Feature!="sales"||scope.Action!="confirm-cart")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("booking-convert",r.Key,Id(r.SourceId),Id(c.SaleId).ToString("D"),Digest(c)),async(w,t)=>{
            try
            {
                // Primary checkout authority also protects receipt replay. New effects additionally require
                // permission to revise the booking and inspect the menu, rechecked inside this branch transaction.
                if(await access.RequireAsync(scope.SessionId,scope.BranchId,"sales","booking-revise",t) is null||await access.RequireAsync(scope.SessionId,scope.BranchId,"sales","menu.read",t) is null)throw new UnauthorizedAccessException();
                Must(c.SourceId==r.SourceId,"Exact conversion source required");
                var sources=new[]{Id(c.SourceId),Id(c.ReleaseSourceId),Id(c.ReservationSourceId)};Must(sources.Distinct().Count()==3,"Distinct conversion effect identities required");
                var s=new Sql(w,t);await RequireBookingNotConverted(s,c.BookingId);
                var future=await s.One("SELECT starts_at>now() FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND version=@version AND state='Reserved' AND ends_at>now() FOR UPDATE",x=>x.GetBoolean(0),("id",Id(c.BookingId)),("version",c.ExpectedBookingVersion));
                var promise=await s.One("SELECT c.snapshot::text FROM sales_booking_stock c LEFT JOIN sales_booking_stock_release r USING(branch_id,commitment_id) WHERE c.branch_id=@b AND c.booking_id=@booking AND c.commitment_id=@commitment AND r.commitment_id IS NULL",x=>JsonSerializer.Deserialize<BookingPromise>(x.GetString(0),Json)??throw new InvalidOperationException("Missing frozen booking promise"),("booking",c.BookingId),("commitment",Id(c.CommitmentId)));
                Must(!await s.One("SELECT EXISTS(SELECT 1 FROM erp_operation_receipt WHERE branch_id=@b AND source_event_id IN (@release,@reserve))",x=>x.GetBoolean(0),("release",c.ReleaseSourceId),("reserve",c.ReservationSourceId)),"Conversion effect identity already used");
                var line=promise.CartLine??new(promise.VariantId,promise.RevisionId,promise.Quantity);
                // Both effects remain under the caller's serializable branch transaction; a stale price,
                // modifier, custody or shortage rolls the original booking reservation back intact.
                await ReleaseBookingStockCore(w,s,c.BookingId,c.ReleaseSourceId,"Converted to original Sales order "+c.SaleId.ToString("D"),t);
                var sale=(SaleView)await FreezeCart(w,s,new(c.ReservationSourceId,r.Key),c.Custody,c.SaleId,new[]{line},t);
                Must(sale.TotalCentavos==promise.QuotedTotalCentavos,"Booking quote changed; release and requote explicitly");
                await s.Change("INSERT INTO sales_booking_conversion(branch_id,booking_id,commitment_id,sale_id,source_id,release_source_id,reservation_source_id,actor) VALUES(@b,@booking,@commitment,@sale,@source,@release,@reserve,@actor)",("booking",c.BookingId),("commitment",c.CommitmentId),("sale",c.SaleId),("source",c.SourceId),("release",c.ReleaseSourceId),("reserve",c.ReservationSourceId),("actor",s.Actor));
                if(future)await s.Change("UPDATE sales_booking SET version=version+1 WHERE branch_id=@b AND booking_id=@booking AND version=@version",("booking",c.BookingId),("version",c.ExpectedBookingVersion));
                w.AppendAudit("sales.confirm-cart",c.SaleId.ToString("D"),"Unpaid sale frozen from original booking promise",c.SourceId.ToString("D"));
                w.AppendAudit("sales.booking-convert",c.BookingId.ToString("D"),"Original stock promise transferred atomically to unpaid sale",c.SourceId.ToString("D"));
                await w.AppendEventAsync("sales.booking-convert",JsonSerializer.Serialize(new{c.BookingId,c.CommitmentId,c.SaleId},Json),t);
                return JsonSerializer.Serialize(sale,Json);
            }
            catch(OverflowException){throw new ArgumentException("Quantity or monetary limit exceeded");}
        },ct);
    }
    public Task<List<BookingConversionRow>> BookingConversionsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        BookingStockEnabled();if(w.Scope.Feature!="sales"||w.Scope.Action!="booking.read")throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("SELECT c.booking_id,c.commitment_id,c.sale_id,o.state,o.version,(o.bill_snapshot->>'total')::bigint FROM sales_booking_conversion c JOIN sales_order o USING(branch_id,sale_id) WHERE c.branch_id=@b ORDER BY c.created_at DESC,c.booking_id LIMIT @limit OFFSET @offset",r=>new BookingConversionRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),r.GetInt64(4),r.GetInt64(5)),("limit",limit),("offset",offset));
    }
}
