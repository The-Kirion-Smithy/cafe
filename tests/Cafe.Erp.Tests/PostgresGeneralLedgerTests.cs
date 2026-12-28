#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task General_ledger_totals_and_running_balance_include_prior_pages_but_exclude_later_dates()
    {
        await using var f=await Fixture.Create();
        await f.Receive(new(Id(),f.Key,2,200,0,Day.AddDays(-2)));
        var first=Id();await f.Receive(new(first,f.Key,1,123,1,Day.AddDays(-1)));
        var second=Id();await f.Receive(new(second,f.Key,1,77,2,Day));
        await f.Receive(new(Id(),f.Key,1,50,3,Day));
        Task<GeneralLedgerReport> Report(Guid account,DateOnly through,int offset=0)=>f.Tx("erp",(w,t)=>f.Service.GeneralLedgerAsync(w,account,Day.AddDays(-1),through,1,offset,t),"journal_read");
        var page=await Report(f.Inventory,Day,1);
        Assert.Equal(200,page.OpeningBalanceCentavos);Assert.Equal(250,page.PeriodDebitCentavos);Assert.Equal(0,page.PeriodCreditCentavos);Assert.Equal(450,page.ClosingBalanceCentavos);Assert.Equal(3,page.EntryCount);
        var entry=Assert.Single(page.Entries);Assert.Equal(second,entry.SourceId);Assert.Equal(400,entry.RunningBalanceCentavos);Assert.Equal(77,entry.DebitCentavos);Assert.Null(entry.ReversalOf);
        var earlier=await Report(f.Inventory,Day.AddDays(-1));Assert.Equal(1,earlier.EntryCount);Assert.Equal(323,earlier.ClosingBalanceCentavos);Assert.Equal(first,Assert.Single(earlier.Entries).SourceId);
        var credit=await Report(f.ReceiptControl,Day,2);Assert.Equal(-200,credit.OpeningBalanceCentavos);Assert.Equal(250,credit.PeriodCreditCentavos);Assert.Equal(-450,Assert.Single(credit.Entries).RunningBalanceCentavos);
        await f.Run("UPDATE erp_account SET active=false WHERE branch_id=@b AND account_id=@id",("id",f.Inventory));
        Assert.False((await Report(f.Inventory,Day)).Active);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Report(Id(),Day));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.GeneralLedgerAsync(w,f.Inventory,Day,Day,50,0,t),"stock_read"));
    }
}
#endif
