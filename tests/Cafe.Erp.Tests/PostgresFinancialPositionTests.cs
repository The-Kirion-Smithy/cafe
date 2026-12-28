#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Posted_position_reconciles_classified_accounts_and_preserves_unknown_classification()
    {
        await using var f=await Fixture.Create();
        await f.Run("UPDATE erp_account SET classification='asset' WHERE branch_id=@b AND account_id IN (@inventory,@cash); UPDATE erp_account SET classification='liability' WHERE branch_id=@b AND account_id=@control; UPDATE erp_account SET classification='income' WHERE branch_id=@b AND account_id=@income",("inventory",f.Inventory),("cash",f.Cash),("control",f.ReceiptControl),("income",f.TenderControl));
        await f.Receive(new(Id(),f.Key,10,1000,0,Day.AddDays(-1)));
        await f.Post(new(Id(),Id(),TenderPosting.Cash,250,Day));
        Task<FinancialPositionReport> Read(DateOnly day)=>f.Tx("erp",(w,t)=>f.Service.FinancialPositionAsync(w,day,t),"journal_read");
        var empty=await Read(Day.AddDays(-2));Assert.Equal("no_posted_balances",empty.Status);Assert.Equal(0,empty.AccountingEquationDifferenceCentavos);
        await Assert.ThrowsAsync<ArgumentException>(()=>Read(DateOnly.MinValue));
        await Assert.ThrowsAsync<ArgumentException>(()=>Read(DateOnly.MaxValue));
        var earlier=await Read(Day.AddDays(-1));Assert.Equal(1000,earlier.ClassifiedAssetCentavos);Assert.Equal(0,earlier.ClassifiedAccumulatedResultCentavos);
        var report=await Read(Day);Assert.Equal(1250,report.ClassifiedAssetCentavos);Assert.Equal(1000,report.ClassifiedLiabilityCentavos);Assert.Equal(0,report.ClassifiedEquityCentavos);Assert.Equal(250,report.ClassifiedAccumulatedResultCentavos);Assert.Equal(0,report.AccountingEquationDifferenceCentavos);Assert.Equal(report.PostedDebitCentavos,report.PostedCreditCentavos);
        Assert.Equal("classified_posted_balances",report.Status);
        await f.Run("UPDATE erp_account SET classification='unknown',active=false WHERE branch_id=@b AND account_id=@id",("id",f.ReceiptControl));
        var incomplete=await Read(Day);Assert.Equal("classification_incomplete",incomplete.Status);Assert.Equal(1,incomplete.UnclassifiedBalanceAccountCount);Assert.Null(incomplete.AccountingEquationDifferenceCentavos);Assert.False(incomplete.Accounts.Single(x=>x.AccountId==f.ReceiptControl).Active);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.FinancialPositionAsync(w,Day,t),"stock_read"));
    }
}
#endif
