using System.Globalization;
using System.Text;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private static string CsvText(string value)
    {
        // Spreadsheet text must not be executable, even after leading whitespace.
        var trimmed=value.TrimStart();
        if(trimmed.Length>0&&"=+-@".Contains(trimmed[0]))value="'"+value;
        return "\""+value.Replace("\"","\"\"")+"\"";
    }
    private static string CsvNumber(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);

    public async Task<byte[]> TrialBalanceCsvAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        var report=await TrialBalanceAsync(w,from,through,ct);
        var csv=new StringBuilder("\uFEFFfrom,through,account_id,account_code,classification,active,opening_debit_centavos,opening_credit_centavos,movement_debit_centavos,movement_credit_centavos,closing_debit_centavos,closing_credit_centavos,reporting_group,operating_contribution_centavos\r\n");
        foreach(var row in report.Accounts)
            csv.AppendJoin(',',from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),row.AccountId.ToString("D"),CsvText(row.Code),CsvText(row.Classification),row.Active?"true":"false",
                CsvNumber(row.OpeningDebit),CsvNumber(row.OpeningCredit),CsvNumber(row.MovementDebit),CsvNumber(row.MovementCredit),CsvNumber(row.ClosingDebit),CsvNumber(row.ClosingCredit),CsvText(row.ReportingGroup),
                row.OperatingContributionCentavos is decimal contribution?CsvNumber(contribution):"").Append("\r\n");
        csv.AppendJoin(',',from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"",CsvText("TOTAL"),"","",CsvNumber(report.OpeningDebit),CsvNumber(report.OpeningCredit),CsvNumber(report.MovementDebit),CsvNumber(report.MovementCredit),CsvNumber(report.ClosingDebit),CsvNumber(report.ClosingCredit),"",report.OperatingSummary?.OperatingResultCentavos is decimal result?CsvNumber(result):"").Append("\r\n");
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    public async Task<byte[]> FinancialPositionCsvAsync(PlatformWork w,DateOnly asOf,CancellationToken ct)
    {
        var report=await FinancialPositionAsync(w,asOf,ct);
        var day=asOf.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var csv=new StringBuilder("\uFEFFas_of,account_id,account_code,classification,statement_group,active,posted_debit_centavos,posted_credit_centavos,signed_debit_balance_centavos\r\n");
        foreach(var row in report.Accounts)
            csv.AppendJoin(',',day,row.AccountId.ToString("D"),CsvText(row.Code),CsvText(row.Classification),CsvText(row.Group),row.Active?"true":"false",
                CsvNumber(row.PostedDebitCentavos),CsvNumber(row.PostedCreditCentavos),CsvNumber(row.SignedDebitBalanceCentavos)).Append("\r\n");
        csv.AppendJoin(',',day,"",CsvText("TOTAL"),CsvText(report.Status),"","",CsvNumber(report.PostedDebitCentavos),CsvNumber(report.PostedCreditCentavos),
            report.AccountingEquationDifferenceCentavos is decimal diff?CsvNumber(diff):"").Append("\r\n");
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    public async Task<byte[]> IncomeStatementCsvAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        var report=await IncomeStatementAsync(w,from,through,ct);
        var f=from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);var t=through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var csv=new StringBuilder("\uFEFFfrom,through,account_id,account_code,classification,section,active,movement_debit_centavos,movement_credit_centavos,section_amount_centavos\r\n");
        foreach(var row in report.Accounts)
            csv.AppendJoin(',',f,t,row.AccountId.ToString("D"),CsvText(row.Code),CsvText(row.Classification),CsvText(row.Section),row.Active?"true":"false",
                CsvNumber(row.MovementDebitCentavos),CsvNumber(row.MovementCreditCentavos),CsvNumber(row.SectionAmountCentavos)).Append("\r\n");
        csv.AppendJoin(',',f,t,"",CsvText("GROSS_MARGIN"),CsvText(report.Status),"","","","",report.GrossMarginCentavos is decimal gm?CsvNumber(gm):"").Append("\r\n");
        csv.AppendJoin(',',f,t,"",CsvText("NET_OPERATING_RESULT"),CsvText(report.Status),"","","","",report.NetOperatingResultCentavos is decimal net?CsvNumber(net):"").Append("\r\n");
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    public async Task<byte[]> GeneralLedgerCsvAsync(PlatformWork w,Guid account,DateOnly from,DateOnly through,CancellationToken ct)
    {
        Scope(w,"journal_read");Required(account);ReportDates(from,through);var s=new Sql(w,ct);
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
              COALESCE(sum(debit_centavos) FILTER(WHERE business_date>=@from),0),COALESCE(sum(credit_centavos) FILTER(WHERE business_date>=@from),0) FROM entries
            """,r=>(Opening:r.GetDecimal(0),Debit:r.GetDecimal(1),Credit:r.GetDecimal(2)),args);
        var rows=await s.Read(entries+"""
            , running AS (
              SELECT *,sum(debit_centavos::numeric-credit_centavos) OVER(ORDER BY business_date,created_at,journal_id,line_no ROWS UNBOUNDED PRECEDING) balance FROM entries
            )
            SELECT journal_id,line_no,source_event_id,subject_id,posting_type,business_date,created_at,actor,reversal_of,debit_centavos,credit_centavos,balance
            FROM running WHERE business_date>=@from ORDER BY business_date,created_at,journal_id,line_no
            """,r=>new GeneralLedgerEntry(r.GetGuid(0),r.GetInt32(1),r.GetGuid(2),r.GetGuid(3),r.GetString(4),Day(r,5),new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero),r.GetGuid(7),NullableGuid(r,8),r.GetInt64(9),r.GetInt64(10),r.GetDecimal(11)),args);
        var csv=new StringBuilder("\uFEFFaccount_id,account_code,classification,active,business_date,recorded_at,journal_id,line_no,posting_type,source_id,subject_id,actor_id,reversal_of,debit_centavos,credit_centavos,running_signed_debit_centavos\r\n");
        csv.AppendJoin(',',account.ToString("D"),CsvText(chart.Code),CsvText(chart.Classification),chart.Active?"true":"false",from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"","","",CsvText("OPENING_BALANCE"),"","","","","","",CsvNumber(totals.Opening)).Append("\r\n");
        foreach(var e in rows)
            csv.AppendJoin(',',account.ToString("D"),CsvText(chart.Code),CsvText(chart.Classification),chart.Active?"true":"false",e.BusinessDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                CsvText(e.RecordedAt.ToString("O",CultureInfo.InvariantCulture)),e.JournalId.ToString("D"),e.LineNumber.ToString(CultureInfo.InvariantCulture),CsvText(e.PostingType),
                e.SourceId.ToString("D"),e.SubjectId.ToString("D"),e.ActorId.ToString("D"),e.ReversalOf?.ToString("D")??"",CsvNumber(e.DebitCentavos),CsvNumber(e.CreditCentavos),CsvNumber(e.RunningBalanceCentavos)).Append("\r\n");
        csv.AppendJoin(',',account.ToString("D"),CsvText(chart.Code),CsvText(chart.Classification),chart.Active?"true":"false",through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"","","",CsvText("CLOSING_BALANCE"),"","","","",CsvNumber(totals.Debit),CsvNumber(totals.Credit),CsvNumber(totals.Opening+totals.Debit-totals.Credit)).Append("\r\n");
        return Encoding.UTF8.GetBytes(csv.ToString());
    }
}
