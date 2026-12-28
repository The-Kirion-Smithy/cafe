using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;
public sealed record GeneralLedgerEntry(Guid JournalId,int LineNumber,Guid SourceId,Guid SubjectId,string PostingType,DateOnly BusinessDate,DateTimeOffset RecordedAt,Guid ActorId,Guid? ReversalOf,long DebitCentavos,long CreditCentavos,decimal RunningBalanceCentavos);
public sealed record GeneralLedgerReport(Guid AccountId,string Code,string Classification,bool Active,DateOnly From,DateOnly Through,decimal OpeningBalanceCentavos,decimal PeriodDebitCentavos,decimal PeriodCreditCentavos,decimal ClosingBalanceCentavos,long EntryCount,IReadOnlyList<GeneralLedgerEntry> Entries)
{
    public string Basis=>"posted_journal_business_dates_debit_positive";
    public string Limitation=>"Complete posted account totals; paginated entries. Current account labels/classification apply. Not proof of complete recognition or statutory accounting acceptance.";
}
public sealed partial class PostgresErpTransactions
{
    public async Task<GeneralLedgerReport> GeneralLedgerAsync(PlatformWork w,Guid account,DateOnly from,DateOnly through,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"journal_read");Required(account);ReportDates(from,through);var page=Page(limit,offset);var s=new Sql(w,ct);
        var chart=await s.One("SELECT code,classification,active FROM erp_account WHERE branch_id=@branch AND account_id=@account",r=>(Code:r.GetString(0),Classification:r.GetString(1),Active:r.GetBoolean(2)),("account",account));
        const string entries="""
            WITH entries AS (
              SELECT j.journal_id,l.line_no,j.source_event_id,j.subject_id,j.posting_type,j.business_date,j.created_at,j.actor,j.reversal_of,l.debit_centavos,l.credit_centavos
              FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id)
              WHERE l.branch_id=@branch AND l.account_id=@account AND j.business_date<=@through
            )
            """;
        var args=new (string,object?)[]{("account",account),("from",from),("through",through)};
        var totals=await s.One(entries+"""
            SELECT COALESCE(sum(debit_centavos::numeric-credit_centavos) FILTER(WHERE business_date<@from),0),
              COALESCE(sum(debit_centavos) FILTER(WHERE business_date>=@from),0),COALESCE(sum(credit_centavos) FILTER(WHERE business_date>=@from),0),
              count(*) FILTER(WHERE business_date>=@from) FROM entries
            """,r=>(Opening:r.GetDecimal(0),Debit:r.GetDecimal(1),Credit:r.GetDecimal(2),Count:r.GetInt64(3)),args);
        var rows=await s.Read(entries+"""
            , running AS (
              SELECT *,sum(debit_centavos::numeric-credit_centavos) OVER(ORDER BY business_date,created_at,journal_id,line_no ROWS UNBOUNDED PRECEDING) balance FROM entries
            )
            SELECT journal_id,line_no,source_event_id,subject_id,posting_type,business_date,created_at,actor,reversal_of,debit_centavos,credit_centavos,balance
            FROM running WHERE business_date>=@from ORDER BY business_date,created_at,journal_id,line_no LIMIT @limit OFFSET @offset
            """,r=>new GeneralLedgerEntry(r.GetGuid(0),r.GetInt32(1),r.GetGuid(2),r.GetGuid(3),r.GetString(4),Day(r,5),new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero),r.GetGuid(7),NullableGuid(r,8),r.GetInt64(9),r.GetInt64(10),r.GetDecimal(11)),args.Concat(page).ToArray());
        return new(account,chart.Code,chart.Classification,chart.Active,from,through,totals.Opening,totals.Debit,totals.Credit,totals.Opening+totals.Debit-totals.Credit,totals.Count,rows);
    }
}
