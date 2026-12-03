#if ERP_PLATFORM
using System.Text;
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Income_statement_separates_income_cogs_expense_and_exports_neutralized_csv()
    {
        await using var f=await Fixture.Create();
        var opex=Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,classification,control_mapping,active) VALUES(@b,@opex,'=EXP-OPEX','expense','cash_expense',true)",("opex",opex));
        await f.Run("UPDATE erp_account SET classification='asset' WHERE branch_id=@b AND account_id IN (@inventory,@cash); UPDATE erp_account SET classification='liability' WHERE branch_id=@b AND account_id=@control; UPDATE erp_account SET classification='income' WHERE branch_id=@b AND account_id=@income; UPDATE erp_account SET classification='cost_of_goods' WHERE branch_id=@b AND account_id=@cogs",
            ("inventory",f.Inventory),("cash",f.Cash),("control",f.ReceiptControl),("income",f.TenderControl),("cogs",f.Cogs));
        await MapFinance(f,"cash_expense",opex,f.Cash);
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var demand=f.Demand(2,1);await f.Reserve(demand);await f.Consume(new(Id(),demand.OrderId,Day));
        await f.Post(new(Id(),Id(),TenderPosting.Cash,500,Day));
        var expOp=await DrawerIntent(f,"Expense",100,"Approved opex");
        await CompleteFinance(f,expOp);
        var report=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementAsync(w,Day,Day,t),"journal_read");
        Assert.Equal("classified_posted_movements",report.Status);
        Assert.Equal(500m,report.TotalIncomeCentavos);
        Assert.Equal(200m,report.TotalCostOfGoodsCentavos);
        Assert.Equal(300m,report.GrossMarginCentavos);
        Assert.Equal(100m,report.TotalOperatingExpenseCentavos);
        Assert.Equal(200m,report.NetOperatingResultCentavos);
        Assert.Equal(0,report.UnclassifiedMovementAccountCount);
        var isCsv=Encoding.UTF8.GetString(await f.Tx("erp",(w,t)=>f.Service.IncomeStatementCsvAsync(w,Day,Day,t),"journal_read"));
        Assert.Contains("\"'=EXP-OPEX\"",isCsv);Assert.Contains("\"GROSS_MARGIN\"",isCsv);Assert.Contains(",300\r\n",isCsv);Assert.Contains("\"NET_OPERATING_RESULT\"",isCsv);Assert.Contains(",200\r\n",isCsv);
        var fpCsv=Encoding.UTF8.GetString(await f.Tx("erp",(w,t)=>f.Service.FinancialPositionCsvAsync(w,Day,t),"journal_read"));
        Assert.Contains("\"'=EXP-OPEX\"",fpCsv);Assert.Contains("\"TOTAL\",\"classified_posted_balances\"",fpCsv);
        var glCsv=Encoding.UTF8.GetString(await f.Tx("erp",(w,t)=>f.Service.GeneralLedgerCsvAsync(w,opex,Day,Day,t),"journal_read"));
        Assert.Contains("\"'=EXP-OPEX\"",glCsv);Assert.Contains("\"OPENING_BALANCE\"",glCsv);Assert.Contains("\"CLOSING_BALANCE\"",glCsv);Assert.Contains(",100,0,100\r\n",glCsv);
        await f.Run("UPDATE erp_account SET classification='mystery',active=false WHERE branch_id=@b AND account_id=@opex",("opex",opex));
        var incomplete=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementAsync(w,Day,Day,t),"journal_read");
        Assert.Equal("classification_incomplete",incomplete.Status);Assert.Equal(1,incomplete.UnclassifiedMovementAccountCount);
        Assert.Null(incomplete.GrossMarginCentavos);Assert.Null(incomplete.NetOperatingResultCentavos);
        Assert.False(incomplete.Accounts.Single(x=>x.AccountId==opex).Active);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.IncomeStatementAsync(w,Day,Day,t),"stock_read"));
    }

    [Fact]
    public async Task Historical_profitability_aggregates_complete_and_gates_incomplete_periods()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        await f.Run("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','report.read')""",("id",Id()),("actor",f.Actor));
        var empty=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityAsync(w,Day,Day,t),"stock_read");
        Assert.Equal("no_orders_in_period",empty.CoverageStatus);Assert.Equal(0,empty.TotalOrderCount);Assert.Equal(0m,empty.FullPeriodBillMinusInventoryCostCentavos);
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var reservation=f.Demand(2,1);
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',1,'{\"total\":2500}'::jsonb)",("sale",reservation.OrderId),("shift",f.Shift));
        await f.Reserve(reservation);var consume=await f.Consume(new(Id(),reservation.OrderId,Day));
        var complete=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityAsync(w,Day,Day,t),"stock_read");
        Assert.Equal("complete_period_evidence",complete.CoverageStatus);Assert.Equal(1,complete.CompleteOrderCount);Assert.Equal(0,complete.IncompleteOrderCount);
        Assert.Equal(2500m,complete.CompleteOriginalBillCentavos);Assert.Equal(200m,complete.CompleteNetInventoryCostCentavos);
        Assert.Equal(2300m,complete.CompleteBillMinusInventoryCostCentavos);Assert.Equal(2300m,complete.FullPeriodBillMinusInventoryCostCentavos);
        await f.Return(new(Id(),consume.Effects[0].MovementId,2,3,Id(),f.Manager,"Returned original issue",Day));
        var returned=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityAsync(w,Day,Day,t),"stock_read");
        Assert.Equal(0m,returned.CompleteNetInventoryCostCentavos);Assert.Equal(2500m,returned.FullPeriodBillMinusInventoryCostCentavos);
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',1,'{\"total\":1000}'::jsonb)",("sale",Id()),("shift",f.Shift));
        var partial=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityAsync(w,Day,Day,t),"stock_read");
        Assert.Equal("partial_consumption_evidence",partial.CoverageStatus);Assert.Equal(1,partial.CompleteOrderCount);Assert.Equal(1,partial.IncompleteOrderCount);
        Assert.Equal(2500m,partial.CompleteBillMinusInventoryCostCentavos);Assert.Null(partial.FullPeriodBillMinusInventoryCostCentavos);
        await f.Run("""DELETE FROM branch_grants WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='sales' AND "Action"='report.read'""",("actor",f.Actor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityAsync(w,Day,Day,t),"stock_read"));
    }
}
#endif
