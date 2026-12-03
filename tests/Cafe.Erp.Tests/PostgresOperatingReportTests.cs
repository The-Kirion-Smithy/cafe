#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Period_operating_report_uses_signed_posted_dates_and_inactive_accounts_not_cash_or_purchases()
    {
        await using var f=await Fixture.Create();
        await f.Run("UPDATE erp_account SET classification='asset' WHERE branch_id=@b");
        await f.Run("UPDATE erp_account SET classification='revenue' WHERE branch_id=@b AND account_id=@id",("id",f.TenderControl));
        await f.Run("UPDATE erp_account SET classification='cost_of_goods' WHERE branch_id=@b AND account_id=@id",("id",f.Cogs));
        var priorSale=Id();
        var prior=await f.Post(new(Id(),priorSale,TenderPosting.Cash,2000,Day.AddDays(-1)));
        await f.Post(new(Id(),Id(),TenderPosting.Cash,10000,Day));
        await f.Reverse(new(Id(),prior.JournalId!.Value,priorSale,2000,Id(),f.Manager,"Prior-day sale reversal",Day));
        await f.Receive(new(Id(),f.Key,10,1000,0,Day.AddDays(-1)));
        var reservation=f.Demand(2,1);await f.Reserve(reservation);
        await f.Consume(new(Id(),reservation.OrderId,Day));
        await f.Receive(new(Id(),f.Key,2,600,3,Day));
        await f.Run("UPDATE erp_account SET active=false WHERE branch_id=@b AND account_id=@id",("id",f.Cogs));
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'unused-unknown',false,'unclassified')",("id",Id()));
        await using var other=await Fixture.Create();
        await other.Post(new(Id(),Id(),TenderPosting.Cash,999999,Day));
        var report=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day,t),"journal_read");
        var summary=Assert.IsType<PeriodOperatingSummary>(report.OperatingSummary);
        Assert.Equal(8000m,summary.ClassifiedIncomeCentavos);
        Assert.Equal(200m,summary.ClassifiedExpenseCentavos);
        Assert.Equal(7800m,summary.OperatingResultCentavos);
        Assert.Equal("classified_posted_movements",summary.Status);
        Assert.Equal("posted_journal_business_dates",summary.Basis);
        Assert.Equal("not_assessed",summary.CostCoverageStatus);
        Assert.Equal(0,summary.UnclassifiedMovementAccountCount);
        var cost=Assert.Single(report.Accounts,x=>x.AccountId==f.Cogs);
        Assert.False(cost.Active);Assert.Equal(-200m,cost.OperatingContributionCentavos);
        var inventory=Assert.Single(report.Accounts,x=>x.AccountId==f.Inventory);
        Assert.Equal("balance_sheet",inventory.ReportingGroup);Assert.Equal(0m,inventory.OperatingContributionCentavos);
        Assert.Equal(1000m,inventory.OpeningDebit);Assert.Equal(600m,inventory.MovementDebit);
        Assert.Equal(8000m,Assert.Single(report.Accounts,x=>x.AccountId==f.TenderControl).OperatingContributionCentavos);
        var yesterday=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day.AddDays(-1),Day.AddDays(-1),t),"journal_read");
        Assert.Equal(2000m,yesterday.OperatingSummary!.OperatingResultCentavos);
        var full=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day.AddDays(-1),Day,t),"journal_read");
        Assert.Equal(9800m,full.OperatingSummary!.OperatingResultCentavos);
        Assert.Equal(report.MovementDebit,report.MovementCredit);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day,t),"stock_read"));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day.AddDays(-1),t),"journal_read"));
    }

    [Fact]
    public async Task Period_operating_report_exposes_unknown_gross_activity_even_when_net_is_zero()
    {
        await using var f=await Fixture.Create();
        await f.Run("UPDATE erp_account SET classification='asset' WHERE branch_id=@b");
        // A code or posting type is not authority to reinterpret an unknown class as revenue.
        await f.Run("UPDATE erp_account SET code='sales-income',classification='synthetic' WHERE branch_id=@b AND account_id=@id",("id",f.TenderControl));
        var sale=Id();var tender=await f.Post(new(Id(),sale,TenderPosting.Cash,123,Day));
        await f.Reverse(new(Id(),tender.JournalId!.Value,sale,123,Id(),f.Manager,"Reverse same day",Day));
        var report=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day,t),"journal_read");
        var summary=Assert.IsType<PeriodOperatingSummary>(report.OperatingSummary);
        Assert.Equal("classification_incomplete",summary.Status);Assert.Null(summary.OperatingResultCentavos);
        Assert.Equal(0m,summary.ClassifiedIncomeCentavos);Assert.Equal(0m,summary.ClassifiedExpenseCentavos);
        Assert.Equal(1,summary.UnclassifiedMovementAccountCount);
        Assert.Equal(123m,summary.UnclassifiedMovementDebitCentavos);Assert.Equal(123m,summary.UnclassifiedMovementCreditCentavos);
        Assert.Null(Assert.Single(report.Accounts,x=>x.AccountId==f.TenderControl).OperatingContributionCentavos);
        var empty=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day.AddDays(1),Day.AddDays(1),t),"journal_read");
        Assert.Equal("no_posted_movements",empty.OperatingSummary!.Status);
        Assert.Equal(0m,empty.OperatingSummary.OperatingResultCentavos);
        Assert.Equal(0,empty.OperatingSummary.UnclassifiedMovementAccountCount);
        Assert.Equal(123m,report.MovementDebit/2);
    }
}
#endif
