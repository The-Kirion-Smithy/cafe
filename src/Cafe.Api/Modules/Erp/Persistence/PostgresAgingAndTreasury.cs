using System.Text;
using System.Text.RegularExpressions;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record SetDocumentDueDate(Guid SourceId,Guid RevisionId,Guid DocumentId,Guid? ExpectedRevisionId,DateOnly DueDate,string Reason);
public sealed record AgingDocumentRow(Guid DocumentId,Guid PartyId,string? PartyName,string Kind,DateOnly BusinessDate,Guid? DueDateRevisionId,DateOnly? DueDate,
    long PrincipalCentavos,long OutstandingCentavos,int? DaysOverdue,string Bucket);
public sealed record AgingReport(string Kind,DateOnly AsOf,decimal TotalOutstandingCentavos,decimal NoDueDateCentavos,decimal CurrentCentavos,
    decimal Days1To30Centavos,decimal Days31To60Centavos,decimal Days61To90Centavos,decimal DaysOver90Centavos,int TotalDocumentCount,IReadOnlyList<AgingDocumentRow> Rows)
{
    public string Basis=>"current_open_document_outstanding_against_explicit_due_dates";
    public string Limitation=>"Open document aging uses only explicit persisted due dates. Documents without an explicit due date remain in no_due_date and are never inferred from payment terms or business date. Totals reflect all open documents for the branch; rows are paginated.";
}

public sealed record SaveTreasuryMethod(Guid SourceId,Guid RevisionId,Guid MethodId,Guid? ExpectedRevisionId,string Code,string Name,Guid FundingAccountId,bool RequiresReference,bool Enabled);
public sealed record TreasuryMethodRow(Guid MethodId,Guid RevisionId,string Code,string Name,Guid FundingAccountId,string? FundingAccountCode,bool RequiresReference,bool Enabled);

public sealed partial class PostgresErpTransactions
{
    private static void AgingAndTreasuryEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Aging due dates and treasury methods require development/qualification profile");
#endif
    }
    private static string NormalizeTreasuryCode(string code)
    {
        if(string.IsNullOrWhiteSpace(code))throw new ArgumentException("Method code required");
        var v=code.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(!Regex.IsMatch(v,"\\A[A-Z0-9._-]{1,40}\\z",RegexOptions.CultureInvariant))
            throw new ArgumentException("Method code requires 1-40 ASCII letters, digits or . _ -");
        return v;
    }

    public Task<ErpResult> SetDocumentDueDateAsync(PlatformWork w,SetDocumentDueDate c,CancellationToken ct)
    {
        AgingAndTreasuryEnabled();Scope(w,"settle_document");Required(c.RevisionId);Required(c.DocumentId);
        if(c.SourceId!=c.RevisionId||c.DueDate==DateOnly.MinValue||c.DueDate==DateOnly.MaxValue)throw new ArgumentException("Source-bound valid due date required");
        c=c with{Reason=Label(c.Reason)};
        return Execute(w,"proc_document_due_date",c.SourceId,c,async s=>{
            var docDay=await s.One("SELECT business_date FROM erp_open_document WHERE branch_id=@branch AND document_id=@id FOR UPDATE",r=>Day(r,0),("id",c.DocumentId));
            if(c.DueDate<docDay)throw new ArgumentException("Due date cannot precede document business date");
            var prior=await s.Read("SELECT revision_id FROM erp_document_due_date p WHERE p.branch_id=@branch AND p.document_id=@id AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("id",c.DocumentId));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Document due-date revision changed");
            await s.Changed("INSERT INTO erp_document_due_date(branch_id,revision_id,document_id,prior_revision_id,due_date,reason,source_id,actor) VALUES(@branch,@rev,@doc,@prior,@due,@reason,@source,@actor)",
                ("rev",c.RevisionId),("doc",c.DocumentId),("prior",c.ExpectedRevisionId),("due",c.DueDate),("reason",c.Reason),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public async Task<AgingReport> AgingReportAsync(PlatformWork w,string kind,DateOnly asOf,int limit,int offset,CancellationToken ct)
    {
        AgingAndTreasuryEnabled();Scope(w,"finance_read");
        if(kind is not ("AP" or "AR"))throw new ArgumentException("AP or AR required");
        if(asOf==DateOnly.MinValue||asOf==DateOnly.MaxValue)throw new ArgumentException("Valid as-of business date required");
        var s=new Sql(w,ct);
        const string cte="""
            WITH open_docs AS (
              SELECT d.document_id,d.party_id,p.name party_name,d.kind,d.business_date,dd.revision_id,dd.due_date,
                d.principal_centavos,d.outstanding_centavos,
                CASE WHEN dd.due_date IS NULL THEN NULL ELSE greatest(0,(@day-dd.due_date)::int) END days_overdue,
                CASE WHEN dd.due_date IS NULL THEN 'no_due_date'
                  WHEN @day<=dd.due_date THEN 'current'
                  WHEN (@day-dd.due_date)<=30 THEN 'days_1_30'
                  WHEN (@day-dd.due_date)<=60 THEN 'days_31_60'
                  WHEN (@day-dd.due_date)<=90 THEN 'days_61_90'
                  ELSE 'days_over_90' END bucket
              FROM erp_open_document d LEFT JOIN erp_party p USING(branch_id,party_id)
              LEFT JOIN erp_document_due_date dd ON dd.branch_id=d.branch_id AND dd.document_id=d.document_id
                AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=dd.branch_id AND n.prior_revision_id=dd.revision_id)
              WHERE d.branch_id=@branch AND d.kind=@kind AND d.outstanding_centavos>0
            )
            """;
        var args=new (string,object?)[]{("kind",kind),("day",asOf)};
        var sums=await s.One(cte+"""
            SELECT COALESCE(sum(outstanding_centavos),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='no_due_date'),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='current'),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='days_1_30'),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='days_31_60'),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='days_61_90'),0),
              COALESCE(sum(outstanding_centavos) FILTER(WHERE bucket='days_over_90'),0),
              count(*)::int
            FROM open_docs
            """,r=>(Total:r.GetDecimal(0),None:r.GetDecimal(1),Current:r.GetDecimal(2),B30:r.GetDecimal(3),B60:r.GetDecimal(4),B90:r.GetDecimal(5),Over:r.GetDecimal(6),Count:r.GetInt32(7)),args);
        var rows=await s.Read(cte+"""
            SELECT document_id,party_id,party_name,kind,business_date,revision_id,due_date,principal_centavos,outstanding_centavos,days_overdue,bucket
            FROM open_docs ORDER BY due_date ASC NULLS LAST,business_date ASC,document_id ASC LIMIT @limit OFFSET @offset
            """,r=>new AgingDocumentRow(r.GetGuid(0),r.GetGuid(1),r.IsDBNull(2)?null:r.GetString(2),r.GetString(3),Day(r,4),NullableGuid(r,5),r.IsDBNull(6)?null:Day(r,6),
                r.GetInt64(7),r.GetInt64(8),r.IsDBNull(9)?null:r.GetInt32(9),r.GetString(10)),args.Concat(Page(limit,offset)).ToArray());
        return new(kind,asOf,sums.Total,sums.None,sums.Current,sums.B30,sums.B60,sums.B90,sums.Over,sums.Count,rows);
    }

    public Task<ErpResult> SaveTreasuryMethodAsync(PlatformWork w,SaveTreasuryMethod c,CancellationToken ct)
    {
        AgingAndTreasuryEnabled();Scope(w,"approve_finance");Required(c.RevisionId);Required(c.MethodId);Required(c.FundingAccountId);
        if(c.SourceId!=c.RevisionId)throw new ArgumentException("Source-bound treasury method revision required");
        var code=NormalizeTreasuryCode(c.Code);var name=Label(c.Name);
        if(name.Length>120)throw new ArgumentException("Method name too long");
        c=c with{Code=code,Name=name};
        return Execute(w,"proc_treasury_method",c.SourceId,c,async s=>{
            await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@acc AND active FOR SHARE",r=>r.GetGuid(0),("acc",c.FundingAccountId));
            var prior=await s.Read("SELECT revision_id FROM erp_treasury_method p WHERE p.branch_id=@branch AND p.method_id=@id AND NOT EXISTS(SELECT 1 FROM erp_treasury_method n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("id",c.MethodId));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Treasury method revision changed");
            if(c.Enabled&&await s.One("SELECT EXISTS(SELECT 1 FROM erp_treasury_method p WHERE p.branch_id=@branch AND p.method_id<>@id AND p.enabled AND p.code=@code AND NOT EXISTS(SELECT 1 FROM erp_treasury_method n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",r=>r.GetBoolean(0),("id",c.MethodId),("code",c.Code)))
                throw new InvalidOperationException("Enabled treasury method code already assigned");
            await s.Changed("INSERT INTO erp_treasury_method(branch_id,revision_id,method_id,prior_revision_id,code,name,funding_account_id,requires_reference,enabled,source_id,actor) VALUES(@branch,@rev,@id,@prior,@code,@name,@acc,@req,@enabled,@source,@actor)",
                ("rev",c.RevisionId),("id",c.MethodId),("prior",c.ExpectedRevisionId),("code",c.Code),("name",c.Name),("acc",c.FundingAccountId),("req",c.RequiresReference),("enabled",c.Enabled),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public Task<List<TreasuryMethodRow>> TreasuryMethodsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        AgingAndTreasuryEnabled();Scope(w,"finance_read");
        return new Sql(w,ct).Read("""
            SELECT p.method_id,p.revision_id,p.code,p.name,p.funding_account_id,a.code,p.requires_reference,p.enabled
            FROM erp_treasury_method p LEFT JOIN erp_account a ON a.branch_id=p.branch_id AND a.account_id=p.funding_account_id
            WHERE p.branch_id=@branch AND NOT EXISTS(SELECT 1 FROM erp_treasury_method n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            ORDER BY p.code,p.method_id LIMIT @limit OFFSET @offset
            """,r=>new TreasuryMethodRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetGuid(4),r.IsDBNull(5)?null:r.GetString(5),r.GetBoolean(6),r.GetBoolean(7)),Page(limit,offset));
    }
}
