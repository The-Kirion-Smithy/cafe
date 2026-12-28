using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;
public sealed record FinancialPositionRow(Guid AccountId,string Code,string Classification,bool Active,decimal PostedDebitCentavos,decimal PostedCreditCentavos)
{
    public string Group=>Classification.Trim().ToLowerInvariant() switch
    {"asset"=>"asset","liability"=>"liability","equity"=>"equity","income" or "revenue"=>"income","expense" or "cost_of_goods"=>"expense",_=>"unclassified"};
    public decimal SignedDebitBalanceCentavos=>PostedDebitCentavos-PostedCreditCentavos;
}
public sealed record FinancialPositionReport(DateOnly AsOf,IReadOnlyList<FinancialPositionRow> Accounts,decimal PostedDebitCentavos,decimal PostedCreditCentavos,
    decimal ClassifiedAssetCentavos,decimal ClassifiedLiabilityCentavos,decimal ClassifiedEquityCentavos,decimal ClassifiedAccumulatedResultCentavos,
    int UnclassifiedBalanceAccountCount,decimal? AccountingEquationDifferenceCentavos,string Status)
{
    public string Basis=>"posted_journal_business_dates_current_chart_classification";
    public string Limitation=>"Posted classified financial position only. Accumulated income/expense balances are shown separately from posted equity. Missing opening/recognition entries are not inferred. No statutory, tax, cash-flow or CPA acceptance implied.";
}
public sealed partial class PostgresErpTransactions
{
    public async Task<FinancialPositionReport> FinancialPositionAsync(PlatformWork w,DateOnly asOf,CancellationToken ct)
    {
        Scope(w,"journal_read");if(asOf==DateOnly.MinValue||asOf==DateOnly.MaxValue)throw new ArgumentException("Valid as-of business date required");
        var rows=await new Sql(w,ct).Read("""
            WITH totals AS (
              SELECT l.account_id,sum(l.debit_centavos) debit,sum(l.credit_centavos) credit FROM erp_journal_line l JOIN erp_journal j USING(branch_id,journal_id)
              WHERE l.branch_id=@branch AND j.business_date<=@day GROUP BY l.account_id
            )
            SELECT a.account_id,a.code,a.classification,a.active,COALESCE(t.debit,0),COALESCE(t.credit,0)
            FROM erp_account a LEFT JOIN totals t USING(account_id) WHERE a.branch_id=@branch ORDER BY a.code,a.account_id
            """,r=>new FinancialPositionRow(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetDecimal(4),r.GetDecimal(5)),("day",asOf));
        var debit=rows.Sum(x=>x.PostedDebitCentavos);var credit=rows.Sum(x=>x.PostedCreditCentavos);
        if(debit!=credit)throw new InvalidOperationException("Posted ledger does not balance");
        var assets=rows.Where(x=>x.Group=="asset").Sum(x=>x.SignedDebitBalanceCentavos);
        var liabilities=-rows.Where(x=>x.Group=="liability").Sum(x=>x.SignedDebitBalanceCentavos);
        var equity=-rows.Where(x=>x.Group=="equity").Sum(x=>x.SignedDebitBalanceCentavos);
        var result=-rows.Where(x=>x.Group is "income" or "expense").Sum(x=>x.SignedDebitBalanceCentavos);
        var unknown=rows.Count(x=>x.Group=="unclassified"&&x.SignedDebitBalanceCentavos!=0);
        return new(asOf,rows,debit,credit,assets,liabilities,equity,result,unknown,unknown==0?assets-liabilities-equity-result:null,
            unknown!=0?"classification_incomplete":debit==0?"no_posted_balances":"classified_posted_balances");
    }
}
