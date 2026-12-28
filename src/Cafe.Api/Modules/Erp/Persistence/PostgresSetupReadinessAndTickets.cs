using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record SaveSetupDraft(Guid SourceId,string DraftKey,string StepName,string PayloadJson,long? ExpectedVersion);
public sealed record SetupDraftRow(string DraftKey,string StepName,string PayloadJson,long Version,Guid UpdatedBy,DateTimeOffset UpdatedAt);
public sealed record ReadinessCheckItem(string CheckKey,string Label,bool Ready,long ActualCount,string Detail);
public sealed record BranchReadinessReport(bool ConfigurationReady,IReadOnlyList<ReadinessCheckItem> Checks)
{
    public string Limitation=>"Persisted branch configuration readiness only. Does not attest physical thermal printers, BIR/fiscal registration, named-device custody, offline authority or production release.";
}
public sealed record RenderOrderDocument(Guid SourceId,Guid PrintId,Guid SaleId,string DocumentKind,string Reason);
public sealed record RenderedOrderDocument(Guid PrintId,Guid SaleId,string DocumentKind,long SequenceNumber,bool IsReprint,string Sha256,string MediaType,string Base64);
public sealed record OrderPrintLogRow(Guid PrintId,Guid SaleId,string DocumentKind,long SequenceNumber,bool IsReprint,string Reason,string Sha256,Guid ActorId,DateTimeOffset CreatedAt);

public sealed partial class PostgresErpTransactions
{
    private static void SetupAndTicketsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Setup drafts, readiness and order tickets require development/qualification profile");
#endif
    }
    private static string NormalizeDraftKey(string key)
    {
        if(string.IsNullOrWhiteSpace(key))throw new ArgumentException("Draft key required");
        var v=key.Trim().ToLowerInvariant();
        if(!Regex.IsMatch(v,"\\A[a-z0-9._-]{1,64}\\z",RegexOptions.CultureInvariant))
            throw new ArgumentException("Draft key requires 1-64 lowercase ASCII letters, digits or . _ -");
        return v;
    }

    public Task<ErpResult> SaveSetupDraftAsync(PlatformWork w,SaveSetupDraft c,CancellationToken ct)
    {
        SetupAndTicketsEnabled();Scope(w,"stock_setup");
        var key=NormalizeDraftKey(c.DraftKey);var step=Label(c.StepName);
        if(step.Length>80)throw new ArgumentException("Step name too long");
        if(string.IsNullOrWhiteSpace(c.PayloadJson)||c.PayloadJson.Length>16384)throw new ArgumentException("Draft payload must be a JSON object <= 16KB");
        string normalizedJson;
        try
        {
            using var doc=JsonDocument.Parse(c.PayloadJson);
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new ArgumentException("Draft payload must be a JSON object");
            normalizedJson=doc.RootElement.GetRawText();
        }
        catch(JsonException){throw new ArgumentException("Draft payload must be valid JSON");}
        c=c with{DraftKey=key,StepName=step,PayloadJson=normalizedJson};
        return Execute(w,"proc_setup_draft_save",c.SourceId,c,async s=>{
            if(c.ExpectedVersion is null)
                await s.Changed("INSERT INTO erp_setup_draft(branch_id,draft_key,step_name,payload_json,version,updated_by) VALUES(@branch,@key,@step,CAST(@payload AS jsonb),0,@actor)",
                    ("key",c.DraftKey),("step",c.StepName),("payload",c.PayloadJson),("actor",s.Actor));
            else
                await s.Changed("UPDATE erp_setup_draft SET step_name=@step,payload_json=CAST(@payload AS jsonb),version=version+1,updated_by=@actor,updated_at=clock_timestamp() WHERE branch_id=@branch AND draft_key=@key AND version=@v",
                    ("step",c.StepName),("payload",c.PayloadJson),("actor",s.Actor),("key",c.DraftKey),("v",c.ExpectedVersion.Value));
            return Document();
        },ct);
    }

    public Task<List<SetupDraftRow>> SetupDraftsAsync(PlatformWork w,CancellationToken ct)
    {
        SetupAndTicketsEnabled();Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT draft_key,step_name,payload_json::text,version,updated_by,updated_at FROM erp_setup_draft WHERE branch_id=@branch ORDER BY updated_at DESC,draft_key",
            r=>new SetupDraftRow(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetGuid(4),new DateTimeOffset(r.GetDateTime(5),TimeSpan.Zero)));
    }

    public async Task<BranchReadinessReport> BranchReadinessAsync(PlatformWork w,CancellationToken ct)
    {
        SetupAndTicketsEnabled();Scope(w,"stock_read");var s=new Sql(w,ct);
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var counts=await s.One("""
            SELECT
              (SELECT count(*) FROM erp_location WHERE branch_id=@branch AND active),
              (SELECT count(*) FROM erp_item WHERE branch_id=@branch AND active),
              (SELECT count(*) FROM sales_catalog WHERE branch_id=@branch AND enabled),
              (SELECT count(*) FROM erp_account WHERE branch_id=@branch AND active),
              (SELECT count(*) FROM erp_posting_map WHERE branch_id=@branch AND policy_approved AND posting_type IN ('inventory_receipt','cost_of_goods','tender_cash')),
              (SELECT count(*) FROM erp_period WHERE branch_id=@branch AND NOT locked AND @day BETWEEN start_date AND end_date),
              (SELECT count(*) FROM sales_register WHERE branch_id=@branch AND enabled),
              (SELECT count(*) FROM sales_booking_resource WHERE branch_id=@branch AND enabled),
              (SELECT count(*) FROM platform_employee WHERE branch_id=@branch AND active)
            """,r=>(Locations:r.GetInt64(0),Items:r.GetInt64(1),Catalog:r.GetInt64(2),Accounts:r.GetInt64(3),Maps:r.GetInt64(4),Periods:r.GetInt64(5),Registers:r.GetInt64(6),Resources:r.GetInt64(7),Employees:r.GetInt64(8)),("day",today));
        var checks=new List<ReadinessCheckItem>
        {
            new("locations","Active storage locations",counts.Locations>0,counts.Locations,counts.Locations>0?"Configured":"Create at least one active storage location"),
            new("items","Active inventory items",counts.Items>0,counts.Items,counts.Items>0?"Configured":"Create at least one active ingredient or packaged item"),
            new("catalog","Enabled sellable menu variants",counts.Catalog>0,counts.Catalog,counts.Catalog>0?"Configured":"Enable at least one sellable menu variant"),
            new("accounts","Active chart of accounts",counts.Accounts>=4,counts.Accounts,counts.Accounts>=4?"Configured":"Configure at least 4 active ledger accounts"),
            new("posting_maps","Core approved posting maps (receipt, COGS, cash tender)",counts.Maps>=3,counts.Maps,counts.Maps>=3?"All 3 core maps approved":"Approve inventory_receipt, cost_of_goods and tender_cash mappings"),
            new("open_period","Open accounting period for current Manila date",counts.Periods>0,counts.Periods,counts.Periods>0?"Open period active":"Open an accounting period covering "+today.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)),
            new("registers","Enabled POS registers",counts.Registers>0,counts.Registers,counts.Registers>0?"Configured":"Enable at least one POS register"),
            new("booking_resources","Enabled booking/event resources (optional)",counts.Resources>0,counts.Resources,counts.Resources>0?"Configured":"Optional — configure if accepting bookings/events"),
            new("employees","Active branch employees (optional)",counts.Employees>0,counts.Employees,counts.Employees>0?"Configured":"Optional — configure named employee records")
        };
        var requiredReady=checks.Take(7).All(x=>x.Ready);
        return new(requiredReady,checks);
    }

    public async Task<RenderedOrderDocument> RenderOrderDocumentAsync(PlatformWork w,RenderOrderDocument c,CancellationToken ct)
    {
        SetupAndTicketsEnabled();Required(c.SourceId);Required(c.PrintId);Required(c.SaleId);
        if(c.DocumentKind is not ("CustomerReceipt" or "KitchenTicket"))throw new ArgumentException("CustomerReceipt or KitchenTicket required");
        var requiredAction=c.DocumentKind=="CustomerReceipt"?"orders.read":"kitchen.read";
        if(await new Sql(w,ct).Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"sales",requiredAction,ct) is null &&
           !(c.DocumentKind=="KitchenTicket"&&await new Sql(w,ct).Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"sales","orders.read",ct) is not null))
            throw new UnauthorizedAccessException("Authorized Sales order/kitchen read permission required");
        c=c with{Reason=Label(c.Reason)};
        return await ExecuteResult(w,"order_doc_render",c.SourceId,c,async s=>{
            var order=await s.One("SELECT state,version,bill_snapshot::text,confirmed_at FROM sales_order WHERE branch_id=@branch AND sale_id=@sale FOR UPDATE",
                r=>(State:r.GetString(0),Version:r.GetInt64(1),Bill:r.GetString(2),ConfirmedAt:r.IsDBNull(3)?(DateTimeOffset?)null:new DateTimeOffset(r.GetDateTime(3),TimeSpan.Zero)),("sale",c.SaleId));
            // Branch row lock already acquired by ExecuteResult serializes per-branch monotonic sequence numbering.
            var priorCount=await s.One("SELECT count(*) FROM sales_ticket_print_log WHERE branch_id=@branch AND sale_id=@sale AND document_kind=@kind",
                r=>r.GetInt64(0),("sale",c.SaleId),("kind",c.DocumentKind));
            var nextSeq=await s.One("SELECT COALESCE(max(sequence_number),0)+1 FROM sales_ticket_print_log WHERE branch_id=@branch AND document_kind=@kind",
                r=>r.GetInt64(0),("kind",c.DocumentKind));
            var isReprint=priorCount>0;
            var sb=new StringBuilder();
            sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>").Append(WebUtility.HtmlEncode(c.DocumentKind)).Append("</title><style>@page{size:80mm auto;margin:4mm}body{font:10pt monospace;max-width:72mm}hr{border:0;border-top:1px dashed #000}table{width:100%;border-collapse:collapse}td{padding:2px 0}.r{text-align:right}</style></head><body>");
            if(c.DocumentKind=="CustomerReceipt")
            {
                sb.Append("<h1>INTERNAL NON-FISCAL ACKNOWLEDGMENT</h1><p><strong>NOT AN OFFICIAL RECEIPT OR TAX INVOICE.</strong> No physical printer or fiscal attestation.</p>");
                sb.Append("<p>Copy #").Append(nextSeq).Append(isReprint?" (REPRINT #"+priorCount+")":" (ORIGINAL)").Append("<br>Order: ").Append(c.SaleId.ToString("D")).Append("<br>State: ").Append(WebUtility.HtmlEncode(order.State)).Append("</p><hr><table>");
                using var doc=JsonDocument.Parse(order.Bill);
                if(doc.RootElement.TryGetProperty("lines",out var arr)&&arr.ValueKind==JsonValueKind.Array)
                {
                    foreach(var line in arr.EnumerateArray())
                        sb.Append("<tr><td>").Append(WebUtility.HtmlEncode(line.GetProperty("description").GetString()??"")).Append(" x ").Append(line.GetProperty("quantity").GetInt32()).Append("</td><td class=\"r\">PHP ").Append((line.GetProperty("totalCentavos").GetInt64()/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</td></tr>");
                }
                else
                    sb.Append("<tr><td>").Append(WebUtility.HtmlEncode(doc.RootElement.GetProperty("description").GetString()??"")).Append(" x ").Append(doc.RootElement.GetProperty("quantity").GetInt32()).Append("</td><td class=\"r\">PHP ").Append((doc.RootElement.GetProperty("total").GetInt64()/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</td></tr>");
                var total=doc.RootElement.GetProperty("total").GetInt64();
                var paid=await s.One("SELECT COALESCE(sum(applied_centavos),0) FROM sales_tender WHERE branch_id=@branch AND sale_id=@sale AND state='Confirmed'",r=>r.GetDecimal(0),("sale",c.SaleId));
                sb.Append("</table><hr><p><strong>Total: PHP ").Append((total/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</strong><br>Confirmed Paid: PHP ").Append((paid/100m).ToString("0.00",CultureInfo.InvariantCulture)).Append("</p><p>Reason: ").Append(WebUtility.HtmlEncode(c.Reason)).Append("</p></body></html>");
            }
            else
            {
                // Kitchen tickets omit all monetary/pricing information.
                sb.Append("<h1>KITCHEN PREPARATION TICKET — NON-FISCAL</h1><p>Ticket #").Append(nextSeq).Append(isReprint?" (REPRINT #"+priorCount+")":" (ORIGINAL)").Append("<br>Order: ").Append(c.SaleId.ToString("D")).Append("<br>State: ").Append(WebUtility.HtmlEncode(order.State)).Append("</p><hr><ul>");
                using var doc=JsonDocument.Parse(order.Bill);
                if(doc.RootElement.TryGetProperty("lines",out var arr)&&arr.ValueKind==JsonValueKind.Array)
                {
                    foreach(var line in arr.EnumerateArray())
                    {
                        var st=line.TryGetProperty("kitchenStation",out var ks)&&ks.ValueKind==JsonValueKind.String?ks.GetString()!:"UNASSIGNED";
                        sb.Append("<li>[").Append(WebUtility.HtmlEncode(st)).Append("] ").Append(WebUtility.HtmlEncode(line.GetProperty("description").GetString()??"")).Append(" x ").Append(line.GetProperty("quantity").GetInt32()).Append("</li>");
                    }
                }
                else
                    sb.Append("<li>[UNASSIGNED] ").Append(WebUtility.HtmlEncode(doc.RootElement.GetProperty("description").GetString()??"")).Append(" x ").Append(doc.RootElement.GetProperty("quantity").GetInt32()).Append("</li>");
                sb.Append("</ul><hr><p>Reason: ").Append(WebUtility.HtmlEncode(c.Reason)).Append("</p></body></html>");
            }
            var bytes=Encoding.UTF8.GetBytes(sb.ToString());
            var sha=Convert.ToHexString(SHA256.HashData(bytes));
            await s.Changed("INSERT INTO sales_ticket_print_log(branch_id,print_id,sale_id,document_kind,sequence_number,is_reprint,reason,sha256,source_id,actor) VALUES(@branch,@pid,@sale,@kind,@seq,@rep,@reason,@sha,@source,@actor)",
                ("pid",c.PrintId),("sale",c.SaleId),("kind",c.DocumentKind),("seq",nextSeq),("rep",isReprint),("reason",c.Reason),("sha",sha),("source",c.SourceId),("actor",s.Actor));
            return new RenderedOrderDocument(c.PrintId,c.SaleId,c.DocumentKind,nextSeq,isReprint,sha,"text/html",Convert.ToBase64String(bytes));
        },r=>$"{r.DocumentKind} #{r.SequenceNumber}",ct);
    }

    public async Task<List<OrderPrintLogRow>> OrderPrintHistoryAsync(PlatformWork w,Guid? saleId,int limit,int offset,CancellationToken ct)
    {
        SetupAndTicketsEnabled();
        var ok=w.Scope.Feature=="sales"&&w.Scope.Action is "orders.read" or "kitchen.read";
        if(!ok)throw new UnauthorizedAccessException();
        var args=Page(limit,offset).Append(("sale",(object?)saleId)).ToArray();
        return await new Sql(w,ct).Read("SELECT print_id,sale_id,document_kind,sequence_number,is_reprint,reason,sha256,actor,created_at FROM sales_ticket_print_log WHERE branch_id=@branch AND (CAST(@sale AS uuid) IS NULL OR sale_id=CAST(@sale AS uuid)) ORDER BY created_at DESC,sequence_number DESC LIMIT @limit OFFSET @offset",
            r=>new OrderPrintLogRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetBoolean(4),r.GetString(5),r.GetString(6),r.GetGuid(7),new DateTimeOffset(r.GetDateTime(8),TimeSpan.Zero)),args);
    }
}
