using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private static void ReportDates(DateOnly from,DateOnly through)
    {
        if(from>through||from==DateOnly.MinValue||through==DateOnly.MaxValue)throw new ArgumentException("Valid inclusive business date range required");
    }
    public async Task<TrialBalanceReport> TrialBalanceAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        Scope(w,"journal_read");ReportDates(from,through);
        // One SQL snapshot, complete branch chart including inactive historical accounts and zero rows.
        // Only posted journals are counted; no inferred accounting basis or invented opening balances.
        var rows=await new Sql(w,ct).Read("""
            WITH totals AS (
              SELECT l.account_id,
                COALESCE(sum(l.debit_centavos-l.credit_centavos) FILTER(WHERE j.business_date<@from),0) opening,
                COALESCE(sum(l.debit_centavos) FILTER(WHERE j.business_date BETWEEN @from AND @through),0) md,
                COALESCE(sum(l.credit_centavos) FILTER(WHERE j.business_date BETWEEN @from AND @through),0) mc
              FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id)
              WHERE l.branch_id=@branch AND j.business_date<=@through GROUP BY l.account_id
            )
            SELECT a.account_id,a.code,a.classification,COALESCE(t.opening,0),COALESCE(t.md,0),COALESCE(t.mc,0)
            FROM erp_account a LEFT JOIN totals t USING(account_id) WHERE a.branch_id=@branch ORDER BY a.code,a.account_id
            """,r=>{
                var opening=r.GetDecimal(3);var debit=r.GetDecimal(4);var credit=r.GetDecimal(5);var closing=opening+debit-credit;
                return new TrialBalanceRow(r.GetGuid(0),r.GetString(1),r.GetString(2),Math.Max(0,opening),Math.Max(0,-opening),debit,credit,Math.Max(0,closing),Math.Max(0,-closing));
            },("from",from),("through",through));
        var report=new TrialBalanceReport(from,through,rows,rows.Sum(x=>x.OpeningDebit),rows.Sum(x=>x.OpeningCredit),rows.Sum(x=>x.MovementDebit),rows.Sum(x=>x.MovementCredit),rows.Sum(x=>x.ClosingDebit),rows.Sum(x=>x.ClosingCredit));
        if(report.OpeningDebit!=report.OpeningCredit||report.MovementDebit!=report.MovementCredit||report.ClosingDebit!=report.ClosingCredit)
            throw new InvalidOperationException("Ledger is not balanced");
        return report;
    }
    public async Task<PartyStatement> PartyStatementAsync(PlatformWork w,Guid party,string kind,DateOnly from,DateOnly through,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");Required(party);ReportDates(from,through);
        if(kind is not ("AP" or "AR"))throw new ArgumentException("AP or AR required");
        var s=new Sql(w,ct);
        var name=await s.One("SELECT name FROM erp_party WHERE branch_id=@branch AND party_id=@party AND (CASE WHEN @kind='AP' THEN supplier ELSE customer END)",r=>r.GetString(0),("party",party),("kind",kind));
        const string entries="""
            WITH entries AS (
              SELECT document_id,source_id,journal_id,'origin' AS entry_kind,business_date,principal_centavos AS increase,0::bigint AS decrease
              FROM erp_open_document WHERE branch_id=@branch AND party_id=@party AND kind=@kind
              UNION ALL
              SELECT document_id,source_id,journal_id,'settlement',actual_paid_date,0::bigint,amount_centavos
              FROM erp_settlement_allocation WHERE branch_id=@branch AND party_id=@party AND kind=@kind
            )
            """;
        var args=new (string,object?)[]{("party",party),("kind",kind),("from",from),("through",through)};
        var totals=await s.One(entries+"""
            SELECT COALESCE(sum(increase::numeric-decrease) FILTER(WHERE business_date<@from),0),
              COALESCE(sum(increase) FILTER(WHERE business_date BETWEEN @from AND @through),0),
              COALESCE(sum(decrease) FILTER(WHERE business_date BETWEEN @from AND @through),0),
              count(*) FILTER(WHERE business_date BETWEEN @from AND @through)::int
            FROM entries WHERE business_date<=@through
            """,r=>(Opening:r.GetDecimal(0),Charges:r.GetDecimal(1),Settled:r.GetDecimal(2),Count:r.GetInt32(3)),args);
        var rows=await s.Read(entries+"""
            SELECT document_id,source_id,journal_id,entry_kind,business_date,increase,decrease
            FROM entries WHERE business_date BETWEEN @from AND @through ORDER BY business_date,entry_kind,source_id LIMIT @limit OFFSET @offset
            """,r=>new StatementEntry(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),Day(r,4),r.GetInt64(5),r.GetInt64(6)),args.Concat(Page(limit,offset)).ToArray());
        return new(party,name,kind,from,through,totals.Opening,totals.Charges,totals.Settled,totals.Opening+totals.Charges-totals.Settled,totals.Count,rows);
    }
}
