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
            SELECT a.account_id,a.code,a.classification,COALESCE(t.opening,0),COALESCE(t.md,0),COALESCE(t.mc,0),a.active
            FROM erp_account a LEFT JOIN totals t USING(account_id) WHERE a.branch_id=@branch ORDER BY a.code,a.account_id
            """,r=>{
                var opening=r.GetDecimal(3);var debit=r.GetDecimal(4);var credit=r.GetDecimal(5);var closing=opening+debit-credit;
                return new TrialBalanceRow(r.GetGuid(0),r.GetString(1),r.GetString(2),Math.Max(0,opening),Math.Max(0,-opening),debit,credit,Math.Max(0,closing),Math.Max(0,-closing)){Active=r.GetBoolean(6)};
            },("from",from),("through",through));
        var report=new TrialBalanceReport(from,through,rows,rows.Sum(x=>x.OpeningDebit),rows.Sum(x=>x.OpeningCredit),rows.Sum(x=>x.MovementDebit),rows.Sum(x=>x.MovementCredit),rows.Sum(x=>x.ClosingDebit),rows.Sum(x=>x.ClosingCredit));
        if(report.OpeningDebit!=report.OpeningCredit||report.MovementDebit!=report.MovementCredit||report.ClosingDebit!=report.ClosingCredit)
            throw new InvalidOperationException("Ledger is not balanced");
        var income=rows.Where(x=>x.ReportingGroup=="income").Sum(x=>x.MovementCredit-x.MovementDebit);
        var expense=rows.Where(x=>x.ReportingGroup=="expense").Sum(x=>x.MovementDebit-x.MovementCredit);
        // Gross activity matters: offsetting unknown postings still have unknown classification.
        var unknown=rows.Where(x=>x.ReportingGroup=="unclassified"&&(x.MovementDebit!=0||x.MovementCredit!=0)).ToArray();
        return report with{OperatingSummary=new(income,expense,unknown.Length==0?income-expense:null,
            unknown.Length,unknown.Sum(x=>x.MovementDebit),unknown.Sum(x=>x.MovementCredit),
            unknown.Length!=0?"classification_incomplete":report.MovementDebit==0?"no_posted_movements":"classified_posted_movements")};
    }
    public async Task<PartyStatement> PartyStatementAsync(PlatformWork w,Guid party,string kind,DateOnly from,DateOnly through,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");Required(party);ReportDates(from,through);
        if(kind is not ("AP" or "AR"))throw new ArgumentException("AP or AR required");
        var s=new Sql(w,ct);
        var name=await s.One("SELECT name FROM erp_party WHERE branch_id=@branch AND party_id=@party AND (CASE WHEN @kind='AP' THEN supplier ELSE customer END)",r=>r.GetString(0),("party",party),("kind",kind));
        const string entries="""
            WITH entries AS (
              SELECT d.document_id,d.source_id,d.journal_id,'origin' AS entry_kind,d.business_date,d.principal_centavos AS increase,0::bigint AS decrease,
                d.business_date AS document_date,NULL::date AS paid_date,d.created_at AS recorded_at,NULL::uuid AS allocation_id
              FROM erp_open_document d WHERE d.branch_id=@branch AND d.party_id=@party AND d.kind=@kind
              UNION ALL
              SELECT a.document_id,a.source_id,a.journal_id,'settlement',a.actual_paid_date,0::bigint,a.amount_centavos,
                d.business_date,a.actual_paid_date,a.recorded_at,a.allocation_id
              FROM erp_settlement_allocation a JOIN erp_open_document d USING(branch_id,document_id)
              WHERE a.branch_id=@branch AND a.party_id=@party AND a.kind=@kind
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
            , running AS (
              SELECT *,sum(increase::numeric-decrease) OVER(ORDER BY business_date,entry_kind,source_id ROWS UNBOUNDED PRECEDING) AS balance
              FROM entries WHERE business_date<=@through
            )
            SELECT document_id,source_id,journal_id,entry_kind,business_date,increase,decrease,document_date,paid_date,recorded_at,allocation_id,balance
            FROM running WHERE business_date BETWEEN @from AND @through ORDER BY business_date,entry_kind,source_id LIMIT @limit OFFSET @offset
            """,r=>new StatementEntry(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),Day(r,4),r.GetInt64(5),r.GetInt64(6)){
                DocumentBusinessDate=Day(r,7),ActualPaidDate=r.IsDBNull(8)?null:Day(r,8),
                RecordedAt=new DateTimeOffset(r.GetDateTime(9),TimeSpan.Zero),AllocationId=NullableGuid(r,10),RunningBalanceCentavos=r.GetDecimal(11)
            },args.Concat(Page(limit,offset)).ToArray());
        return new(party,name,kind,from,through,totals.Opening,totals.Charges,totals.Settled,totals.Opening+totals.Charges-totals.Settled,totals.Count,rows);
    }

    public Task<List<SupplierReturnRow>> SupplierReturnsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"procurement_read");
        return new Sql(w,ct).Read("""
            SELECT sr.return_id,sr.receipt_id,rr.supplier_id,sr.quantity,sr.cost_centavos,sr.movement_id,sr.journal_id,sr.business_date
            FROM erp_supplier_return sr JOIN erp_receiving_report rr USING(branch_id,receipt_id)
            WHERE sr.branch_id=@branch ORDER BY sr.created_at DESC,sr.return_id LIMIT @limit OFFSET @offset
            """,r=>new SupplierReturnRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetDecimal(3),r.GetInt64(4),r.GetGuid(5),NullableGuid(r,6),Day(r,7)),Page(limit,offset));
    }

    public async Task<LedgerReconciliationReport> LedgerReconciliationAsync(PlatformWork w,CancellationToken ct)
    {
        Scope(w,"journal_read");
        var s=new Sql(w,ct);
        // Current all-posted snapshot, not an arbitrary historical inventory valuation.
        var stock=await s.One("""
            WITH movements AS (
                SELECT location_id,item_id,sum(quantity_delta) qty,sum(reserved_delta) reserved,sum(value_delta_centavos) value
                FROM erp_stock_movement WHERE branch_id=@branch GROUP BY location_id,item_id
            ), balances AS (
                SELECT location_id,item_id,quantity,reserved,value_centavos FROM erp_stock_balance WHERE branch_id=@branch
            )
            SELECT COALESCE(sum(b.value_centavos),0),COALESCE(sum(m.value),0),
                count(*) FILTER(WHERE COALESCE(b.quantity,0)<>COALESCE(m.qty,0)
                    OR COALESCE(b.reserved,0)<>COALESCE(m.reserved,0) OR COALESCE(b.value_centavos,0)<>COALESCE(m.value,0))::int
            FROM balances b FULL JOIN movements m USING(location_id,item_id)
            """,r=>(Balance:r.GetDecimal(0),Movement:r.GetDecimal(1),Mismatch:r.GetInt32(2)));
        var inventory=await s.Read("""
            SELECT p.debit_account_id,COALESCE((SELECT sum(l.debit_centavos::numeric-l.credit_centavos) FROM erp_journal_line l
                WHERE l.branch_id=p.branch_id AND l.account_id=p.debit_account_id),0)
            FROM erp_posting_map p WHERE p.branch_id=@branch AND p.posting_type='inventory_receipt' AND p.policy_approved
            """,r=>(Account:r.GetGuid(0),Balance:r.GetDecimal(1)));
        // Distinct historical stock account identities; do not hide mapping drift under a net total.
        var historical=await s.Read("""
            SELECT DISTINCT l.account_id FROM erp_stock_movement m
            JOIN erp_journal_line l ON l.branch_id=m.branch_id AND l.journal_id=m.journal_id
            WHERE m.branch_id=@branch AND ((m.value_delta_centavos>0 AND l.debit_centavos>0) OR
                (m.value_delta_centavos<0 AND l.credit_centavos>0))
            """,r=>r.GetGuid(0));
        // A matching grand total is not sufficient: validate original monetary
        // movement groups against their exact journal lineage and signed side.
        // One consumption journal may cover multiple ingredient movements.
        var stockJournalMismatch=await s.One("""
            WITH effects AS (
              SELECT journal_id,event_source,subject_id,
                COALESCE(sum(value_delta_centavos::numeric) FILTER(WHERE value_delta_centavos>0),0) debit,
                COALESCE(sum(-(value_delta_centavos::numeric)) FILTER(WHERE value_delta_centavos<0),0) credit
              FROM erp_stock_movement WHERE branch_id=@branch AND value_delta_centavos<>0
              GROUP BY journal_id,event_source,subject_id
            )
            SELECT count(*)::int FROM effects e
            LEFT JOIN erp_journal j ON j.branch_id=@branch AND j.journal_id=e.journal_id
              AND j.source_event_id=e.event_source AND j.subject_id=e.subject_id
            LEFT JOIN LATERAL (
              SELECT count(*) FILTER(WHERE l.debit_centavos>0) debit_lines,
                count(*) FILTER(WHERE l.credit_centavos>0) credit_lines,
                COALESCE(sum(l.debit_centavos),0) debit,COALESCE(sum(l.credit_centavos),0) credit
              FROM erp_journal_line l WHERE l.branch_id=@branch AND l.journal_id=j.journal_id
            ) sides ON true
            WHERE j.journal_id IS NULL OR (e.debit>0 AND (sides.debit_lines<>1 OR sides.debit<>e.debit))
              OR (e.credit>0 AND (sides.credit_lines<>1 OR sides.credit<>e.credit))
            """,r=>r.GetInt32(0));
        const string control="""
            WITH documents AS (
                SELECT d.kind,d.document_id,d.outstanding_centavos,
                    (SELECT CASE WHEN count(*)=1 AND sum(CASE WHEN d.kind='AP' THEN l.credit_centavos ELSE l.debit_centavos END)=d.principal_centavos
                        THEN (array_agg(l.account_id))[1] ELSE NULL END
                     FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id)
                     WHERE l.branch_id=d.branch_id AND l.journal_id=d.journal_id
                     AND j.source_event_id=d.source_id AND j.subject_id=d.document_id AND j.business_date=d.business_date
                     AND j.reversal_of IS NULL AND j.posting_type=CASE WHEN d.kind='AP' THEN 'ap_invoice' ELSE 'ar_invoice' END
                     AND ((d.kind='AP' AND l.credit_centavos>0) OR (d.kind='AR' AND l.debit_centavos>0))) account_id
                FROM erp_open_document d WHERE d.branch_id=@branch
            ), keys AS (
                SELECT kind,account_id FROM documents WHERE account_id IS NOT NULL
                UNION
                SELECT CASE WHEN posting_type='ap_invoice' THEN 'AP' ELSE 'AR' END,
                    CASE WHEN posting_type='ap_invoice' THEN credit_account_id ELSE debit_account_id END
                FROM erp_posting_map WHERE branch_id=@branch AND policy_approved AND posting_type IN ('ap_invoice','ar_invoice')
            )
            """;
        var controls=await s.Read(control+"""
            SELECT k.kind,k.account_id,a.code,COALESCE((SELECT sum(d.outstanding_centavos) FROM documents d
                 WHERE d.kind=k.kind AND d.account_id=k.account_id),0),
                COALESCE((SELECT sum(CASE WHEN k.kind='AP' THEN l.credit_centavos::numeric-l.debit_centavos
                    ELSE l.debit_centavos::numeric-l.credit_centavos END)
                    FROM erp_journal_line l WHERE l.branch_id=@branch AND l.account_id=k.account_id),0),
                EXISTS(SELECT 1 FROM keys other WHERE other.account_id=k.account_id AND other.kind<>k.kind)
            FROM keys k JOIN erp_account a ON a.branch_id=@branch AND a.account_id=k.account_id ORDER BY k.kind,a.code
            """,r=>new ControlReconciliationRow(r.GetString(0),r.GetGuid(1),r.GetString(2),r.GetDecimal(3),r.GetDecimal(4),r.GetBoolean(5)));
        var unlinked=await s.One(control+"SELECT count(*)::int FROM documents WHERE account_id IS NULL",r=>r.GetInt32(0));
        var drawer=await s.One("""
            SELECT count(*)::int FROM sales_drawer_operation d WHERE d.branch_id=@branch AND d.state='Applied'
                AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=d.branch_id AND j.source_event_id=d.operation_id
                  AND j.subject_id=d.operation_id AND j.posting_type IN ('drawer_cash_in','drawer_cash_out','drawer_drop','cash_expense'))
            """,r=>r.GetInt32(0));
        var allocationMismatch=await s.One("""
            SELECT count(*)::int FROM erp_open_document d WHERE d.branch_id=@branch AND d.outstanding_centavos::numeric<>
              d.principal_centavos::numeric-COALESCE((SELECT sum(a.amount_centavos) FROM erp_settlement_allocation a
                WHERE a.branch_id=d.branch_id AND a.document_id=d.document_id),0)
            """,r=>r.GetInt32(0));
        var allocationJournalMismatch=await s.One(control+"""
            SELECT count(*)::int FROM erp_settlement_allocation a
            LEFT JOIN documents d ON d.document_id=a.document_id AND d.kind=a.kind
            WHERE a.branch_id=@branch AND (d.account_id IS NULL OR NOT EXISTS(
              SELECT 1 FROM erp_journal j JOIN erp_journal_line l USING(branch_id,journal_id)
              WHERE j.branch_id=a.branch_id AND j.journal_id=a.journal_id
                AND j.source_event_id=a.source_id AND j.subject_id=a.allocation_id AND j.business_date=a.actual_paid_date
                AND j.reversal_of IS NULL AND j.posting_type=CASE WHEN a.kind='AP' THEN 'ap_payment' ELSE 'ar_collection' END
                AND l.account_id=d.account_id
                AND ((a.kind='AP' AND l.debit_centavos=a.amount_centavos) OR (a.kind='AR' AND l.credit_centavos=a.amount_centavos))
            ) OR (SELECT count(*) FROM erp_journal_line l WHERE l.branch_id=a.branch_id AND l.journal_id=a.journal_id)<>2)
            """,r=>r.GetInt32(0));
        return new(stock.Balance,stock.Movement,stock.Mismatch,inventory.Count==1?inventory[0].Account:null,
            inventory.Count==1?inventory[0].Balance:null,historical.Count,unlinked,drawer,controls)
            {HistoricalInventoryMappingMismatch=inventory.Count==1&&historical.Any(x=>x!=inventory[0].Account),
                ControlMismatchCount=controls.Count(x=>x.Status!="matched"),DocumentAllocationMismatchCount=allocationMismatch,
                HistoricalStockJournalMismatchCount=stockJournalMismatch,AllocationJournalMismatchCount=allocationJournalMismatch};
    }
}
