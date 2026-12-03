using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record IncomeStatementRow(Guid AccountId,string Code,string Classification,bool Active,string Section,
    decimal MovementDebitCentavos,decimal MovementCreditCentavos,decimal SectionAmountCentavos);
public sealed record IncomeStatementReport(DateOnly From,DateOnly Through,IReadOnlyList<IncomeStatementRow> Accounts,
    decimal TotalIncomeCentavos,decimal TotalCostOfGoodsCentavos,decimal TotalOperatingExpenseCentavos,
    decimal? GrossMarginCentavos,decimal? NetOperatingResultCentavos,
    int UnclassifiedMovementAccountCount,decimal UnclassifiedMovementDebitCentavos,decimal UnclassifiedMovementCreditCentavos,string Status)
{
    public string Basis=>"posted_journal_business_dates_current_chart_classification";
    public string Limitation=>"Posted classified period movements only, separating explicit income, cost_of_goods and operating expense classifications. Current chart classifications apply; missing recognition entries, tax provisions and historical cost coverage are not inferred. Not statutory or CPA acceptance.";
}

public sealed record HistoricalProfitabilitySummary(DateOnly From,DateOnly Through,int TotalOrderCount,int CompleteOrderCount,int IncompleteOrderCount,
    decimal CompleteOriginalBillCentavos,decimal CompleteConsumedCostCentavos,decimal CompleteReturnedCostCentavos,
    decimal CompleteNetInventoryCostCentavos,decimal CompleteBillMinusInventoryCostCentavos,decimal? FullPeriodBillMinusInventoryCostCentavos,string CoverageStatus)
{
    public string Basis=>"immutable_order_bills_and_linked_consumption_return_movements_by_sale_shift_date";
    public string Limitation=>"Original bills are not net revenue and exclude unposted discounts, refunds or operating expenses. Full-period contribution stays unknown whenever any order lacks complete consumption or bill evidence. Current MWA, recipes, prices and account mappings are never inferred.";
}

public sealed partial class PostgresErpTransactions
{
    public async Task<IncomeStatementReport> IncomeStatementAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        var tb=await TrialBalanceAsync(w,from,through,ct);
        var rows=new List<IncomeStatementRow>();
        foreach(var a in tb.Accounts)
        {
            var cls=a.Classification.Trim().ToLowerInvariant();
            string? section=cls switch
            {
                "income" or "revenue"=>"income",
                "cost_of_goods"=>"cost_of_goods",
                "expense"=>"operating_expense",
                "asset" or "liability" or "equity"=>null,
                _=>a.MovementDebit!=0||a.MovementCredit!=0?"unclassified":null
            };
            if(section is null)continue;
            var amount=section is "cost_of_goods" or "operating_expense"?a.MovementDebit-a.MovementCredit:a.MovementCredit-a.MovementDebit;
            rows.Add(new(a.AccountId,a.Code,a.Classification,a.Active,section,a.MovementDebit,a.MovementCredit,amount));
        }
        var income=rows.Where(x=>x.Section=="income").Sum(x=>x.SectionAmountCentavos);
        var cogs=rows.Where(x=>x.Section=="cost_of_goods").Sum(x=>x.SectionAmountCentavos);
        var opex=rows.Where(x=>x.Section=="operating_expense").Sum(x=>x.SectionAmountCentavos);
        var unknown=rows.Where(x=>x.Section=="unclassified").ToArray();
        var hasActivity=rows.Any(x=>x.MovementDebitCentavos!=0||x.MovementCreditCentavos!=0);
        return new(from,through,rows,income,cogs,opex,
            unknown.Length==0?income-cogs:null,
            unknown.Length==0?income-cogs-opex:null,
            unknown.Length,unknown.Sum(x=>x.MovementDebitCentavos),unknown.Sum(x=>x.MovementCreditCentavos),
            unknown.Length!=0?"classification_incomplete":hasActivity?"classified_posted_movements":"no_posted_movements");
    }

    public async Task<HistoricalProfitabilitySummary> HistoricalProfitabilityAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        Scope(w,"stock_read");ReportDates(from,through);var s=new Sql(w,ct);
        if(await s.Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"sales","report.read",ct) is null)
            throw new UnauthorizedAccessException("Historical profitability requires sales report and stock valuation access");
        var orders=await s.Read("""
            SELECT o.sale_id,o.state,sh.business_date,
                CASE WHEN jsonb_typeof(o.bill_snapshot->'total')='number' THEN
                    CASE WHEN (o.bill_snapshot->>'total')::numeric BETWEEN 1 AND 9223372036854775807
                        AND trunc((o.bill_snapshot->>'total')::numeric)=(o.bill_snapshot->>'total')::numeric
                    THEN (o.bill_snapshot->>'total')::bigint END END,ro.state
            FROM sales_order o JOIN sales_shift sh USING(branch_id,shift_id)
            LEFT JOIN erp_reservation_order ro ON ro.branch_id=o.branch_id AND ro.order_id=o.sale_id
            WHERE o.branch_id=@branch AND sh.business_date BETWEEN @from AND @through
            ORDER BY sh.business_date,o.sale_id
            """,r=>(Id:r.GetGuid(0),State:r.GetString(1),Day:Day(r,2),Bill:r.IsDBNull(3)?(long?)null:r.GetInt64(3),Reservation:r.IsDBNull(4)?null:r.GetString(4)),
            ("from",from),("through",through));
        int complete=0,incomplete=0;decimal bills=0,consumed=0,returned=0,netCost=0;
        foreach(var order in orders)
        {
            var eval=await EvaluateOrderCostAsync(s,order.Id,order.State,order.Day,order.Bill,order.Reservation);
            if(eval.CostCoverageStatus=="complete_consumption_evidence"&&eval.OriginalBillCentavos is long bill&&eval.ConsumedCostCentavos is decimal c&&eval.ReturnedCostCentavos is decimal ret&&eval.NetInventoryCostCentavos is decimal net)
            {complete++;bills+=bill;consumed+=c;returned+=ret;netCost+=net;}
            else incomplete++;
        }
        var completeMargin=bills-netCost;
        var status=orders.Count==0?"no_orders_in_period":incomplete==0?"complete_period_evidence":complete>0?"partial_consumption_evidence":"incomplete_consumption_evidence";
        return new(from,through,orders.Count,complete,incomplete,bills,consumed,returned,netCost,completeMargin,incomplete==0?completeMargin:null,status);
    }
}
