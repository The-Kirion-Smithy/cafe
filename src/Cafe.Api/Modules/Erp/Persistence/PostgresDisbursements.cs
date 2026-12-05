using System.Text;
using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record DisbursementLine(Guid AllocationId,Guid DocumentId,long AmountCentavos,long ExpectedVersion);
public sealed record RequestDisbursement(Guid SourceId,Guid VoucherId,Guid SupplierId,Guid FundingAccountId,string Method,string Description,IReadOnlyList<DisbursementLine> Lines);
public sealed record DecideDisbursement(Guid SourceId,Guid VoucherId,Guid ApprovalId,bool Approve,string Reason,int ValidityMinutes=10);
public sealed record RecordDisbursement(Guid SourceId,Guid VoucherId,Guid ApprovalId,DateOnly ActualPaidDate,string PaymentReference,string EvidenceReference);
public sealed record DisbursementRow(Guid VoucherId,Guid SupplierId,Guid FundingAccountId,string Method,string Description,long AmountCentavos,
    Guid RequestedBy,string State,Guid? ApprovalId,DateTimeOffset? ApprovalExpiresAt,DateOnly? ActualPaidDate,string? PaymentReference,string? EvidenceReference,IReadOnlyList<DisbursementLine> Lines);

public sealed partial class PostgresErpTransactions
{
    private static void DisbursementsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Disbursement lifecycle is development/qualification only");
#endif
    }
    private sealed record Voucher(Guid Supplier,Guid Funding,string Method,long Amount,Guid Requester,IReadOnlyList<DisbursementLine> Lines);
    private static Task<Voucher> LoadVoucher(Sql s,Guid id)=>s.One("SELECT supplier_id,funding_account_id,method,amount_centavos,requested_by,lines::text FROM erp_disbursement_request WHERE branch_id=@branch AND voucher_id=@id",
        r=>new Voucher(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetGuid(4),JsonSerializer.Deserialize<List<DisbursementLine>>(r.GetString(5),Json)??throw new InvalidOperationException("Missing disbursement lines")),("id",Required(id)));
    public Task<List<DisbursementRow>> DisbursementsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        DisbursementsEnabled();Scope(w,"finance_read");
        return new Sql(w,ct).Read("""
            SELECT v.voucher_id,v.supplier_id,v.funding_account_id,v.method,v.description,v.amount_centavos,v.requested_by,
              CASE WHEN p.voucher_id IS NOT NULL THEN 'Recorded' WHEN d.approval_id IS NULL THEN 'Pending'
                WHEN NOT d.approved THEN 'Rejected' WHEN d.expires_at<=clock_timestamp() THEN 'Expired' ELSE 'Approved' END,
              d.approval_id,d.expires_at,p.actual_paid_date,p.payment_reference,p.evidence_reference,v.lines::text
            FROM erp_disbursement_request v LEFT JOIN LATERAL (SELECT * FROM erp_disbursement_decision d
                WHERE d.branch_id=v.branch_id AND d.voucher_id=v.voucher_id ORDER BY d.created_at DESC,d.approval_id DESC LIMIT 1) d ON true
            LEFT JOIN erp_disbursement_record p ON p.branch_id=v.branch_id AND p.voucher_id=v.voucher_id
            WHERE v.branch_id=@branch ORDER BY v.created_at DESC,v.voucher_id LIMIT @limit OFFSET @offset
            """,r=>new DisbursementRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),r.GetString(4),r.GetInt64(5),r.GetGuid(6),r.GetString(7),NullableGuid(r,8),
                r.IsDBNull(9)?null:new DateTimeOffset(r.GetDateTime(9),TimeSpan.Zero),r.IsDBNull(10)?null:Day(r,10),r.IsDBNull(11)?null:r.GetString(11),r.IsDBNull(12)?null:r.GetString(12),
                JsonSerializer.Deserialize<List<DisbursementLine>>(r.GetString(13),Json)??throw new InvalidOperationException("Missing lines")),Page(limit,offset));
    }
    public Task<ErpResult> RequestDisbursementAsync(PlatformWork w,RequestDisbursement c,CancellationToken ct)
    {
        DisbursementsEnabled();Scope(w,"settle_document");Required(c.VoucherId);Required(c.SupplierId);Required(c.FundingAccountId);
        if(c.Lines is null||c.Lines.Count is <1 or >100||c.Lines.Any(x=>x is null||x.AmountCentavos<=0||x.ExpectedVersion<0)||
            c.Lines.Select(x=>x.DocumentId).Distinct().Count()!=c.Lines.Count||c.Lines.Select(x=>x.AllocationId).Distinct().Count()!=c.Lines.Count)
            throw new ArgumentException("Distinct valid invoice allocations required");
        foreach(var line in c.Lines){Required(line.DocumentId);Required(line.AllocationId);}
        c=c with{Method=Label(c.Method),Description=Label(c.Description),Lines=c.Lines.OrderBy(x=>x.DocumentId).ToArray()};
        long amount;
        try{amount=c.Lines.Aggregate(0L,(total,x)=>checked(total+x.AmountCentavos));}
        catch(OverflowException){throw new ArgumentException("Disbursement total exceeds supported money range");}
        return Execute(w,"proc_disbursement_request",c.SourceId,c,async s=>{
            var map=await Mapped(s,"ap_payment");if(map.Credit!=c.FundingAccountId)throw new InvalidOperationException("Funding account must match approved AP payment mapping");
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@id AND supplier AND active",r=>r.GetGuid(0),("id",c.SupplierId));
            foreach(var line in c.Lines)
                await s.One("SELECT document_id FROM erp_open_document WHERE branch_id=@branch AND document_id=@id AND kind='AP' AND party_id=@party AND version=@version AND outstanding_centavos>=@amount FOR UPDATE",r=>r.GetGuid(0),("id",line.DocumentId),("party",c.SupplierId),("version",line.ExpectedVersion),("amount",line.AmountCentavos));
            await s.Changed("INSERT INTO erp_disbursement_request(branch_id,voucher_id,supplier_id,funding_account_id,method,description,lines,amount_centavos,requested_by,source_id) VALUES(@branch,@id,@supplier,@funding,@method,@description,CAST(@lines AS jsonb),@amount,@actor,@source)",
                ("id",c.VoucherId),("supplier",c.SupplierId),("funding",c.FundingAccountId),("method",c.Method),("description",c.Description),("lines",JsonSerializer.Serialize(c.Lines,Json)),("amount",amount),("actor",s.Actor),("source",c.SourceId));
            return Document();
        },ct);
    }
    public Task<ErpResult> DecideDisbursementAsync(PlatformWork w,DecideDisbursement c,CancellationToken ct)
    {
        DisbursementsEnabled();Scope(w,"approve_finance");Required(c.ApprovalId);
        if(c.ValidityMinutes is <1 or >15)throw new ArgumentException("Approval validity must be1–15 minutes");
        c=c with{Reason=Label(c.Reason)};
        return Execute(w,"proc_disbursement_decide",c.SourceId,c,async s=>{
            var voucher=await LoadVoucher(s,c.VoucherId);
            if(voucher.Requester==s.Actor)throw new UnauthorizedAccessException("Independent approver required");
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_disbursement_record WHERE branch_id=@branch AND voucher_id=@id) OR EXISTS(SELECT 1 FROM erp_disbursement_decision WHERE branch_id=@branch AND voucher_id=@id AND (NOT approved OR expires_at>clock_timestamp()))",r=>r.GetBoolean(0),("id",c.VoucherId)))
                throw new InvalidOperationException("Voucher already decided, active or recorded");
            await s.Changed("INSERT INTO erp_disbursement_decision(branch_id,approval_id,voucher_id,approved,reason,approved_by,session_id,source_id,expires_at) VALUES(@branch,@approval,@id,@approved,@reason,@actor,@session,@source,clock_timestamp()+make_interval(mins=>@minutes))",
                ("approval",c.ApprovalId),("id",c.VoucherId),("approved",c.Approve),("reason",c.Reason),("actor",s.Actor),("session",w.Scope.SessionId),("source",c.SourceId),("minutes",c.ValidityMinutes));
            return Document();
        },ct);
    }
    public Task<ErpResult> RecordDisbursementAsync(PlatformWork w,RecordDisbursement c,CancellationToken ct)
    {
        DisbursementsEnabled();Scope(w,"settle_document");Required(c.ApprovalId);
        c=c with{PaymentReference=Label(Label(c.PaymentReference).Normalize(NormalizationForm.FormKC).ToUpperInvariant()),EvidenceReference=Label(c.EvidenceReference)};
        return Execute(w,"proc_disbursement_record",c.SourceId,c,async s=>{
            var voucher=await LoadVoucher(s,c.VoucherId);
            var approval=await s.One("SELECT approved_by,session_id FROM erp_disbursement_decision WHERE branch_id=@branch AND approval_id=@approval AND voucher_id=@id AND approved AND expires_at>clock_timestamp()",r=>(Actor:r.GetGuid(0),Session:r.GetGuid(1)),("approval",c.ApprovalId),("id",c.VoucherId));
            if(approval.Actor==s.Actor||await s.Access.RequireAsync(approval.Session,s.Branch,"erp","approve_finance",ct) is not BranchScope approver||approver.ActorId!=approval.Actor)
                throw new UnauthorizedAccessException("Current independent finance approval required");
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_disbursement_record WHERE branch_id=@branch AND (voucher_id=@id OR payment_reference=@reference))",r=>r.GetBoolean(0),("id",c.VoucherId),("reference",c.PaymentReference)))throw new InvalidOperationException("Payment already recorded");
            if(!await s.One("SELECT @day<=(clock_timestamp() AT TIME ZONE 'Asia/Manila')::date",r=>r.GetBoolean(0),("day",c.ActualPaidDate)))throw new ArgumentException("Actual paid date cannot be future");
            if((await Mapped(s,"ap_payment")).Credit!=voucher.Funding)throw new InvalidOperationException("Approved funding mapping changed; reconcile before recording");
            // Inner allocation replay must not be adopted as a second voucher/payment attestation.
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_settlement_allocation WHERE branch_id=@branch AND allocation_id=ANY(@ids))",r=>r.GetBoolean(0),("ids",voucher.Lines.Select(x=>x.AllocationId).ToArray())))
                throw new InvalidOperationException("An approved allocation identity was already used");
            foreach(var line in voucher.Lines)
                await AllocateAsync(w,new(line.AllocationId,line.AllocationId,line.DocumentId,voucher.Supplier,SettlementKind.PayablePayment,line.AmountCentavos,line.ExpectedVersion,c.ActualPaidDate),ct);
            if(!await s.One("SELECT expires_at>clock_timestamp() FROM erp_disbursement_decision WHERE branch_id=@branch AND approval_id=@approval",r=>r.GetBoolean(0),("approval",c.ApprovalId))||
                await s.Access.RequireAsync(approval.Session,s.Branch,"erp","approve_finance",ct) is null||
                await s.Access.RequireAsync(w.Scope.SessionId,s.Branch,"erp","settle_document",ct) is null)
                throw new UnauthorizedAccessException("Authority or approval expired while recording; transaction rolled back");
            // All allocations/journals and this immutable attestation commit in the caller's one transaction.
            await s.Changed("INSERT INTO erp_disbursement_record(branch_id,voucher_id,approval_id,source_id,actual_paid_date,payment_reference,evidence_reference,recorded_by) VALUES(@branch,@id,@approval,@source,@day,@reference,@evidence,@actor)",
                ("id",c.VoucherId),("approval",c.ApprovalId),("source",c.SourceId),("day",c.ActualPaidDate),("reference",c.PaymentReference),("evidence",c.EvidenceReference),("actor",s.Actor));
            return Document();
        },ct);
    }
}
