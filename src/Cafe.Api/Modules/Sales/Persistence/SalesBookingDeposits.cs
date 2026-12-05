using System.Text;
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;

public sealed record RecordBookingDeposit(Guid SourceId,Guid DepositId,Guid BookingId,long AmountCentavos,string Method,string EvidenceReference,DateOnly BusinessDate);
public sealed record ApplyBookingDeposit(Guid SourceId,Guid DispositionId,Guid DepositId,Guid BookingId,Guid SaleId,long ExpectedSaleVersion);
public sealed record RefundBookingDeposit(Guid SourceId,Guid DispositionId,Guid DepositId,Guid BookingId,DateOnly BusinessDate,string EvidenceReference,string Reason);
public sealed record BookingDepositRow(Guid DepositId,Guid BookingId,long AmountCentavos,string Method,string EvidenceReference,DateOnly BusinessDate,
    Guid JournalId,Guid RecordedBy,string State,Guid? AppliedSaleId,Guid? DispositionJournalId,Guid? RefundApprovedBy,string? RefundEvidenceReference,string? DispositionReason);

public sealed partial class SalesTransactions
{
    private static void BookingDepositsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Booking deposits require development/qualification profile");
#endif
    }
    private static string NormalizeDepositRef(string value)
    {
        var v=Bounded(value,160).Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(v.Length>160)throw new ArgumentException("Evidence reference too long");
        return v;
    }

    public Task<MutationOutcome> RecordBookingDepositAsync(BranchScope scope,SalesRequest r,RecordBookingDeposit c,CancellationToken ct=default)
    {
        BookingDepositsEnabled();if(scope.Feature!="sales"||scope.Action!="booking-reserve")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("booking-deposit-record",r.Key,Id(r.SourceId),Id(c.DepositId).ToString("D"),Digest(c)),async(w,t)=>{
            if(await access.RequireAsync(scope.SessionId,scope.BranchId,"erp","settle_document",t) is null)throw new UnauthorizedAccessException();
            Must(c.SourceId==r.SourceId&&c.AmountCentavos>0,"Valid booking deposit source and positive amount required");
            if(c.BusinessDate==DateOnly.MinValue||c.BusinessDate==DateOnly.MaxValue)throw new ArgumentException("Valid business date required");
            var method=Bounded(c.Method,64);var evidence=NormalizeDepositRef(c.EvidenceReference);
            var s=new Sql(w,t);await RequireBookingNotConverted(s,c.BookingId);
            await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND state='Reserved' AND ends_at>now() FOR UPDATE",x=>x.GetGuid(0),("id",Id(c.BookingId)));
            if(erp is not PostgresErpTransactions pg)throw new InvalidOperationException("Authoritative ERP journal engine required");
            var journalId=await pg.PostBookingDepositJournalAsync(w,c.SourceId,c.DepositId,"booking_deposit_receive",c.AmountCentavos,c.BusinessDate,null,"Booking deposit received as liability",t);
            await s.Change("INSERT INTO sales_booking_deposit(branch_id,deposit_id,booking_id,amount_centavos,method,evidence_reference,business_date,journal_id,source_id,actor) VALUES(@b,@id,@booking,@amount,@method,@ref,@day,@journal,@source,@actor)",
                ("id",c.DepositId),("booking",c.BookingId),("amount",c.AmountCentavos),("method",method),("ref",evidence),("day",c.BusinessDate),("journal",journalId),("source",c.SourceId),("actor",s.Actor));
            w.AppendAudit("sales.booking-deposit-record",c.DepositId.ToString("D"),"Unearned booking deposit recorded as liability",r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.booking-deposit-record",JsonSerializer.Serialize(new{c.DepositId,c.BookingId,c.AmountCentavos,journalId},Json),t);
            return JsonSerializer.Serialize(new{c.DepositId,c.BookingId,c.AmountCentavos,journalId,state="HeldLiability"},Json);
        },ct);
    }

    public Task<MutationOutcome> ApplyBookingDepositAsync(BranchScope scope,SalesRequest r,ApplyBookingDeposit c,CancellationToken ct=default)
    {
        BookingDepositsEnabled();if(scope.Feature!="sales"||scope.Action!="confirm-cart")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("booking-deposit-apply",r.Key,Id(r.SourceId),Id(c.DispositionId).ToString("D"),Digest(c)),async(w,t)=>{
            if(await access.RequireAsync(scope.SessionId,scope.BranchId,"erp","settle_document",t) is null)throw new UnauthorizedAccessException();
            Must(c.SourceId==r.SourceId,"Exact deposit application source required");
            var s=new Sql(w,t);
            var dep=await s.One("SELECT amount_centavos,actor FROM sales_booking_deposit WHERE branch_id=@b AND deposit_id=@dep AND booking_id=@booking FOR UPDATE",
                x=>(Amount:x.GetInt64(0),Actor:x.GetGuid(1)),("dep",Id(c.DepositId)),("booking",Id(c.BookingId)));
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking_deposit_disposition WHERE branch_id=@b AND deposit_id=@dep)",x=>x.GetBoolean(0),("dep",c.DepositId)),"Deposit already applied or refunded");
            await s.One("SELECT sale_id FROM sales_booking_conversion WHERE branch_id=@b AND booking_id=@booking AND sale_id=@sale",x=>x.GetGuid(0),("booking",c.BookingId),("sale",Id(c.SaleId)));
            var o=await OrderBy(s,c.SaleId);var sh=await ShiftBy(s,o.Shift);
            Must(sh.State=="Open"&&o.State=="Confirmed"&&o.Version==c.ExpectedSaleVersion,"Open shift and current confirmed converted sale required");
            await NoEvidencePending(s,o.Id);
            long paid=await PaidAmount(s,o.Id);
            Must(dep.Amount<=checked(o.Bill.Total-paid),"Deposit exceeds remaining unpaid sale balance");
            if(erp is not PostgresErpTransactions pg)throw new InvalidOperationException("Authoritative ERP journal engine required");
            var journalId=await pg.PostBookingDepositJournalAsync(w,c.SourceId,c.DispositionId,"booking_deposit_apply",dep.Amount,sh.Day,null,"Apply unearned booking deposit to converted sale",t);
            await s.Change("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@tid,@sale,'BookingDeposit','Confirmed',@amount,@amount,'BOOKING_DEPOSIT',@ref,@actor)",
                ("tid",c.DispositionId),("sale",o.Id),("amount",dep.Amount),("ref",c.DepositId.ToString("D")),("actor",s.Actor));
            await s.Change("INSERT INTO sales_booking_deposit_disposition(branch_id,disposition_id,deposit_id,booking_id,kind,sale_id,reason,business_date,journal_id,source_id,actor) VALUES(@b,@disp,@dep,@booking,'AppliedToSale',@sale,'Applied to converted booking sale',@day,@journal,@source,@actor)",
                ("disp",c.DispositionId),("dep",c.DepositId),("booking",c.BookingId),("sale",o.Id),("day",sh.Day),("journal",journalId),("source",c.SourceId),("actor",s.Actor));
            await Bump(s,o,"Confirmed");
            var nextPaid=checked(paid+dep.Amount);
            var fullyPaid=nextPaid==o.Bill.Total;
            if(fullyPaid)await Ticket(w,s,o,t);
            w.AppendAudit("sales.booking-deposit-apply",c.DepositId.ToString("D"),"Booking deposit applied to converted sale "+o.Id.ToString("D"),r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.booking-deposit-apply",JsonSerializer.Serialize(new{c.DepositId,c.BookingId,saleId=o.Id,journalId,fullyPaid},Json),t);
            return JsonSerializer.Serialize(new{c.DispositionId,c.DepositId,saleId=o.Id,saleVersion=checked(o.Version+1),journalId,paidCentavos=nextPaid,remainingCentavos=checked(o.Bill.Total-nextPaid),fullyPaid,state="AppliedToSale"},Json);
        },ct);
    }

    public Task<MutationOutcome> RefundBookingDepositAsync(BranchScope scope,SalesRequest r,RefundBookingDeposit c,CancellationToken ct=default)
    {
        BookingDepositsEnabled();if(scope.Feature!="erp"||scope.Action!="approve_finance")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("booking-deposit-refund",r.Key,Id(r.SourceId),Id(c.DispositionId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact deposit refund source required");
            if(c.BusinessDate==DateOnly.MinValue||c.BusinessDate==DateOnly.MaxValue)throw new ArgumentException("Valid business date required");
            var reason=Bounded(c.Reason,160);var evidence=NormalizeDepositRef(c.EvidenceReference);
            var s=new Sql(w,t);
            await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@id AND state='Cancelled' FOR UPDATE",x=>x.GetGuid(0),("id",Id(c.BookingId)));
            var dep=await s.One("SELECT amount_centavos,actor FROM sales_booking_deposit WHERE branch_id=@b AND deposit_id=@dep AND booking_id=@booking FOR UPDATE",
                x=>(Amount:x.GetInt64(0),Actor:x.GetGuid(1)),("dep",Id(c.DepositId)),("booking",c.BookingId));
            if(dep.Actor==s.Actor)throw new UnauthorizedAccessException("Independent finance approver required to refund deposit");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_booking_deposit_disposition WHERE branch_id=@b AND deposit_id=@dep)",x=>x.GetBoolean(0),("dep",c.DepositId)),"Deposit already applied or refunded");
            if(erp is not PostgresErpTransactions pg)throw new InvalidOperationException("Authoritative ERP journal engine required");
            var journalId=await pg.PostBookingDepositJournalAsync(w,c.SourceId,c.DispositionId,"booking_deposit_refund",dep.Amount,c.BusinessDate,null,reason,t);
            await s.Change("INSERT INTO sales_booking_deposit_disposition(branch_id,disposition_id,deposit_id,booking_id,kind,approved_by,reason,evidence_reference,business_date,journal_id,source_id,actor) VALUES(@b,@disp,@dep,@booking,'Refunded',@actor,@reason,@ref,@day,@journal,@source,@actor)",
                ("disp",c.DispositionId),("dep",c.DepositId),("booking",c.BookingId),("actor",s.Actor),("reason",reason),("ref",evidence),("day",c.BusinessDate),("journal",journalId),("source",c.SourceId));
            w.AppendAudit("sales.booking-deposit-refund",c.DepositId.ToString("D"),"Cancelled booking deposit refunded: "+reason,r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.booking-deposit-refund",JsonSerializer.Serialize(new{c.DepositId,c.BookingId,journalId},Json),t);
            return JsonSerializer.Serialize(new{c.DispositionId,c.DepositId,c.BookingId,journalId,state="Refunded"},Json);
        },ct);
    }

    public Task<List<BookingDepositRow>> BookingDepositsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        BookingDepositsEnabled();if(w.Scope.Feature!="sales"||w.Scope.Action!="booking.read")throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("""
            SELECT d.deposit_id,d.booking_id,d.amount_centavos,d.method,d.evidence_reference,d.business_date,d.journal_id,d.actor,
              COALESCE(x.kind,'HeldLiability'),x.sale_id,x.journal_id,x.approved_by,x.evidence_reference,x.reason
            FROM sales_booking_deposit d LEFT JOIN sales_booking_deposit_disposition x USING(branch_id,deposit_id)
            WHERE d.branch_id=@b ORDER BY d.created_at DESC,d.deposit_id LIMIT @limit OFFSET @offset
            """,r=>new BookingDepositRow(r.GetGuid(0),r.GetGuid(1),r.GetInt64(2),r.GetString(3),r.GetString(4),r.GetFieldValue<DateOnly>(5),r.GetGuid(6),r.GetGuid(7),r.GetString(8),
                r.IsDBNull(9)?null:r.GetGuid(9),r.IsDBNull(10)?null:r.GetGuid(10),r.IsDBNull(11)?null:r.GetGuid(11),r.IsDBNull(12)?null:r.GetString(12),r.IsDBNull(13)?null:r.GetString(13)),
            ("limit",limit),("offset",offset));
    }
}
