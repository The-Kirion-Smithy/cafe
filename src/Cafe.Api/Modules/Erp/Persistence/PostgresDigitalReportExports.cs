using System.Globalization;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private static void DigitalExportsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("PDF and Excel report exports require development/qualification profile");
#endif
    }

    private static string IsoDay(DateOnly d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private static string PhpAmount(decimal centavos)=>string.Create(CultureInfo.InvariantCulture,$"PHP {centavos/100m:N2}");
    private static string GeneratedUtc()=>DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"Z";

    private static async Task<string> BranchLabelAsync(Sql s,Guid branchId)
    {
        var names=await s.Read("""SELECT "Name" FROM branch_profiles WHERE "BranchId"=@branch LIMIT 1""",r=>r.GetString(0));
        return names.Count>0&&!string.IsNullOrWhiteSpace(names[0])?$"{names[0]} ({branchId:D})":branchId.ToString("D");
    }

    public async Task<byte[]> TrialBalanceDigitalExportAsync(PlatformWork w,DateOnly from,DateOnly through,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();
        var report=await TrialBalanceAsync(w,from,through,ct);
        var branch=await BranchLabelAsync(new Sql(w,ct),w.Scope.BranchId);
        var meta=new[]{$"Branch: {branch} | Currency: PHP",$"Period: {IsoDay(from)} to {IsoDay(through)}",
            $"Status: {report.OperatingSummary?.Status??"posted"} | Generated UTC: {GeneratedUtc()}"};
        var headers=new[]{"Account Code","Class","Active","Open Dr","Open Cr","Move Dr","Move Cr","Close Dr","Close Cr","Group","Operating"};
        var rows=report.Accounts.Select(r=>(IReadOnlyList<ReportCell>)[
            new(r.Code),new(r.Classification),new(r.Active?"Yes":"No"),
            new(r.OpeningDebit,true),new(r.OpeningCredit,true),new(r.MovementDebit,true),new(r.MovementCredit,true),
            new(r.ClosingDebit,true),new(r.ClosingCredit,true),new(r.ReportingGroup),new(r.OperatingContributionCentavos,true)
        ]).ToList();
        rows.Add([new("TOTAL"),new(""),new(""),new(report.OpeningDebit,true),new(report.OpeningCredit,true),
            new(report.MovementDebit,true),new(report.MovementCredit,true),new(report.ClosingDebit,true),new(report.ClosingCredit,true),
            new(""),new(report.OperatingSummary?.OperatingResultCentavos,true)]);
        const string limitation="Posted trial balance from persisted journal business dates only. Not statutory or CPA acceptance.";
        return RenderFormat(format,"Trial Balance",meta,headers,rows,limitation);
    }

    public async Task<byte[]> FinancialPositionDigitalExportAsync(PlatformWork w,DateOnly asOf,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();
        var report=await FinancialPositionAsync(w,asOf,ct);
        var branch=await BranchLabelAsync(new Sql(w,ct),w.Scope.BranchId);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | As Of: {IsoDay(asOf)} | Generated UTC: {GeneratedUtc()}",
            $"Status: {report.Status} | Unclassified Accounts: {report.UnclassifiedBalanceAccountCount.ToString(CultureInfo.InvariantCulture)}",
            $"Assets {PhpAmount(report.ClassifiedAssetCentavos)} | Liabilities {PhpAmount(report.ClassifiedLiabilityCentavos)} | Equity {PhpAmount(report.ClassifiedEquityCentavos)} | Accumulated Result {PhpAmount(report.ClassifiedAccumulatedResultCentavos)}"
        };
        var headers=new[]{"Account Code","Classification","Statement Group","Active","Posted Debit","Posted Credit","Signed Balance"};
        var rows=report.Accounts.Select(r=>(IReadOnlyList<ReportCell>)[
            new(r.Code),new(r.Classification),new(r.Group),new(r.Active?"Yes":"No"),
            new(r.PostedDebitCentavos,true),new(r.PostedCreditCentavos,true),new(r.SignedDebitBalanceCentavos,true)
        ]).ToList();
        rows.Add([new("TOTAL"),new(report.Status),new(""),new(""),new(report.PostedDebitCentavos,true),new(report.PostedCreditCentavos,true),new(report.AccountingEquationDifferenceCentavos,true)]);
        return RenderFormat(format,"Financial Position",meta,headers,rows,report.Limitation);
    }

    public async Task<byte[]> IncomeStatementDigitalExportAsync(PlatformWork w,DateOnly from,DateOnly through,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();
        var report=await IncomeStatementAsync(w,from,through,ct);
        var branch=await BranchLabelAsync(new Sql(w,ct),w.Scope.BranchId);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | Period: {IsoDay(from)} to {IsoDay(through)}",
            $"Status: {report.Status} | Unclassified Accounts: {report.UnclassifiedMovementAccountCount.ToString(CultureInfo.InvariantCulture)} | Generated UTC: {GeneratedUtc()}"
        };
        var headers=new[]{"Account Code","Classification","Section","Active","Movement Debit","Movement Credit","Section Amount"};
        var rows=report.Accounts.Select(r=>(IReadOnlyList<ReportCell>)[
            new(r.Code),new(r.Classification),new(r.Section),new(r.Active?"Yes":"No"),
            new(r.MovementDebitCentavos,true),new(r.MovementCreditCentavos,true),new(r.SectionAmountCentavos,true)
        ]).ToList();
        rows.Add([new("GROSS_MARGIN"),new(report.Status),new("summary"),new(""),new(null),new(null),new(report.GrossMarginCentavos,true)]);
        rows.Add([new("NET_OPERATING_RESULT"),new(report.Status),new("summary"),new(""),new(null),new(null),new(report.NetOperatingResultCentavos,true)]);
        return RenderFormat(format,"Income Statement",meta,headers,rows,report.Limitation);
    }

    public async Task<byte[]> GeneralLedgerDigitalExportAsync(PlatformWork w,Guid account,DateOnly from,DateOnly through,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();Scope(w,"journal_read");Required(account);ReportDates(from,through);var s=new Sql(w,ct);
        var branch=await BranchLabelAsync(s,w.Scope.BranchId);
        var chart=await s.One("SELECT code,classification,active FROM erp_account WHERE branch_id=@branch AND account_id=@account",
            r=>(Code:r.GetString(0),Classification:r.GetString(1),Active:r.GetBoolean(2)),("account",account));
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
              COALESCE(sum(debit_centavos) FILTER(WHERE business_date>=@from),0),COALESCE(sum(credit_centavos) FILTER(WHERE business_date>=@from),0) FROM entries
            """,r=>(Opening:r.GetDecimal(0),Debit:r.GetDecimal(1),Credit:r.GetDecimal(2)),args);
        var glRows=await s.Read(entries+"""
            , running AS (
              SELECT *,sum(debit_centavos::numeric-credit_centavos) OVER(ORDER BY business_date,created_at,journal_id,line_no ROWS UNBOUNDED PRECEDING) balance FROM entries
            )
            SELECT journal_id,line_no,source_event_id,subject_id,posting_type,business_date,created_at,actor,reversal_of,debit_centavos,credit_centavos,balance
            FROM running WHERE business_date>=@from ORDER BY business_date,created_at,journal_id,line_no
            """,r=>new GeneralLedgerEntry(r.GetGuid(0),r.GetInt32(1),r.GetGuid(2),r.GetGuid(3),r.GetString(4),Day(r,5),new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero),r.GetGuid(7),NullableGuid(r,8),r.GetInt64(9),r.GetInt64(10),r.GetDecimal(11)),args);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | Generated UTC: {GeneratedUtc()}",
            $"Account: {chart.Code} ({chart.Classification}) | Active: {(chart.Active?"Yes":"No")} | Period: {IsoDay(from)} to {IsoDay(through)}"
        };
        var headers=new[]{"Date","Journal","Line","Posting Type","Source","Debit","Credit","Running Balance"};
        var rows=new List<IReadOnlyList<ReportCell>>{new ReportCell[]{new(IsoDay(from)),new(""),new(null),new("OPENING_BALANCE"),new(""),new(null),new(null),new(totals.Opening,true)}};
        foreach(var e in glRows)
            rows.Add([new(IsoDay(e.BusinessDate)),new(e.JournalId.ToString("D")),new(e.LineNumber),new(e.PostingType),new(e.SourceId.ToString("D")),
                new(e.DebitCentavos,true),new(e.CreditCentavos,true),new(e.RunningBalanceCentavos,true)]);
        rows.Add([new(IsoDay(through)),new(""),new(null),new("CLOSING_BALANCE"),new(""),new(totals.Debit,true),new(totals.Credit,true),new(totals.Opening+totals.Debit-totals.Credit,true)]);
        const string limitation="Complete posted account entries for selected period. Current account labels/classification apply. Not statutory accounting acceptance.";
        return RenderFormat(format,"General Ledger",meta,headers,rows,limitation);
    }

    public async Task<byte[]> HistoricalProfitabilityDigitalExportAsync(PlatformWork w,DateOnly from,DateOnly through,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();
        var report=await HistoricalProfitabilityAsync(w,from,through,ct);
        var branch=await BranchLabelAsync(new Sql(w,ct),w.Scope.BranchId);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | Period: {IsoDay(from)} to {IsoDay(through)}",
            $"Coverage Status: {report.CoverageStatus} | Generated UTC: {GeneratedUtc()}"
        };
        var headers=new[]{"Metric","Value"};
        var rows=new List<IReadOnlyList<ReportCell>>
        {
            new ReportCell[]{new("Total Orders"),new(report.TotalOrderCount)},
            new ReportCell[]{new("Orders With Complete Evidence"),new(report.CompleteOrderCount)},
            new ReportCell[]{new("Orders With Incomplete Evidence"),new(report.IncompleteOrderCount)},
            new ReportCell[]{new("Complete Original Bills"),new(report.CompleteOriginalBillCentavos,true)},
            new ReportCell[]{new("Complete Consumed Inventory Cost"),new(report.CompleteConsumedCostCentavos,true)},
            new ReportCell[]{new("Complete Returned Inventory Cost"),new(report.CompleteReturnedCostCentavos,true)},
            new ReportCell[]{new("Complete Net Inventory Cost"),new(report.CompleteNetInventoryCostCentavos,true)},
            new ReportCell[]{new("Complete Bill Minus Inventory Cost"),new(report.CompleteBillMinusInventoryCostCentavos,true)},
            new ReportCell[]{new("Full Period Bill Minus Inventory Cost"),new(report.FullPeriodBillMinusInventoryCostCentavos,true)}
        };
        return RenderFormat(format,"Historical Profitability",meta,headers,rows,report.Limitation);
    }

    public async Task<byte[]> AgingDigitalExportAsync(PlatformWork w,string kind,DateOnly asOf,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();AgingAndTreasuryEnabled();Scope(w,"finance_read");
        if(kind is not ("AP" or "AR"))throw new ArgumentException("AP or AR required");
        if(asOf==DateOnly.MinValue||asOf==DateOnly.MaxValue)throw new ArgumentException("Valid as-of business date required");
        var s=new Sql(w,ct);var branch=await BranchLabelAsync(s,w.Scope.BranchId);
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
        var allRows=await s.Read(cte+"""
            SELECT document_id,party_id,party_name,kind,business_date,revision_id,due_date,principal_centavos,outstanding_centavos,days_overdue,bucket
            FROM open_docs ORDER BY due_date ASC NULLS LAST,business_date ASC,document_id ASC
            """,r=>new AgingDocumentRow(r.GetGuid(0),r.GetGuid(1),r.IsDBNull(2)?null:r.GetString(2),r.GetString(3),Day(r,4),NullableGuid(r,5),r.IsDBNull(6)?null:Day(r,6),
                r.GetInt64(7),r.GetInt64(8),r.IsDBNull(9)?null:r.GetInt32(9),r.GetString(10)),("kind",kind),("day",asOf));
        var total=allRows.Sum(x=>(decimal)x.OutstandingCentavos);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | Generated UTC: {GeneratedUtc()}",
            $"As Of: {IsoDay(asOf)} | Open Documents: {allRows.Count.ToString(CultureInfo.InvariantCulture)} | Total Outstanding: {PhpAmount(total)}"
        };
        var headers=new[]{"Document","Party","Doc Date","Due Date","Days Overdue","Bucket","Principal","Outstanding"};
        var rows=allRows.Select(r=>(IReadOnlyList<ReportCell>)[
            new(r.DocumentId.ToString("D")),new(r.PartyName??r.PartyId.ToString("D")),new(IsoDay(r.BusinessDate)),
            new(r.DueDate is DateOnly d?IsoDay(d):null),new(r.DaysOverdue),new(r.Bucket),
            new(r.PrincipalCentavos,true),new(r.OutstandingCentavos,true)
        ]).ToList();
        rows.Add([new("TOTAL"),new(""),new(""),new(""),new(null),new(""),new(null),new(total,true)]);
        const string limitation="Complete unpaginated open-document aging using explicit persisted due dates only. Documents without due dates remain in no_due_date.";
        return RenderFormat(format,$"{kind} Aging Report",meta,headers,rows,limitation);
    }

    public async Task<byte[]> PartyStatementDigitalExportAsync(PlatformWork w,Guid party,string kind,DateOnly from,DateOnly through,string format,CancellationToken ct)
    {
        DigitalExportsEnabled();Scope(w,"finance_read");Required(party);ReportDates(from,through);
        if(kind is not ("AP" or "AR"))throw new ArgumentException("AP or AR required");
        var s=new Sql(w,ct);var branch=await BranchLabelAsync(s,w.Scope.BranchId);
        var name=await s.One("SELECT name FROM erp_party WHERE branch_id=@branch AND party_id=@party AND (CASE WHEN @kind='AP' THEN supplier ELSE customer END)",
            r=>r.GetString(0),("party",party),("kind",kind));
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
              COALESCE(sum(decrease) FILTER(WHERE business_date BETWEEN @from AND @through),0)
            FROM entries WHERE business_date<=@through
            """,r=>(Opening:r.GetDecimal(0),Charges:r.GetDecimal(1),Settled:r.GetDecimal(2)),args);
        var stmtRows=await s.Read(entries+"""
            , running AS (
              SELECT *,sum(increase::numeric-decrease) OVER(ORDER BY business_date,entry_kind,source_id ROWS UNBOUNDED PRECEDING) AS balance
              FROM entries WHERE business_date<=@through
            )
            SELECT document_id,source_id,journal_id,entry_kind,business_date,increase,decrease,balance
            FROM running WHERE business_date BETWEEN @from AND @through ORDER BY business_date,entry_kind,source_id
            """,r=>(Doc:r.GetGuid(0),Source:r.GetGuid(1),Journal:r.GetGuid(2),Kind:r.GetString(3),Day:Day(r,4),Inc:r.GetInt64(5),Dec:r.GetInt64(6),Bal:r.GetDecimal(7)),args);
        var meta=new[]{
            $"Branch: {branch} | Currency: PHP | Generated UTC: {GeneratedUtc()}",
            $"Party: {name} ({party:D}) | Period: {IsoDay(from)} to {IsoDay(through)}"
        };
        var headers=new[]{"Date","Entry Kind","Document","Journal","Charges","Settled","Running Balance"};
        var rows=new List<IReadOnlyList<ReportCell>>{new ReportCell[]{new(IsoDay(from)),new("OPENING_BALANCE"),new(""),new(""),new(null),new(null),new(totals.Opening,true)}};
        foreach(var e in stmtRows)
            rows.Add([new(IsoDay(e.Day)),new(e.Kind),new(e.Doc.ToString("D")),new(e.Journal.ToString("D")),
                new(e.Inc,true),new(e.Dec,true),new(e.Bal,true)]);
        rows.Add([new(IsoDay(through)),new("CLOSING_BALANCE"),new(""),new(""),new(totals.Charges,true),new(totals.Settled,true),new(totals.Opening+totals.Charges-totals.Settled,true)]);
        const string limitation="Complete unpaginated persisted open-document and settlement statement for selected period.";
        return RenderFormat(format,$"{kind} Statement of Account",meta,headers,rows,limitation);
    }

    private static byte[] RenderFormat(string format,string title,IReadOnlyList<string> meta,IReadOnlyList<string> headers,
        IReadOnlyList<IReadOnlyList<ReportCell>> rows,string limitation)=>format switch
    {
        "pdf"=>DigitalReportRenderer.RenderPdf(title,meta,headers,rows,limitation),
        "xlsx"=>DigitalReportRenderer.RenderXlsx(title,meta,headers,rows,limitation),
        _=>throw new ArgumentException("Supported export formats are pdf and xlsx")
    };
}
