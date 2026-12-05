using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    public async Task<Guid> PostBookingDepositJournalAsync(PlatformWork w,Guid sourceId,Guid subjectId,string postingType,
        long amountCentavos,DateOnly businessDate,Guid? approverId,string reason,CancellationToken ct)
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Booking deposit posting requires development/qualification profile");
#else
        if(postingType is not ("booking_deposit_receive" or "booking_deposit_apply" or "booking_deposit_refund"))
            throw new ArgumentException("Unsupported booking deposit posting type");
        Required(sourceId);Required(subjectId);
        if(amountCentavos<=0)throw new ArgumentOutOfRangeException(nameof(amountCentavos));
        if(businessDate==DateOnly.MinValue||businessDate==DateOnly.MaxValue)throw new ArgumentException("Valid business date required");
        var s=new Sql(w,ct);
        var map=await Mapped(s,postingType);
        // Never allow booking deposits to post directly to revenue: unearned deposit account must be classified as liability.
        var liabilityAccount=postingType=="booking_deposit_receive"?map.Credit:map.Debit;
        var cls=await s.One("SELECT classification FROM erp_account WHERE branch_id=@branch AND account_id=@acc AND active FOR SHARE",r=>r.GetString(0),("acc",liabilityAccount));
        if(!string.Equals(cls.Trim(),"liability",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Booking deposit mapping must use an active liability account (never revenue)");
        var lines=new JournalLine[]{new(map.Debit,amountCentavos,0),new(map.Credit,0,amountCentavos)};
        return await Journal(s,sourceId,subjectId,postingType,businessDate,lines,approver:approverId,reason:Label(reason));
#endif
    }
}
