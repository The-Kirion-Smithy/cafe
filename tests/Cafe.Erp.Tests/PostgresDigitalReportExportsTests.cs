#if ERP_PLATFORM
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    private static Dictionary<string,XDocument> ReadXlsxXml(byte[] xlsx)
    {
        using var ms=new MemoryStream(xlsx);
        using var zip=new ZipArchive(ms,ZipArchiveMode.Read);
        var entries=new Dictionary<string,XDocument>(StringComparer.Ordinal);
        foreach(var e in zip.Entries)
        {
            using var r=new StreamReader(e.Open(),Encoding.UTF8);
            entries[e.FullName]=XDocument.Parse(r.ReadToEnd());
        }
        return entries;
    }

    private static IReadOnlyList<string> SheetValues(XDocument sheet)=>
        sheet.Descendants().Where(e=>e.Name.LocalName is "t" or "v").Select(e=>e.Value).ToList();

    private static string AssertValidPdf(byte[] pdf)
    {
        Assert.True(pdf.Length>200);
        var text=Encoding.ASCII.GetString(pdf);
        Assert.StartsWith("%PDF-1.4",text);
        Assert.Contains("%%EOF",text);
        Assert.Contains("INTERNAL NON-FISCAL REPORT",text);
        return text;
    }

    [Fact]
    public async Task Digital_exports_generate_real_valid_pdf_and_xlsx_with_formula_neutralization_and_permission_checks()
    {
        await using var f=await Fixture.Create();
        await f.SeedParties();
        // Inject formula-like account code and party name to verify spreadsheet formula neutralization!
        await f.Run("""
            UPDATE erp_account SET classification='asset' WHERE branch_id=@b AND account_id IN (@inventory,@cash,@receivable);
            UPDATE erp_account SET classification='liability' WHERE branch_id=@b AND account_id=@control;
            UPDATE erp_account SET classification='income', code='=SUM(A1:A9)' WHERE branch_id=@b AND account_id=@income;
            UPDATE erp_party SET name='+cmd|''/C calc''!A0' WHERE branch_id=@b AND party_id=@cust;
            """,("inventory",f.Inventory),("cash",f.Cash),("receivable",f.Receivable),("control",f.ReceiptControl),("income",f.TenderControl),("cust",f.Customer));
        await f.Receive(new(Id(),f.Key,10,1000,0,Day.AddDays(-1)));
        await f.Post(new(Id(),Id(),TenderPosting.Cash,25000,Day));

        // Originate a real open AR document for the formula-named customer so Aging and Party Statement both have genuine persisted rows.
        await MapFinance(f,"ar_invoice",f.Receivable,f.TenderControl);
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,50000,1,'Synthetic credit rule',@manager,now())",("manager",f.Manager));
        var arDocId=Id();
        var arCmd=new OriginateReceivable(Id(),arDocId,f.Customer,"AR-EXP-01",15000,1,Id(),"Approved receivable",Day);
        await f.Tx("erp",(w,t)=>f.Service.RequestReceivableAsync(w,new(Id(),arCmd),t),"ar_originate");
        await f.Tx("erp",(w,t)=>f.Service.ApproveReceivableAsync(w,new(Id(),f.Actor,arCmd),t),"approve_finance",f.ManagerSession);
        await f.Tx("erp",(w,t)=>f.Service.OriginateReceivableAsync(w,arCmd,t),"ar_originate");

        // 1. Trial Balance PDF & XLSX
        var tbPdf=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        var tbPdfText=AssertValidPdf(tbPdf);
        Assert.Contains("Trial Balance",tbPdfText);
        Assert.Contains("PHP 250.00",tbPdfText);

        var tbXlsx=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"journal_read");
        var tbEntries=ReadXlsxXml(tbXlsx);
        var tbVals=SheetValues(tbEntries["xl/worksheets/sheet1.xml"]);
        Assert.Contains("'=SUM(A1:A9)",tbVals);
        Assert.Contains("250.00",tbVals);

        // 2. Financial Position PDF & XLSX
        var fpPdf=await f.Tx("erp",(w,t)=>f.Service.FinancialPositionDigitalExportAsync(w,Day,"pdf",t),"journal_read");
        Assert.Contains("Financial Position",AssertValidPdf(fpPdf));
        var fpXlsx=await f.Tx("erp",(w,t)=>f.Service.FinancialPositionDigitalExportAsync(w,Day,"xlsx",t),"journal_read");
        Assert.Contains("'=SUM(A1:A9)",SheetValues(ReadXlsxXml(fpXlsx)["xl/worksheets/sheet1.xml"]));

        // 3. Income Statement PDF & XLSX
        var isPdf=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        Assert.Contains("Income Statement",AssertValidPdf(isPdf));
        var isXlsx=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"journal_read");
        Assert.Contains("NET_OPERATING_RESULT",SheetValues(ReadXlsxXml(isXlsx)["xl/worksheets/sheet1.xml"]));

        // 4. General Ledger PDF & XLSX
        var glPdf=await f.Tx("erp",(w,t)=>f.Service.GeneralLedgerDigitalExportAsync(w,f.Cash,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        Assert.Contains("General Ledger",AssertValidPdf(glPdf));
        var glXlsx=await f.Tx("erp",(w,t)=>f.Service.GeneralLedgerDigitalExportAsync(w,f.Cash,Day.AddDays(-1),Day,"xlsx",t),"journal_read");
        var glVals=SheetValues(ReadXlsxXml(glXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains("OPENING_BALANCE",glVals);
        Assert.Contains("CLOSING_BALANCE",glVals);

        // 5. Historical Profitability PDF & XLSX: denied without sales:report.read, allowed once granted!
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"stock_read"));
        await f.Run("""INSERT INTO branch_features("BranchId","Feature","Enabled") VALUES(@b,'sales',true) ON CONFLICT DO NOTHING; INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g,@a,@b,'sales','report.read') ON CONFLICT DO NOTHING""",("g",Id()),("a",f.Actor));
        var hpPdf=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"stock_read");
        Assert.Contains("Historical Order Profitability",AssertValidPdf(hpPdf));
        var hpXlsx=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"stock_read");
        Assert.Contains("Total Orders",SheetValues(ReadXlsxXml(hpXlsx)["xl/worksheets/sheet1.xml"]));

        // 6. Aging & Party Statement PDF & XLSX (with standalone formula-neutralized customer cell in Aging and real AR row in Statement!)
        var arPdf=await f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AR",Day,"pdf",t),"finance_read");
        var arPdfText=AssertValidPdf(arPdf);
        Assert.Contains("AR Aging Report",arPdfText);
        Assert.Contains("PHP 150.00",arPdfText);
        var arXlsx=await f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AR",Day,"xlsx",t),"finance_read");
        var arVals=SheetValues(ReadXlsxXml(arXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains("'+cmd|'/C calc'!A0",arVals); // Standalone Party cell neutralized!
        Assert.Contains("150.00",arVals);

        var stPdf=await f.Tx("erp",(w,t)=>f.Service.PartyStatementDigitalExportAsync(w,f.Customer,"AR",Day.AddDays(-1),Day,"pdf",t),"finance_read");
        var stPdfText=AssertValidPdf(stPdf);
        Assert.Contains("AR Statement of Account",stPdfText);
        Assert.Contains("PHP 150.00",stPdfText);
        var stXlsx=await f.Tx("erp",(w,t)=>f.Service.PartyStatementDigitalExportAsync(w,f.Customer,"AR",Day.AddDays(-1),Day,"xlsx",t),"finance_read");
        var stVals=SheetValues(ReadXlsxXml(stXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains("origin",stVals);
        Assert.Contains("150.00",stVals);

        // 7. Multi-page PDF pagination sanity check (seed 55 accounts so Trial Balance spans 2+ PDF pages)
        for(var i=0;i<55;i++)
            await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'expense')",("id",Id()),("code",$"9{i:D3}-PAGETEST"));
        var multiPdf=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        var multiText=AssertValidPdf(multiPdf);
        Assert.Contains("Page 2 of ",multiText);

        // 8. Negative checks: invalid format, invalid aging kind, and missing permissions denied!
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day,Day,"doc",t),"journal_read"));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"OTHER",Day,"pdf",t),"finance_read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day,Day,"pdf",t),"stock_read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AP",Day,"xlsx",t),"journal_read"));
    }
}
#endif
