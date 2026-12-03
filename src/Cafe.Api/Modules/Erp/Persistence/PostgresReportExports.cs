using System.Globalization;
using System.Text;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    public async Task<byte[]> TrialBalanceCsvAsync(PlatformWork w,DateOnly from,DateOnly through,CancellationToken ct)
    {
        var report=await TrialBalanceAsync(w,from,through,ct);
        static string Text(string value)
        {
            // Spreadsheet text must not be executable, even after leading whitespace.
            var trimmed=value.TrimStart();
            if(trimmed.Length>0&&"=+-@".Contains(trimmed[0]))value="'"+value;
            return "\""+value.Replace("\"","\"\"")+"\"";
        }
        static string Number(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);
        var csv=new StringBuilder("\uFEFFfrom,through,account_id,account_code,classification,active,opening_debit_centavos,opening_credit_centavos,movement_debit_centavos,movement_credit_centavos,closing_debit_centavos,closing_credit_centavos,reporting_group,operating_contribution_centavos\r\n");
        foreach(var row in report.Accounts)
            csv.AppendJoin(',',from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),row.AccountId.ToString("D"),Text(row.Code),Text(row.Classification),row.Active?"true":"false",
                Number(row.OpeningDebit),Number(row.OpeningCredit),Number(row.MovementDebit),Number(row.MovementCredit),Number(row.ClosingDebit),Number(row.ClosingCredit),Text(row.ReportingGroup),
                row.OperatingContributionCentavos is decimal contribution?Number(contribution):"").Append("\r\n");
        csv.AppendJoin(',',from.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),through.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),"",Text("TOTAL"),"","",Number(report.OpeningDebit),Number(report.OpeningCredit),Number(report.MovementDebit),Number(report.MovementCredit),Number(report.ClosingDebit),Number(report.ClosingCredit),"",report.OperatingSummary?.OperatingResultCentavos is decimal result?Number(result):"").Append("\r\n");
        return Encoding.UTF8.GetBytes(csv.ToString());
    }
}
