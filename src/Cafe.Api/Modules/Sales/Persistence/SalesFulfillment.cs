using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// Qualification-only contracts. Rates are immutable revisions; no client fee or accounting policy.
public sealed record DeliveryFee(Guid RateRevisionId,long FeeCentavos);
public sealed record PublishDeliveryRate(Guid RevisionId,string Description,long FeeCentavos);
public sealed record DisableDeliveryRate(Guid RevisionId);
public sealed record ConfirmDelivery(Custody Custody,Guid SaleId,IReadOnlyList<CartLine> Lines,Guid RateRevisionId,string Recipient,string Contact,string Address);
public sealed record AssignDelivery(Guid SaleId,long Version,Guid AssigneeId);
public sealed record RecoverDelivery(Guid SaleId,long Version,long SaleVersion,Guid AssigneeId,string Reason,string ReturnEvidenceReference);
public sealed record DeliveryStep(Guid SaleId,long Version,long SaleVersion,string Reason);
public sealed record DeliveryView(Guid SaleId,long Version,string State,Guid? AssigneeId,long FeeCentavos);
public sealed record SaveBookingResource(Guid ResourceId,long? ExpectedVersion,string Name,string Kind,int Capacity,bool Enabled);
public sealed record ReserveBooking(Guid BookingId,Guid ResourceId,long ResourceVersion,string Kind,string CustomerName,string Contact,DateTimeOffset StartsAt,DateTimeOffset EndsAt,int Headcount,string Location,string Notes);
public sealed record ReviseBooking(Guid BookingId,long Version,Guid ResourceId,long ResourceVersion,string Kind,string CustomerName,string Contact,DateTimeOffset StartsAt,DateTimeOffset EndsAt,int Headcount,string Location,string Notes);
public sealed record CancelBooking(Guid BookingId,long Version,string Reason);
public sealed record BookingView(Guid BookingId,Guid ResourceId,long Version,string Kind,string State,DateTimeOffset StartsAt,DateTimeOffset EndsAt,int Headcount);
public sealed record BookingResourceView(Guid ResourceId,long Version,string Kind,string Name,int Capacity,bool Enabled);

public sealed partial class SalesTransactions
{
    private sealed record DeliveryRow(Guid Rate,long Fee,string State,long Version,Guid? Assignee);
    private sealed record ResourceRow(string Kind,int Capacity,long Version,bool Enabled);
    private static string Bounded(string value,int max)
        =>string.IsNullOrWhiteSpace(value)||value.Trim().Length>max?throw new ArgumentException("Required bounded text"):value.Trim();
    public Task<MutationOutcome> PublishDeliveryRateAsync(BranchScope scope,SalesRequest r,PublishDeliveryRate c,CancellationToken ct=default)=>Run(scope,r,"delivery-rate-publish",c.RevisionId,c,async(w,s,t)=>{
        Must(c.FeeCentavos>=0,"Negative delivery fee");
        await s.Change("INSERT INTO sales_delivery_rate(branch_id,revision_id,description,fee_centavos,enabled) VALUES(@b,@id,@description,@fee,true)",("id",Id(c.RevisionId)),("description",Bounded(c.Description,160)),("fee",c.FeeCentavos));
        return new{c.RevisionId,c.FeeCentavos,enabled=true};
    },ct);
    public Task<MutationOutcome> DisableDeliveryRateAsync(BranchScope scope,SalesRequest r,DisableDeliveryRate c,CancellationToken ct=default)=>Run(scope,r,"delivery-rate-disable",c.RevisionId,c,async(w,s,t)=>{
        await s.Change("UPDATE sales_delivery_rate SET enabled=false WHERE branch_id=@b AND revision_id=@id AND enabled",("id",c.RevisionId));
        return new{c.RevisionId,enabled=false};
    },ct);
    public Task<MutationOutcome> ConfirmDeliveryAsync(BranchScope scope,SalesRequest r,ConfirmDelivery c,CancellationToken ct=default)=>Run(scope,r,"confirm-delivery",c.SaleId,c,async(w,s,t)=>{
        var recipient=Bounded(c.Recipient,160);var contact=Bounded(c.Contact,100);var address=Bounded(c.Address,500);
        var fee=await s.One("SELECT fee_centavos FROM sales_delivery_rate WHERE branch_id=@b AND revision_id=@id AND enabled FOR SHARE",x=>x.GetInt64(0),("id",Id(c.RateRevisionId)));
        Must(fee>=0,"Invalid configured fee");
        var result=await FreezeCart(w,s,r,c.Custody,c.SaleId,c.Lines,t,new DeliveryFee(c.RateRevisionId,fee));
        await s.Change("INSERT INTO sales_delivery(branch_id,sale_id,rate_revision_id,fee_centavos,recipient,contact,address,state,version) VALUES(@b,@sale,@rate,@fee,@recipient,@contact,@address,'Pending',1)",("sale",c.SaleId),("rate",c.RateRevisionId),("fee",fee),("recipient",recipient),("contact",contact),("address",address));
        return result;
    },ct);
    private static Task<DeliveryRow> DeliveryBy(Sql s,Guid sale)=>s.One("SELECT rate_revision_id,fee_centavos,state,version,assignee_id FROM sales_delivery WHERE branch_id=@b AND sale_id=@sale FOR UPDATE",x=>new DeliveryRow(x.GetGuid(0),x.GetInt64(1),x.GetString(2),x.GetInt64(3),x.IsDBNull(4)?null:x.GetGuid(4)),("sale",sale));
    private static void MatchDelivery(Order o,DeliveryRow d,long version)
        =>Must(o.Bill.Delivery is { } fee&&fee.RateRevisionId==d.Rate&&fee.FeeCentavos==d.Fee&&d.Version==version,"Frozen delivery or version mismatch");
    private static async Task EligibleDriver(PlatformWork w,Sql s,Guid actor,CancellationToken t)
    {
        Id(actor);
        if(!await w.Db.Members.AnyAsync(m=>m.BranchId==s.Branch&&m.ActorId==actor&&m.Enabled,t) ||
           !await w.Db.Features.AnyAsync(f=>f.BranchId==s.Branch&&f.Feature=="sales"&&f.Enabled,t))
            throw new UnauthorizedAccessException("Driver membership or feature unavailable");
        foreach(var grant in new[]{"delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"})
            if(!await IamPolicy.HasGrantAsync(w.Db,actor,s.Branch,"sales",grant,t))throw new UnauthorizedAccessException("Driver lacks effective delivery grants");
    }
    public Task<MutationOutcome> AssignDeliveryAsync(BranchScope scope,SalesRequest r,AssignDelivery c,CancellationToken ct=default)=>Run(scope,r,"delivery-assign",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);var d=await DeliveryBy(s,o.Id);MatchDelivery(o,d,c.Version);
        Must(o.State is "Confirmed" or "Preparing" or "Ready","Order not assignable");await Paid(s,o);await NoPending(s,o.Shift);
        Must(d.State is "Pending" or "Assigned","Delivery not assignable");
        await EligibleDriver(w,s,c.AssigneeId,t);
        await s.Change("UPDATE sales_delivery SET assignee_id=@assignee,state='Assigned',version=version+1 WHERE branch_id=@b AND sale_id=@sale AND version=@v",("assignee",c.AssigneeId),("sale",o.Id),("v",d.Version));
        return new DeliveryView(o.Id,checked(d.Version+1),"Assigned",c.AssigneeId,d.Fee);
    },ct);
    private Task<MutationOutcome> DeliveryTransition(BranchScope scope,SalesRequest r,DeliveryStep c,string action,string from,string to,CancellationToken ct)=>Run(scope,r,action,c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);var d=await DeliveryBy(s,o.Id);MatchDelivery(o,d,c.Version);
        Must(o.State=="Ready"&&o.Version==c.SaleVersion&&d.State==from&&d.Assignee==s.Actor,"Assigned operator/current ready order required");
        await EligibleDriver(w,s,s.Actor,t);await Paid(s,o);await NoPending(s,o.Shift);var sh=await ShiftBy(s,o.Shift);Must(sh.State=="Open","Shift closed");
        var reason=Reason(c.Reason);
        await s.Change("UPDATE sales_delivery SET state=@state,version=version+1,reason=@reason WHERE branch_id=@b AND sale_id=@sale AND version=@v",("state",to),("reason",reason),("sale",o.Id),("v",d.Version));
        if(to=="Delivered")await Bump(s,o,"Fulfilled");
        await w.AppendEventAsync("sales.delivery-"+to.ToLowerInvariant(),JsonSerializer.Serialize(new{saleId=o.Id,state=to},Json),t);
        return new DeliveryView(o.Id,checked(d.Version+1),to,d.Assignee,d.Fee);
    },ct);
    public Task<MutationOutcome> DispatchDeliveryAsync(BranchScope scope,SalesRequest r,DeliveryStep c,CancellationToken ct=default)=>DeliveryTransition(scope,r,c,"delivery-dispatch","Assigned","Dispatched",ct);
    public Task<MutationOutcome> DeliverAsync(BranchScope scope,SalesRequest r,DeliveryStep c,CancellationToken ct=default)=>DeliveryTransition(scope,r,c,"delivery-deliver","Dispatched","Delivered",ct);
    public Task<MutationOutcome> FailDeliveryAsync(BranchScope scope,SalesRequest r,DeliveryStep c,CancellationToken ct=default)=>DeliveryTransition(scope,r,c,"delivery-fail","Dispatched","Failed",ct);
    public Task<MutationOutcome> RecoverDeliveryAsync(BranchScope scope,SalesRequest r,RecoverDelivery c,CancellationToken ct=default)=>Run(scope,r,"delivery-recover",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);var d=await DeliveryBy(s,o.Id);MatchDelivery(o,d,c.Version);
        Must(o.State=="Ready"&&o.Version==c.SaleVersion&&d.State=="Failed"&&d.Assignee.HasValue&&d.Assignee!=s.Actor,"Independent supervised failed delivery recovery required");
        await Paid(s,o);await NoPending(s,o.Shift);
        var sh=await ShiftBy(s,o.Shift);Must(sh.State=="Open","Shift closed");
        await EligibleDriver(w,s,c.AssigneeId,t);
        var reason=Reason(c.Reason);var evidence=Bounded(c.ReturnEvidenceReference,160);
        // A supervised failure is bound to its immutable dispatch review; ordinary failures remain unchanged.
        Must(await s.One("""
            SELECT NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_resolution WHERE branch_id=@b AND sale_id=@sale AND delivery_version=@prior)
            OR EXISTS(SELECT 1 FROM sales_delivery_recovery_resolution r JOIN sales_delivery_recovery_review e ON e.branch_id=r.branch_id AND e.review_id=r.review_id
              WHERE r.branch_id=@b AND r.sale_id=@sale AND r.delivery_version=@prior AND e.evidence_reference=@evidence AND e.observation='ReturnedOriginalSuitable')
            """,x=>x.GetBoolean(0),("sale",o.Id),("prior",d.Version-1),("evidence",evidence)),"Supervised retry requires original return evidence");
        // Attestation that the original goods returned to controlled custody and remain suitable
        // for retry. No new goods, stock consumption, fee, journal or fictitious fulfillment.
        await s.Change("UPDATE sales_delivery SET state='Assigned',assignee_id=@assignee,version=version+1,reason=@reason WHERE branch_id=@b AND sale_id=@sale AND state='Failed' AND version=@v",("assignee",c.AssigneeId),("reason",reason),("sale",o.Id),("v",d.Version));
        w.AppendAudit("sales.delivery-recovery",o.Id.ToString("D"),JsonSerializer.Serialize(new{previousAssignee=d.Assignee,newAssignee=c.AssigneeId,previousVersion=d.Version,reason,returnEvidenceReference=evidence},Json),r.SourceId.ToString("D"));
        await w.AppendEventAsync("sales.delivery-reassigned",JsonSerializer.Serialize(new{saleId=o.Id,state="Assigned"},Json),t);
        return new DeliveryView(o.Id,checked(d.Version+1),"Assigned",c.AssigneeId,d.Fee);
    },ct);
    private static async Task CancelDeliveryOnVoid(Sql s,Order o)
    {
        if(o.Bill.Delivery is null)return;
        var d=await DeliveryBy(s,o.Id);MatchDelivery(o,d,d.Version);
        Must(d.State is "Pending" or "Assigned","Dispatched delivery requires separate recovery");
        await s.Change("UPDATE sales_delivery SET state='Cancelled',version=version+1,reason='Approved order cancellation' WHERE branch_id=@b AND sale_id=@sale AND version=@v",("sale",o.Id),("v",d.Version));
    }

    // Exclusive resource calendar only. No deposit, quote acceptance, credit, sale or inventory
    // effect is implied by a reservation. Those require separate qualified financial workflows.
    private static string BookingKind(string kind)=>kind is "Booking" or "Event" or "CoffeeCart"?kind:throw new ArgumentException("Unsupported reservation kind");
    public Task<MutationOutcome> SaveBookingResourceAsync(BranchScope scope,SalesRequest r,SaveBookingResource c,CancellationToken ct=default)=>Run(scope,r,"booking-resource-save",c.ResourceId,c,async(w,s,t)=>{
        var kind=BookingKind(c.Kind);var name=Bounded(c.Name,160);Must(c.Capacity is >0 and <=10000,"Invalid resource capacity");
        if(c.ExpectedVersion is null)
            await s.Change("INSERT INTO sales_booking_resource(branch_id,resource_id,name,kind,capacity,enabled,version) VALUES(@b,@id,@name,@kind,@capacity,@enabled,0)",("id",c.ResourceId),("name",name),("kind",kind),("capacity",c.Capacity),("enabled",c.Enabled));
        else
        {
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking WHERE branch_id=@b AND resource_id=@id AND state='Reserved' AND ends_at>now() AND (kind<>@kind OR headcount>@capacity OR NOT @enabled))",x=>x.GetBoolean(0),("id",c.ResourceId),("kind",kind),("capacity",c.Capacity),("enabled",c.Enabled)),"Resource has incompatible active reservations");
            await s.Change("UPDATE sales_booking_resource SET name=@name,capacity=@capacity,enabled=@enabled,version=version+1 WHERE branch_id=@b AND resource_id=@id AND kind=@kind AND version=@v",("id",c.ResourceId),("name",name),("kind",kind),("capacity",c.Capacity),("enabled",c.Enabled),("v",c.ExpectedVersion));
        }
        return new BookingResourceView(c.ResourceId,c.ExpectedVersion is long v?checked(v+1):0,kind,name,c.Capacity,c.Enabled);
    },ct);
    private static async Task ValidateBooking(Sql s,Guid booking,Guid resource,long revision,string kind,DateTimeOffset start,DateTimeOffset end,int headcount)
    {
        Must(start>=DateTimeOffset.UtcNow&&end>start&&end-start<=TimeSpan.FromDays(31),"Invalid future booking interval");
        var row=await s.One("SELECT kind,capacity,version,enabled FROM sales_booking_resource WHERE branch_id=@b AND resource_id=@id FOR UPDATE",x=>new ResourceRow(x.GetString(0),x.GetInt32(1),x.GetInt64(2),x.GetBoolean(3)),("id",Id(resource)));
        Must(row.Enabled&&row.Version==revision&&row.Kind==BookingKind(kind)&&headcount>0&&headcount<=row.Capacity,"Resource unavailable, stale or over capacity");
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking WHERE branch_id=@b AND resource_id=@id AND booking_id<>@booking AND state='Reserved' AND starts_at<@end AND ends_at>@start)",x=>x.GetBoolean(0),("id",resource),("booking",booking),("start",start.UtcDateTime),("end",end.UtcDateTime)),"Resource overlaps existing booking");
    }
    public Task<MutationOutcome> ReserveBookingAsync(BranchScope scope,SalesRequest r,ReserveBooking c,CancellationToken ct=default)=>Run(scope,r,"booking-reserve",c.BookingId,c,async(w,s,t)=>{
        await ValidateBooking(s,c.BookingId,c.ResourceId,c.ResourceVersion,c.Kind,c.StartsAt,c.EndsAt,c.Headcount);
        await s.Change("INSERT INTO sales_booking(branch_id,booking_id,resource_id,kind,customer_name,contact,starts_at,ends_at,headcount,location,notes,state,version) VALUES(@b,@id,@resource,@kind,@customer,@contact,@start,@end,@count,@location,@notes,'Reserved',1)",("id",c.BookingId),("resource",c.ResourceId),("kind",c.Kind),("customer",Bounded(c.CustomerName,160)),("contact",Bounded(c.Contact,100)),("start",c.StartsAt.UtcDateTime),("end",c.EndsAt.UtcDateTime),("count",c.Headcount),("location",Bounded(c.Location,500)),("notes",c.Notes is null||c.Notes.Length>500?throw new ArgumentException("Notes limit"):c.Notes.Trim()));
        return new BookingView(c.BookingId,c.ResourceId,1,c.Kind,"Reserved",c.StartsAt,c.EndsAt,c.Headcount);
    },ct);
    public Task<MutationOutcome> ReviseBookingAsync(BranchScope scope,SalesRequest r,ReviseBooking c,CancellationToken ct=default)=>Run(scope,r,"booking-revise",c.BookingId,c,async(w,s,t)=>{
        await RequireBookingStockReleased(s,c.BookingId);
        await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND version=@v AND starts_at>now() AND kind=@kind FOR UPDATE",x=>x.GetGuid(0),("id",c.BookingId),("v",c.Version),("kind",c.Kind));
        await ValidateBooking(s,c.BookingId,c.ResourceId,c.ResourceVersion,c.Kind,c.StartsAt,c.EndsAt,c.Headcount);
        await s.Change("UPDATE sales_booking SET resource_id=@resource,customer_name=@customer,contact=@contact,starts_at=@start,ends_at=@end,headcount=@count,location=@location,notes=@notes,version=version+1 WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND version=@v",("id",c.BookingId),("resource",c.ResourceId),("customer",Bounded(c.CustomerName,160)),("contact",Bounded(c.Contact,100)),("start",c.StartsAt.UtcDateTime),("end",c.EndsAt.UtcDateTime),("count",c.Headcount),("location",Bounded(c.Location,500)),("notes",c.Notes is null||c.Notes.Length>500?throw new ArgumentException("Notes limit"):c.Notes.Trim()),("v",c.Version));
        return new BookingView(c.BookingId,c.ResourceId,checked(c.Version+1),c.Kind,"Reserved",c.StartsAt,c.EndsAt,c.Headcount);
    },ct);
    public Task<MutationOutcome> CancelBookingAsync(BranchScope scope,SalesRequest r,CancelBooking c,CancellationToken ct=default)=>Run(scope,r,"booking-cancel",c.BookingId,c,async(w,s,t)=>{
        var reason=Reason(c.Reason);await RequireBookingNotConverted(s,c.BookingId);
        await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND version=@v AND starts_at>now() FOR UPDATE",x=>x.GetGuid(0),("id",c.BookingId),("v",c.Version));
        await ReleaseBookingStockCore(w,s,c.BookingId,r.SourceId,reason,t);
        await s.Change("UPDATE sales_booking SET state='Cancelled',version=version+1 WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND version=@v AND starts_at>now()",("id",c.BookingId),("v",c.Version));
        w.AppendAudit("sales.booking-cancellation",c.BookingId.ToString("D"),reason,r.SourceId.ToString("D"));
        return new{c.BookingId,version=checked(c.Version+1),state="Cancelled"};
    },ct);
}
