#if ERP_PLATFORM
using System.Text;
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Trial_balance_csv_exports_complete_exact_rows_and_neutralizes_spreadsheet_text()
    {
        await using var f=await Fixture.Create();
        await f.Run("UPDATE erp_account SET code=@code WHERE branch_id=@b AND account_id=@id",("code","  =HYPERLINK(\"bad\")"),("id",f.Inventory));
        await f.Receive(new(Id(),f.Key,1,123,0,Day));
        var csv=Encoding.UTF8.GetString(await f.Tx("erp",(w,t)=>f.Service.TrialBalanceCsvAsync(w,Day,Day,t),"journal_read"));
        Assert.StartsWith("\uFEFFfrom,through,account_id",csv);
        Assert.Contains("\"'  =HYPERLINK(\"\"bad\"\")\"",csv);
        Assert.Equal(9,csv.Split("\r\n",StringSplitOptions.RemoveEmptyEntries).Length); // Complete seven-account chart plus header and totals.
        Assert.Contains(",123,123,123,123,",csv);
        Assert.Contains("\"unclassified\",\r\n",csv); // Unknown contribution remains blank, not zero.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceCsvAsync(w,Day,Day,t),"stock_read"));
    }
}
#endif
