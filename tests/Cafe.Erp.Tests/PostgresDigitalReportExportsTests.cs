#if ERP_PLATFORM
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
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
        Assert.StartsWith("%PDF-1.4\n",text);
        Assert.Contains("%%EOF",text);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,text);

        // Verify startxref byte offset, exact 20-byte xref table entries pointing to "N 0 obj", and exact stream /Length counts!
        var startXrefMatch=Regex.Match(text,@"startxref\n(\d+)\n%%EOF\n$");
        Assert.True(startXrefMatch.Success,"Missing valid startxref trailer");
        var xrefOffset=int.Parse(startXrefMatch.Groups[1].Value,CultureInfo.InvariantCulture);
        Assert.Equal("xref\n",text.Substring(xrefOffset,5));

        var xrefEnd=text.IndexOf("trailer\n",xrefOffset,StringComparison.Ordinal);
        Assert.True(xrefEnd>xrefOffset);
        var xrefLines=text.Substring(xrefOffset,xrefEnd-xrefOffset).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        Assert.True(xrefLines.Length>=6);
        Assert.Equal("0000000000 65535 f ",xrefLines[2]);
        for(var i=3;i<xrefLines.Length;i++)
        {
            var entry=xrefLines[i];
            Assert.Equal(19,entry.Length); // 19 chars + '\n' = exact 20-byte ISO 32000-1 xref entry
            var objNum=i-2;
            var offset=int.Parse(entry[..10],CultureInfo.InvariantCulture);
            var expectedHeader=$"{objNum} 0 obj\n";
            Assert.Equal(expectedHeader,text.Substring(offset,expectedHeader.Length));
        }

        foreach(Match m in Regex.Matches(text,@"<< /Length (\d+) >>\nstream\n"))
        {
            var declaredLen=int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture);
            var contentStart=m.Index+m.Length;
            Assert.Equal("\nendstream",text.Substring(contentStart+declaredLen,10));
        }
        return text;
    }

    [Fact]
    public async Task Digital_exports_generate_real_valid_pdf_and_xlsx_with_formula_neutralization_and_permission_checks()
    {
        await using var f=await Fixture.Create();
        await f.SeedParties();
        // Inject formula-like account code, large PHP 1,250,000.50 balance, and formula-named customer!
        await f.Run("""
            UPDATE erp_account SET classification='asset' WHERE branch_id=@b AND account_id IN (@inventory,@cash,@receivable);
            UPDATE erp_account SET classification='liability' WHERE branch_id=@b AND account_id=@control;
            UPDATE erp_account SET classification='income', code='=SUM(A1:A9)' WHERE branch_id=@b AND account_id=@income;
            UPDATE erp_party SET name='+cmd|''/C calc''!A0' WHERE branch_id=@b AND party_id=@cust;
            """,("inventory",f.Inventory),("cash",f.Cash),("receivable",f.Receivable),("control",f.ReceiptControl),("income",f.TenderControl),("cust",f.Customer));
        await f.Receive(new(Id(),f.Key,10,1000,0,Day.AddDays(-1)));
        // Post PHP 1,250,000.50 (125,000,050 centavos) to prove Trial Balance PDF NEVER truncates large financial amounts!
        await f.Post(new(Id(),Id(),TenderPosting.Cash,125_000_050L,Day));

        // Originate a real open AR document for the formula-named customer so Aging and Party Statement both have genuine persisted rows.
        await MapFinance(f,"ar_invoice",f.Receivable,f.TenderControl);
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,50000,1,'Synthetic credit rule',@manager,now())",("manager",f.Manager));
        var arDocId=Id();
        var arCmd=new OriginateReceivable(Id(),arDocId,f.Customer,"AR-EXP-01",15000,1,Id(),"Approved receivable",Day);
        await f.Tx("erp",(w,t)=>f.Service.RequestReceivableAsync(w,new(Id(),arCmd),t),"ar_originate");
        await f.Tx("erp",(w,t)=>f.Service.ApproveReceivableAsync(w,new(Id(),f.Actor,arCmd),t),"approve_finance",f.ManagerSession);
        await f.Tx("erp",(w,t)=>f.Service.OriginateReceivableAsync(w,arCmd,t),"ar_originate");

        // 1. Trial Balance PDF & XLSX (verify NO truncation of 1,250,000.50 & non-fiscal banner in XLSX!)
        var tbPdf=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        var tbPdfText=AssertValidPdf(tbPdf);
        Assert.Contains("Trial Balance",tbPdfText);
        Assert.Contains("Currency: PHP",tbPdfText);
        Assert.Contains("1,250,000.50",tbPdfText); // Full large balance untruncated!
        Assert.Contains("1,250,150.50",tbPdfText); // Combined income credit untruncated!

        var tbXlsx=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"journal_read");
        var tbVals=SheetValues(ReadXlsxXml(tbXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,tbVals);
        Assert.Contains("'=SUM(A1:A9)",tbVals);
        Assert.Contains("1250000.50",tbVals);

        // 2. Financial Position PDF & XLSX (verify Accumulated Result in header!)
        var fpPdf=await f.Tx("erp",(w,t)=>f.Service.FinancialPositionDigitalExportAsync(w,Day,"pdf",t),"journal_read");
        var fpPdfText=AssertValidPdf(fpPdf);
        Assert.Contains("Financial Position",fpPdfText);
        Assert.Contains("Accumulated Result PHP 1,250,150.50",fpPdfText);
        var fpXlsx=await f.Tx("erp",(w,t)=>f.Service.FinancialPositionDigitalExportAsync(w,Day,"xlsx",t),"journal_read");
        var fpVals=SheetValues(ReadXlsxXml(fpXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,fpVals);
        Assert.Contains("'=SUM(A1:A9)",fpVals);

        // 3. Income Statement PDF & XLSX
        var isPdf=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        Assert.Contains("Income Statement",AssertValidPdf(isPdf));
        var isXlsx=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"journal_read");
        var isVals=SheetValues(ReadXlsxXml(isXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,isVals);
        Assert.Contains("NET_OPERATING_RESULT",isVals);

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
        Assert.Contains("Historical Profitability",AssertValidPdf(hpPdf));
        var hpXlsx=await f.Tx("erp",(w,t)=>f.Service.HistoricalProfitabilityDigitalExportAsync(w,Day.AddDays(-1),Day,"xlsx",t),"stock_read");
        var hpVals=SheetValues(ReadXlsxXml(hpXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,hpVals);
        Assert.Contains("Total Orders",hpVals);

        // 6. Aging & Party Statement PDF & XLSX (standalone formula-neutralized customer cell + non-fiscal banner)
        var arPdf=await f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AR",Day,"pdf",t),"finance_read");
        var arPdfText=AssertValidPdf(arPdf);
        Assert.Contains("AR Aging Report",arPdfText);
        Assert.Contains("150.00",arPdfText);
        var arXlsx=await f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AR",Day,"xlsx",t),"finance_read");
        var arVals=SheetValues(ReadXlsxXml(arXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,arVals);
        Assert.Contains("'+cmd|'/C calc'!A0",arVals);
        Assert.Contains("150.00",arVals);

        var stPdf=await f.Tx("erp",(w,t)=>f.Service.PartyStatementDigitalExportAsync(w,f.Customer,"AR",Day.AddDays(-1),Day,"pdf",t),"finance_read");
        var stPdfText=AssertValidPdf(stPdf);
        Assert.Contains("AR Statement of Account",stPdfText);
        Assert.Contains("150.00",stPdfText);
        var stXlsx=await f.Tx("erp",(w,t)=>f.Service.PartyStatementDigitalExportAsync(w,f.Customer,"AR",Day.AddDays(-1),Day,"xlsx",t),"finance_read");
        var stVals=SheetValues(ReadXlsxXml(stXlsx)["xl/worksheets/sheet1.xml"]);
        Assert.Contains(DigitalReportRenderer.NonFiscalBanner,stVals);
        Assert.Contains("origin",stVals);
        Assert.Contains("150.00",stVals);

        // 7. Null/unknown preservation when an account is unclassified: equation difference & net operating result MUST remain omitted in XLSX (never 0.00)!
        await f.Run("UPDATE erp_account SET classification='unclassified' WHERE branch_id=@b AND account_id=@income",("income",f.TenderControl));
        var incFpXlsx=await f.Tx("erp",(w,t)=>f.Service.FinancialPositionDigitalExportAsync(w,Day,"xlsx",t),"journal_read");
        var incFpSheet=ReadXlsxXml(incFpXlsx)["xl/worksheets/sheet1.xml"];
        var totalRow=incFpSheet.Descendants().First(e=>e.Name.LocalName=="row"&&e.Descendants().Any(v=>v.Value=="TOTAL"));
        // Column G (7th column = Signed Balance / Equation Difference) MUST NOT exist on TOTAL row when null!
        Assert.DoesNotContain(totalRow.Elements(),c=>c.Attribute("r")?.Value.StartsWith("G",StringComparison.Ordinal)==true);
        var incIsPdf=await f.Tx("erp",(w,t)=>f.Service.IncomeStatementDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        Assert.Contains("classification_incomplete",AssertValidPdf(incIsPdf));

        // 8. Direct sanitization & escaping edge cases (leading whitespace + =, leading \t, leading \r, XML 1.0 illegal chars, PDF parens/backslash/non-ASCII)
        Assert.Equal("'  =1+1",DigitalReportRenderer.SanitizeSpreadsheetText("  =1+1"));
        Assert.Equal("'\tHYPERLINK(\"x\")",DigitalReportRenderer.SanitizeSpreadsheetText("\tHYPERLINK(\"x\")"));
        Assert.Equal("'\r+2+2",DigitalReportRenderer.SanitizeSpreadsheetText("\r+2+2"));
        Assert.Equal("clean",DigitalReportRenderer.SanitizeSpreadsheetText("cl\u0000\uFFFE\uD800ean"));
        var edgePdf=DigitalReportRenderer.RenderPdf("Edge (Test) \\ Report",["Branch: Makati — ₱100 (HQ)\\Main"],["Label","Amount"],[[new("Item (A\\B)"),new(123456789L,true)]],"No tax filing.");
        var edgePdfText=AssertValidPdf(edgePdf);
        Assert.Contains(@"Edge \(Test\) \\ Report",edgePdfText);
        Assert.Contains("1,234,567.89",edgePdfText);

        // 9. Multi-page PDF pagination sanity check (seed 55 accounts so Trial Balance spans 2+ PDF pages with exact xref offsets)
        for(var i=0;i<55;i++)
            await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'expense')",("id",Id()),("code",$"9{i:D3}-PAGETEST"));
        var multiPdf=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day.AddDays(-1),Day,"pdf",t),"journal_read");
        var multiText=AssertValidPdf(multiPdf);
        Assert.Contains("Page 2 of ",multiText);

        // 10. Negative checks: invalid format, invalid aging kind, and missing permissions denied!
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day,Day,"doc",t),"journal_read"));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"OTHER",Day,"pdf",t),"finance_read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceDigitalExportAsync(w,Day,Day,"pdf",t),"stock_read"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.AgingDigitalExportAsync(w,"AP",Day,"xlsx",t),"journal_read"));
    }
}
#endif
