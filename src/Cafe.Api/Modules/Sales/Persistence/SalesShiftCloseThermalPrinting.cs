using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;

public sealed record TenderBreakdownRow(string Channel,long ConfirmedCentavos,long RefundedCentavos,long NetCentavos,int TenderCount);
public sealed record ShiftCloseSummaryDocument(
    Guid SummaryId,Guid BranchId,string BranchName,Guid ShiftId,string ClosingReference,long ClosingSequence,
    Guid CashierId,string CashierName,Guid TerminalId,Guid DrawerId,string RegisterLabel,
    DateOnly OpeningBusinessDate,DateOnly ClosingBusinessDate,bool CrossesMidnight,
    DateTimeOffset OpenedAt,DateTimeOffset ClosedAt,
    long OpeningFloatCentavos,int TransactionCount,int PaidOrderCount,int VoidedPaidOrderCount,int UnpaidVoidOrderCount,
    long GrossSalesCentavos,long DiscountsCentavos,long RefundsCentavos,long NetSalesCentavos,
    IReadOnlyList<TenderBreakdownRow> TenderBreakdown,
    long TotalCashTendersCentavos,long TotalNonCashTendersCentavos,long CashRefundsCentavos,long NonCashRefundsCentavos,
    long CashExpensesCentavos,long CashInCentavos,long CashOutCentavos,long CashDropCentavos,
    long ExpectedClosingCashCentavos,long ActualCountedCashCentavos,long SignedVarianceCentavos,
    string ReconciliationStatus,Guid? ApprovingSupervisorId,string? ApprovingSupervisorName,string CloseReason)
{
    public string Classification=>"INTERNAL NON-FISCAL SHIFT-CLOSE SUMMARY";
    public string Basis=>"exact_closed_shift_server_authoritative_totals";
}

public sealed record ShiftCloseSummaryRow(Guid SummaryId,Guid ShiftId,string ClosingReference,long ClosingSequence,
    Guid CashierId,Guid TerminalId,DateOnly OpeningBusinessDate,DateOnly ClosingBusinessDate,
    DateTimeOffset OpenedAt,DateTimeOffset ClosedAt,string SummarySha256,ShiftCloseSummaryDocument Summary);

public sealed record SavePrinterConfig(Guid SourceId,Guid RevisionId,Guid TerminalId,Guid? ExpectedRevisionId,
    string TransportKind,string? DeviceName,string? DeviceAddress,int PaperWidthMm,int DotWidth,int CharsPerLine,string Encoding,bool AutoPrintShiftClose);
public sealed record PrinterConfigRow(Guid TerminalId,Guid RevisionId,string TransportKind,string? DeviceName,string? DeviceAddress,
    int PaperWidthMm,int DotWidth,int CharsPerLine,string Encoding,bool AutoPrintShiftClose,DateTimeOffset CreatedAt);

public sealed record ThermalPrintJobRow(Guid JobId,Guid TerminalId,string DocumentKind,Guid? ShiftId,Guid? SaleId,Guid? SummaryId,
    bool IsReprint,int CopyNumber,string Status,int AttemptCount,string? LastError,string Reason,Guid RequestedBy,
    Guid? ResolvedBy,string? ResolutionNote,string PayloadSha256,string PayloadJson,DateTimeOffset CreatedAt,DateTimeOffset UpdatedAt);

public sealed record ReportPrintOutcome(Guid SourceId,Guid JobId,string Outcome,string? ErrorDetail);
public sealed record RetryPrintJob(Guid SourceId,Guid JobId,string Reason);
public sealed record ResolveUncertainPrintJob(Guid SourceId,Guid JobId,string Resolution,string Reason);
public sealed record RequestShiftCloseReprint(Guid SourceId,Guid JobId,Guid ShiftId,string Reason);
public sealed record RequestThermalTestPrint(Guid SourceId,Guid JobId,Guid TerminalId,string Reason);
public sealed record RequestCustomerReceiptPrint(Guid SourceId,Guid JobId,Guid SaleId,Guid TerminalId,string Reason);
public sealed record RequestKitchenTicketPrint(Guid SourceId,Guid JobId,Guid SaleId,Guid TerminalId,string? Station,string Reason);

public sealed partial class SalesTransactions
{
    private static void ShiftClosePrintingEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Shift-close thermal summaries and printing require development/qualification profile");
#endif
    }

    private static bool IsSupervisorPrintScope(BranchScope scope)=>
        scope.Feature=="sales"&&scope.Action is "approve-close" or "register.manage";

    private static bool IsCashierPrintWriteScope(BranchScope scope)=>
        scope.Feature=="sales"&&scope.Action=="close";

    private static void RequirePrintWriteScope(BranchScope scope)
    {
        if(!IsSupervisorPrintScope(scope)&&!IsCashierPrintWriteScope(scope))
            throw new UnauthorizedAccessException("Write authority (sales:close, sales:approve-close, or sales:register.manage) required");
    }

    private static async Task CreateShiftCloseSummaryAndPrintJobAsync(PlatformWork w,Sql s,Shift sh,Count count,Guid? manager,Guid closeSourceId,string closeReason,CancellationToken t)
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        await Task.CompletedTask;
#else
        var meta=await s.One("""
            SELECT COALESCE(bp."Name",sh.branch_id::text),sh.opened_at,cl.closed_at,(cl.closed_at AT TIME ZONE 'Asia/Manila')::date,
              COALESCE(u."DisplayName",sh.cashier_id::text),
              COALESCE(NULLIF(trim(reg.label),''),'Drawer '||left(sh.drawer_id::text,8)),
              (SELECT COALESCE(u2."DisplayName",cl.approved_by::text) FROM named_users u2 WHERE u2."Id"=cl.approved_by)
            FROM sales_shift sh
            JOIN sales_close cl ON cl.branch_id=sh.branch_id AND cl.shift_id=sh.shift_id
            LEFT JOIN branch_profiles bp ON bp."BranchId"=sh.branch_id
            LEFT JOIN named_users u ON u."Id"=sh.cashier_id
            LEFT JOIN sales_register reg ON reg.branch_id=sh.branch_id AND reg.drawer_id=sh.drawer_id
            WHERE sh.branch_id=@b AND sh.shift_id=@shift
            """,r=>(BranchName:r.GetString(0),OpenedAt:new DateTimeOffset(r.GetDateTime(1),TimeSpan.Zero),ClosedAt:new DateTimeOffset(r.GetDateTime(2),TimeSpan.Zero),
                ClosingDay:r.GetFieldValue<DateOnly>(3),CashierName:r.GetString(4),RegisterLabel:r.GetString(5),ApproverName:r.IsDBNull(6)?null:r.GetString(6)),("shift",sh.Id));

        // Exact shift scope only: orders belonging to this exact shift_id (supports overnight shifts and isolates concurrent cashiers).
        var orders=await s.One("""
            WITH shift_orders AS (
              SELECT o.sale_id,o.state,(o.bill_snapshot->>'total')::bigint total,
                EXISTS(SELECT 1 FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed') had_payment,
                COALESCE(sop.discount_total_centavos,0)::bigint discount_centavos,
                COALESCE(cpe.authorized_amount_centavos,0)::bigint credit_ar_centavos
              FROM sales_order o
              LEFT JOIN sales_order_pricing sop ON sop.branch_id=o.branch_id AND sop.sale_id=o.sale_id
              LEFT JOIN sales_credit_prep_entitlement cpe ON cpe.branch_id=o.branch_id AND cpe.sale_id=o.sale_id
              WHERE o.branch_id=@b AND o.shift_id=@shift
            )
            SELECT
              count(*) FILTER(WHERE had_payment OR credit_ar_centavos>0)::int,
              count(*) FILTER(WHERE (had_payment OR credit_ar_centavos>0) AND state='Fulfilled')::int,
              count(*) FILTER(WHERE had_payment AND state='Voided')::int,
              count(*) FILTER(WHERE NOT had_payment AND state='Voided')::int,
              COALESCE(sum(total) FILTER(WHERE state='Fulfilled'),0)::bigint,
              COALESCE(sum(discount_centavos) FILTER(WHERE state='Fulfilled'),0)::bigint,
              COALESCE(sum(credit_ar_centavos) FILTER(WHERE state='Fulfilled'),0)::bigint
            FROM shift_orders
            """,r=>(TxCount:r.GetInt32(0),PaidCount:r.GetInt32(1),VoidPaidCount:r.GetInt32(2),UnpaidVoidCount:r.GetInt32(3),FulfilledTotal:r.GetInt64(4),DiscountsTotal:r.GetInt64(5),CreditArTotal:r.GetInt64(6)),("shift",sh.Id));

        var tenders=await s.Read("""
            WITH t AS (
              SELECT COALESCE(NULLIF(trim(st.channel),''),st.kind) ch,st.kind,st.applied_centavos,
                COALESCE((SELECT sum(sr.amount_centavos) FROM sales_reversal sr WHERE sr.branch_id=st.branch_id AND sr.original_tender_id=st.tender_id),0)::bigint refunded
              FROM sales_tender st JOIN sales_order o USING(branch_id,sale_id)
              WHERE st.branch_id=@b AND o.shift_id=@shift AND st.state='Confirmed'
            )
            SELECT ch,sum(applied_centavos)::bigint,sum(refunded)::bigint,count(*)::int,bool_or(kind='Cash')
            FROM t GROUP BY ch ORDER BY ch
            """,r=>(Channel:r.GetString(0),Confirmed:r.GetInt64(1),Refunded:r.GetInt64(2),Count:r.GetInt32(3),IsCash:r.GetBoolean(4)),("shift",sh.Id));

        var breakdown=tenders.Select(x=>new TenderBreakdownRow(x.Channel,x.Confirmed,x.Refunded,checked(x.Confirmed-x.Refunded),x.Count)).ToArray();
        long totalCashTenders=tenders.Where(x=>x.IsCash).Sum(x=>x.Confirmed);
        long totalNonCashTenders=tenders.Where(x=>!x.IsCash).Sum(x=>x.Confirmed);
        long cashRefunds=tenders.Where(x=>x.IsCash).Sum(x=>x.Refunded);
        long nonCashRefunds=tenders.Where(x=>!x.IsCash).Sum(x=>x.Refunded);
        long discounts=orders.DiscountsTotal;
        long grossSales=checked(totalCashTenders+totalNonCashTenders+orders.CreditArTotal+discounts);
        long totalRefunds=checked(cashRefunds+nonCashRefunds);
        long netSales=checked(grossSales-discounts-totalRefunds);

        // Authoritative applied drawer operations (distinct from sales revenue).
        var drawerOps=await s.One("""
            SELECT
              COALESCE(sum(amount_centavos) FILTER(WHERE kind='Expense'),0)::bigint,
              COALESCE(sum(amount_centavos) FILTER(WHERE kind='CashIn'),0)::bigint,
              COALESCE(sum(amount_centavos) FILTER(WHERE kind='CashOut'),0)::bigint,
              COALESCE(sum(amount_centavos) FILTER(WHERE kind='Drop'),0)::bigint
            FROM sales_drawer_operation WHERE branch_id=@b AND shift_id=@shift AND state='Applied'
            """,r=>(Expenses:r.GetInt64(0),CashIn:r.GetInt64(1),CashOut:r.GetInt64(2),Drop:r.GetInt64(3)),("shift",sh.Id));

        // Fail-closed financial invariants: net sales must equal fulfilled orders (zero phantom revenue on reversed partial payments),
        // and cash formula must reconcile exactly with authoritative drawer count.Expected.
        Must(netSales==orders.FulfilledTotal,"Shift close net sales mismatch against fulfilled orders");
        var expectedFormula=checked(sh.Opening+totalCashTenders-cashRefunds+drawerOps.CashIn-drawerOps.CashOut-drawerOps.Drop-drawerOps.Expenses);
        Must(expectedFormula==count.Expected,"Shift close drawer cash reconciliation mismatch");

        var variance=checked(count.Actual-count.Expected);
        var reconStatus=variance==0?"Balanced":variance<0?"ApprovedShortage":"ApprovedOverage";
        var seq=await s.One("SELECT COALESCE(max(closing_sequence),0)+1 FROM sales_shift_close_summary WHERE branch_id=@b",r=>r.GetInt64(0));
        var closingRef=$"SC-{seq:D6}";
        var summaryId=Guid.NewGuid();
        var doc=new ShiftCloseSummaryDocument(
            summaryId,s.Branch,meta.BranchName,sh.Id,closingRef,seq,
            sh.Cashier,meta.CashierName,sh.Terminal,sh.Drawer,meta.RegisterLabel,
            sh.Day,meta.ClosingDay,sh.Day!=meta.ClosingDay,
            meta.OpenedAt,meta.ClosedAt,
            sh.Opening,orders.TxCount,orders.PaidCount,orders.VoidPaidCount,orders.UnpaidVoidCount,
            grossSales,discounts,totalRefunds,netSales,
            breakdown,totalCashTenders,totalNonCashTenders,cashRefunds,nonCashRefunds,
            drawerOps.Expenses,drawerOps.CashIn,drawerOps.CashOut,drawerOps.Drop,
            count.Expected,count.Actual,variance,
            reconStatus,manager,manager.HasValue?meta.ApproverName??manager.Value.ToString("D"):null,closeReason);
        var summaryJson=JsonSerializer.Serialize(doc,Json);
        var sha=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(summaryJson)));

        await s.Change("""
            INSERT INTO sales_shift_close_summary(branch_id,summary_id,shift_id,closing_reference,closing_sequence,cashier_id,terminal_id,drawer_id,
              opening_business_date,closing_business_date,opened_at,closed_at,summary_json,summary_sha256,source_id)
            VALUES(@b,@sid,@shift,@ref,@seq,@cashier,@term,@drawer,@openDay,@closeDay,@opened,@closed,@json,@sha,@source)
            """,("sid",summaryId),("shift",sh.Id),("ref",closingRef),("seq",seq),("cashier",sh.Cashier),("term",sh.Terminal),("drawer",sh.Drawer),
            ("openDay",sh.Day),("closeDay",meta.ClosingDay),("opened",meta.OpenedAt.UtcDateTime),("closed",meta.ClosedAt.UtcDateTime),
            ("json",summaryJson),("sha",sha),("source",closeSourceId));

        // Automatically enqueue ONE original thermal print job in the same committed transaction (replay-safe via unique index).
        var jobId=Guid.NewGuid();
        await s.Change("""
            INSERT INTO sales_thermal_print_job(branch_id,job_id,terminal_id,document_kind,shift_id,summary_id,is_reprint,copy_number,
              payload_json,payload_sha256,status,attempt_count,reason,requested_by,source_id)
            VALUES(@b,@job,@term,'ShiftClose',@shift,@sid,false,0,@json,@sha,'Pending',0,'Automatic original shift-close receipt',@actor,@source)
            """,("job",jobId),("term",sh.Terminal),("shift",sh.Id),("sid",summaryId),("json",summaryJson),("sha",sha),("actor",s.Actor),("source",closeSourceId));
        await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,'Enqueued','Automatic shift-close original queued',@actor)",
            ("ev",Guid.NewGuid()),("job",jobId),("actor",s.Actor));
        await w.AppendEventAsync("sales.shift-close-print-queued",JsonSerializer.Serialize(new{shiftId=sh.Id,summaryId,jobId,closingReference=closingRef},Json),t);
#endif
    }

    public Task<List<ShiftCloseSummaryRow>> ShiftCloseSummariesAsync(PlatformWork w,Guid? shiftId,int limit,int offset,CancellationToken ct)
    {
        ShiftClosePrintingEnabled();
        var isManager=w.Scope.Feature=="sales"&&w.Scope.Action=="report.read";
        var isCashier=w.Scope.Feature=="sales"&&w.Scope.Action=="shift.read";
        if(!isManager&&!isCashier)throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        // Cashiers only see their own closed shifts; expected cash is never exposed before close because rows only exist for closed shifts.
        return new Sql(w,ct).Read("""
            SELECT summary_id,shift_id,closing_reference,closing_sequence,cashier_id,terminal_id,opening_business_date,closing_business_date,
              opened_at,closed_at,summary_sha256,summary_json
            FROM sales_shift_close_summary
            WHERE branch_id=@b AND (CAST(@shift AS uuid) IS NULL OR shift_id=CAST(@shift AS uuid))
              AND (@all OR cashier_id=@actor)
            ORDER BY closed_at DESC,closing_sequence DESC LIMIT @limit OFFSET @offset
            """,r=>new ShiftCloseSummaryRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetGuid(4),r.GetGuid(5),
                r.GetFieldValue<DateOnly>(6),r.GetFieldValue<DateOnly>(7),new DateTimeOffset(r.GetDateTime(8),TimeSpan.Zero),
                new DateTimeOffset(r.GetDateTime(9),TimeSpan.Zero),r.GetString(10),
                JsonSerializer.Deserialize<ShiftCloseSummaryDocument>(r.GetString(11),Json)??throw new InvalidOperationException("Corrupt summary")),
            ("shift",shiftId),("all",isManager),("actor",w.Scope.ActorId),("limit",limit),("offset",offset));
    }

    public Task<MutationOutcome> SavePrinterConfigAsync(BranchScope scope,SalesRequest r,SavePrinterConfig c,CancellationToken ct=default)
    {
        ShiftClosePrintingEnabled();if(scope.Feature!="sales"||scope.Action!="register.manage")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("printer-config",r.Key,Id(r.SourceId),Id(c.TerminalId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==Id(c.RevisionId),"Source-bound printer config revision required");
            Must(c.AutoPrintShiftClose,"Automatic shift-close thermal summary printing is mandatory and cannot be disabled");
            if(c.TransportKind is not ("BluetoothClassic" or "BluetoothLe" or "WindowsQueue" or "None"))throw new ArgumentException("Supported transport kind required");
            if(c.PaperWidthMm is not (58 or 80))throw new ArgumentException("80mm or 58mm thermal paper required");
            if(c.DotWidth is <320 or >640||c.CharsPerLine is <24 or >64)throw new ArgumentException("Valid printable dot width and characters per line required");
            if(c.Encoding is not ("CP437" or "CP858" or "UTF8"))throw new ArgumentException("Supported encoding required");
            var devName=string.IsNullOrWhiteSpace(c.DeviceName)?null:Bounded(c.DeviceName,120);
            var devAddr=string.IsNullOrWhiteSpace(c.DeviceAddress)?null:Bounded(c.DeviceAddress,160);
            if(c.TransportKind!="None"&&(devName is null||devAddr is null))throw new ArgumentException("Paired device name and address/queue required");
            var s=new Sql(w,t);
            // Terminal must belong to an actual registered terminal in this branch.
            await s.One("SELECT terminal_id FROM sales_register WHERE branch_id=@b AND terminal_id=@term FOR SHARE",x=>x.GetGuid(0),("term",c.TerminalId));
            var prior=await s.Read("SELECT revision_id FROM sales_terminal_printer_config p WHERE p.branch_id=@b AND p.terminal_id=@term AND NOT EXISTS(SELECT 1 FROM sales_terminal_printer_config n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("term",c.TerminalId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Printer configuration revision changed");
            await s.Change("""
                INSERT INTO sales_terminal_printer_config(branch_id,revision_id,terminal_id,prior_revision_id,transport_kind,device_name,device_address,paper_width_mm,dot_width,chars_per_line,encoding,auto_print_shift_close,source_id,actor)
                VALUES(@b,@rev,@term,@prior,@kind,CAST(@name AS text),CAST(@addr AS text),@mm,@dots,@chars,@enc,@auto,@source,@actor)
                """,("rev",c.RevisionId),("term",c.TerminalId),("prior",c.ExpectedRevisionId),("kind",c.TransportKind),("name",devName),("addr",devAddr),
                ("mm",c.PaperWidthMm),("dots",c.DotWidth),("chars",c.CharsPerLine),("enc",c.Encoding),("auto",c.AutoPrintShiftClose),("source",c.SourceId),("actor",s.Actor));
            w.AppendAudit("sales.printer-config",c.TerminalId.ToString("D"),$"Terminal thermal printer configured ({c.TransportKind}, {c.PaperWidthMm}mm)",r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new{c.TerminalId,c.RevisionId,c.TransportKind,c.PaperWidthMm,c.AutoPrintShiftClose},Json);
        },ct);
    }

    public Task<List<PrinterConfigRow>> PrinterConfigsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        ShiftClosePrintingEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("register.manage" or "shift.read"))throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("""
            SELECT p.terminal_id,p.revision_id,p.transport_kind,p.device_name,p.device_address,p.paper_width_mm,p.dot_width,p.chars_per_line,p.encoding,p.auto_print_shift_close,p.created_at
            FROM sales_terminal_printer_config p
            WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_terminal_printer_config n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            ORDER BY p.terminal_id LIMIT @limit OFFSET @offset
            """,r=>new PrinterConfigRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),
                r.GetInt32(5),r.GetInt32(6),r.GetInt32(7),r.GetString(8),r.GetBoolean(9),new DateTimeOffset(r.GetDateTime(10),TimeSpan.Zero)),("limit",limit),("offset",offset));
    }

    public Task<List<ThermalPrintJobRow>> ThermalPrintJobsAsync(PlatformWork w,Guid? terminalId,string? status,int limit,int offset,CancellationToken ct)
    {
        ShiftClosePrintingEnabled();
        var isManager=w.Scope.Feature=="sales"&&w.Scope.Action is "report.read" or "approve-close" or "register.manage";
        var isCashier=w.Scope.Feature=="sales"&&w.Scope.Action is "shift.read" or "close";
        if(!isManager&&!isCashier)throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        if(status is not null&&status is not ("Pending" or "Submitted" or "Delivered" or "Failed" or "Uncertain"))throw new ArgumentException("Valid status required");
        // Cashiers see jobs they requested OR jobs for their own shift (including manager-requested reprints queued to their terminal).
        return new Sql(w,ct).Read("""
            SELECT j.job_id,j.terminal_id,j.document_kind,j.shift_id,j.sale_id,j.summary_id,j.is_reprint,j.copy_number,j.status,j.attempt_count,j.last_error,j.reason,
              j.requested_by,j.resolved_by,j.resolution_note,j.payload_sha256,j.payload_json,j.created_at,j.updated_at
            FROM sales_thermal_print_job j
            LEFT JOIN sales_shift sh ON sh.branch_id=j.branch_id AND sh.shift_id=j.shift_id
            WHERE j.branch_id=@b AND (CAST(@term AS uuid) IS NULL OR j.terminal_id=CAST(@term AS uuid))
              AND (CAST(@status AS text) IS NULL OR j.status=CAST(@status AS text))
              AND (@all OR j.requested_by=@actor OR sh.cashier_id=@actor)
            ORDER BY j.created_at DESC,j.job_id LIMIT @limit OFFSET @offset
            """,r=>new ThermalPrintJobRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.IsDBNull(3)?null:r.GetGuid(3),r.IsDBNull(4)?null:r.GetGuid(4),
                r.IsDBNull(5)?null:r.GetGuid(5),r.GetBoolean(6),r.GetInt32(7),r.GetString(8),r.GetInt32(9),r.IsDBNull(10)?null:r.GetString(10),
                r.GetString(11),r.GetGuid(12),r.IsDBNull(13)?null:r.GetGuid(13),r.IsDBNull(14)?null:r.GetString(14),r.GetString(15),r.GetString(16),
                new DateTimeOffset(r.GetDateTime(17),TimeSpan.Zero),new DateTimeOffset(r.GetDateTime(18),TimeSpan.Zero)),
            ("term",terminalId),("status",status),("all",isManager),("actor",w.Scope.ActorId),("limit",limit),("offset",offset));
    }

    private static async Task<(string Status,Guid TerminalId,Guid Requester,Guid? ShiftCashier)> LockPrintJobForCashierOrSupervisorAsync(
        Sql s,BranchScope scope,Guid jobId,Guid? boundTerminalId)
    {
        var job=await s.One("""
            SELECT j.status,j.terminal_id,j.requested_by,sh.cashier_id
            FROM sales_thermal_print_job j
            LEFT JOIN sales_shift sh ON sh.branch_id=j.branch_id AND sh.shift_id=j.shift_id
            WHERE j.branch_id=@b AND j.job_id=@id FOR UPDATE OF j
            """,x=>(Status:x.GetString(0),TerminalId:x.GetGuid(1),Requester:x.GetGuid(2),ShiftCashier:x.IsDBNull(3)?(Guid?)null:x.GetGuid(3)),("id",jobId));
        if(IsCashierPrintWriteScope(scope))
        {
            if(job.Requester!=s.Actor&&job.ShiftCashier!=s.Actor)
                throw new UnauthorizedAccessException("Cannot operate on another cashier's print job");
            if(boundTerminalId.HasValue&&job.TerminalId!=boundTerminalId.Value)
                throw new UnauthorizedAccessException("Print job does not belong to bound terminal");
        }
        return job;
    }

    public Task<MutationOutcome> ReportPrintOutcomeAsync(BranchScope scope,SalesRequest r,ReportPrintOutcome c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();RequirePrintWriteScope(scope);
        return tx.ExecuteMutationAsync(scope,new("thermal-print-report",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact print report source required");
            if(c.Outcome is not ("Submitted" or "Delivered" or "Failed" or "Uncertain"))throw new ArgumentException("Supported print outcome required");
            var err=string.IsNullOrWhiteSpace(c.ErrorDetail)?null:Bounded(c.ErrorDetail,300);
            if(c.Outcome is "Failed" or "Uncertain"&&err is null)throw new ArgumentException("Failure or uncertainty detail required");
            if(c.Outcome is "Submitted" or "Delivered"&&err is not null)throw new ArgumentException("Error detail is only allowed for Failed or Uncertain outcomes");
            var s=new Sql(w,t);
            var job=await LockPrintJobForCashierOrSupervisorAsync(s,scope,c.JobId,boundTerminalId);
            var allowed=c.Outcome switch
            {
                "Submitted"=>job.Status=="Pending",
                "Delivered"=>job.Status is "Pending" or "Submitted",
                "Failed"=>job.Status is "Pending" or "Submitted",
                "Uncertain"=>job.Status is "Pending" or "Submitted",
                _=>false
            };
            Must(allowed,$"Cannot transition print job from {job.Status} to {c.Outcome}");
            var bumpAttempt=c.Outcome=="Submitted"||(job.Status=="Pending"&&c.Outcome is "Delivered" or "Failed" or "Uncertain")?1:0;
            await s.Change("UPDATE sales_thermal_print_job SET status=@st,attempt_count=attempt_count+@inc,last_error=CAST(@err AS text),updated_at=clock_timestamp() WHERE branch_id=@b AND job_id=@id",
                ("st",c.Outcome),("inc",bumpAttempt),("err",err),("id",c.JobId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,@kind,CAST(@err AS text),@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("kind",c.Outcome),("err",err),("actor",s.Actor));
            return JsonSerializer.Serialize(new{c.JobId,status=c.Outcome},Json);
        },ct);
    }

    public Task<MutationOutcome> RetryPrintJobAsync(BranchScope scope,SalesRequest r,RetryPrintJob c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();RequirePrintWriteScope(scope);
        return tx.ExecuteMutationAsync(scope,new("thermal-print-retry",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact retry source required");var why=Bounded(c.Reason,160);
            var s=new Sql(w,t);
            var job=await LockPrintJobForCashierOrSupervisorAsync(s,scope,c.JobId,boundTerminalId);
            // Uncertain delivery MUST NOT be blindly retried; operator resolution is required first.
            Must(job.Status=="Failed","Only Failed print jobs may be retried; Uncertain jobs require explicit operator resolution first");
            await s.Change("UPDATE sales_thermal_print_job SET status='Pending',last_error=NULL,updated_at=clock_timestamp() WHERE branch_id=@b AND job_id=@id",("id",c.JobId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,'Retried',@why,@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("why",why),("actor",s.Actor));
            return JsonSerializer.Serialize(new{c.JobId,status="Pending"},Json);
        },ct);
    }

    public Task<MutationOutcome> ResolveUncertainPrintJobAsync(BranchScope scope,SalesRequest r,ResolveUncertainPrintJob c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();RequirePrintWriteScope(scope);
        return tx.ExecuteMutationAsync(scope,new("thermal-print-resolve",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact resolution source required");var why=Bounded(c.Reason,200);
            if(c.Resolution is not ("ConfirmedDelivered" or "ConfirmedNotPrinted"))throw new ArgumentException("ConfirmedDelivered or ConfirmedNotPrinted required");
            var s=new Sql(w,t);
            var job=await LockPrintJobForCashierOrSupervisorAsync(s,scope,c.JobId,boundTerminalId);
            Must(job.Status=="Uncertain","Only Uncertain print jobs require operator resolution");
            var nextStatus=c.Resolution=="ConfirmedDelivered"?"Delivered":"Failed";
            var clearErr=c.Resolution=="ConfirmedDelivered";
            await s.Change("UPDATE sales_thermal_print_job SET status=@st,last_error=CASE WHEN @clearErr THEN NULL ELSE last_error END,resolved_by=@actor,resolution_note=@note,updated_at=clock_timestamp() WHERE branch_id=@b AND job_id=@id",
                ("st",nextStatus),("clearErr",clearErr),("actor",s.Actor),("note",why),("id",c.JobId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,'OperatorResolved',@detail,@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("detail",c.Resolution+": "+why),("actor",s.Actor));
            w.AppendAudit("sales.thermal-print-resolve",c.JobId.ToString("D"),$"Uncertain print resolved as {c.Resolution}: {why}",r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new{c.JobId,status=nextStatus,resolution=c.Resolution},Json);
        },ct);
    }

    public Task<MutationOutcome> RequestShiftCloseReprintAsync(BranchScope scope,SalesRequest r,RequestShiftCloseReprint c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();RequirePrintWriteScope(scope);
        return tx.ExecuteMutationAsync(scope,new("shift-close-reprint",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact reprint source required");var why=Bounded(c.Reason,160);
            var s=new Sql(w,t);
            var summary=await s.One("SELECT summary_id,cashier_id,terminal_id,summary_json,summary_sha256 FROM sales_shift_close_summary WHERE branch_id=@b AND shift_id=@shift",
                x=>(SummaryId:x.GetGuid(0),Cashier:x.GetGuid(1),Terminal:x.GetGuid(2),JsonText:x.GetString(3),Sha:x.GetString(4)),("shift",Id(c.ShiftId)));
            if(IsCashierPrintWriteScope(scope))
            {
                if(summary.Cashier!=s.Actor)throw new UnauthorizedAccessException("Cashiers may only reprint their own closed shift summary");
                if(boundTerminalId.HasValue&&summary.Terminal!=boundTerminalId.Value)throw new UnauthorizedAccessException("Shift close reprint must target bound terminal");
            }
            var nextCopy=await s.One("SELECT COALESCE(max(copy_number),0)+1 FROM sales_thermal_print_job WHERE branch_id=@b AND shift_id=@shift AND document_kind='ShiftClose'",x=>x.GetInt32(0),("shift",c.ShiftId));
            await s.Change("""
                INSERT INTO sales_thermal_print_job(branch_id,job_id,terminal_id,document_kind,shift_id,summary_id,is_reprint,copy_number,
                  payload_json,payload_sha256,status,attempt_count,reason,requested_by,source_id)
                VALUES(@b,@job,@term,'ShiftClose',@shift,@sid,true,@copy,@json,@sha,'Pending',0,@why,@actor,@source)
                """,("job",c.JobId),("term",summary.Terminal),("shift",c.ShiftId),("sid",summary.SummaryId),("copy",nextCopy),
                ("json",summary.JsonText),("sha",summary.Sha),("why",why),("actor",s.Actor),("source",c.SourceId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,'ReprintRequested',@detail,@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("detail",$"COPY/REPRINT #{nextCopy}: {why}"),("actor",s.Actor));
            w.AppendAudit("sales.shift-close-reprint",c.ShiftId.ToString("D"),$"Audited shift-close COPY/REPRINT #{nextCopy}: {why}",r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new{c.JobId,c.ShiftId,summary.SummaryId,isReprint=true,copyNumber=nextCopy,status="Pending"},Json);
        },ct);
    }

    public Task<MutationOutcome> RequestThermalTestPrintAsync(BranchScope scope,SalesRequest r,RequestThermalTestPrint c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();
        if(scope.Feature!="sales"||scope.Action is not ("close" or "register.manage"))
            throw new UnauthorizedAccessException("Write authority (sales:close or sales:register.manage) required for thermal test print");
        return tx.ExecuteMutationAsync(scope,new("thermal-test-print",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact test-print source required");var why=Bounded(c.Reason,160);
            if(IsCashierPrintWriteScope(scope)&&boundTerminalId.HasValue&&Id(c.TerminalId)!=boundTerminalId.Value)
                throw new UnauthorizedAccessException("Cashier test print must target bound terminal");
            var s=new Sql(w,t);
            await s.One("SELECT terminal_id FROM sales_register WHERE branch_id=@b AND terminal_id=@term FOR SHARE",x=>x.GetGuid(0),("term",Id(c.TerminalId)));
            var branchName=await s.One("SELECT COALESCE((SELECT \"Name\" FROM branch_profiles WHERE \"BranchId\"=@b),@b::text)",x=>x.GetString(0));
            var widths=await s.Read("""
                SELECT paper_width_mm FROM sales_terminal_printer_config p
                WHERE p.branch_id=@b AND p.terminal_id=@term
                  AND NOT EXISTS(SELECT 1 FROM sales_terminal_printer_config n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
                LIMIT 1
                """,x=>x.GetInt32(0),("term",c.TerminalId));
            var paperWidthMm=widths.Count==1?widths[0]:80;
            var payload=JsonSerializer.Serialize(new{branchName,terminalId=c.TerminalId,paperWidthMm,testedAt=DateTimeOffset.UtcNow,note=$"{paperWidthMm}mm ESC/POS Printer Connectivity Test — NON-FISCAL",reason=why},Json);
            var sha=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
            await s.Change("""
                INSERT INTO sales_thermal_print_job(branch_id,job_id,terminal_id,document_kind,is_reprint,copy_number,payload_json,payload_sha256,status,attempt_count,reason,requested_by,source_id)
                VALUES(@b,@job,@term,'TestPrint',false,0,@json,@sha,'Pending',0,@why,@actor,@source)
                """,("job",c.JobId),("term",c.TerminalId),("json",payload),("sha",sha),("why",why),("actor",s.Actor),("source",c.SourceId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,'Enqueued','Test print queued',@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("actor",s.Actor));
            return JsonSerializer.Serialize(new{c.JobId,c.TerminalId,paperWidthMm,documentKind="TestPrint",status="Pending"},Json);
        },ct);
    }

    public Task<MutationOutcome> RequestCustomerReceiptThermalPrintAsync(BranchScope scope,SalesRequest r,RequestCustomerReceiptPrint c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();
        if(scope.Feature!="sales"||scope.Action is not ("confirm-cart" or "close" or "approve-close" or "register.manage"))
            throw new UnauthorizedAccessException("Sales receipt print authority required");
        return tx.ExecuteMutationAsync(scope,new("customer-receipt-print",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact customer receipt print source required");
            var why=Bounded(c.Reason,160);
            if(scope.Action is "confirm-cart" or "close"&&boundTerminalId.HasValue&&Id(c.TerminalId)!=boundTerminalId.Value)
                throw new UnauthorizedAccessException("Cashier customer receipt print must target bound terminal");
            var s=new Sql(w,t);
            await s.One("SELECT terminal_id FROM sales_register WHERE branch_id=@b AND terminal_id=@term FOR SHARE",x=>x.GetGuid(0),("term",Id(c.TerminalId)));
            var ord=await s.One("""
                SELECT o.sale_id,o.state,o.bill_snapshot::text,o.confirmed_at,sh.cashier_id,
                  COALESCE(bp."Name",o.branch_id::text),COALESCE(u."DisplayName",sh.cashier_id::text)
                FROM sales_order o
                JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
                LEFT JOIN branch_profiles bp ON bp."BranchId"=o.branch_id
                LEFT JOIN named_users u ON u."Id"=sh.cashier_id
                WHERE o.branch_id=@b AND o.sale_id=@sale FOR SHARE OF o
                """,x=>(SaleId:x.GetGuid(0),State:x.GetString(1),BillJson:x.GetString(2),ConfirmedAt:new DateTimeOffset(x.GetDateTime(3),TimeSpan.Zero),CashierId:x.GetGuid(4),BranchName:x.GetString(5),CashierName:x.GetString(6)),("sale",Id(c.SaleId)));
            var tenders=await s.Read("""
                SELECT COALESCE(NULLIF(trim(channel),''),kind),applied_centavos,state
                FROM sales_tender WHERE branch_id=@b AND sale_id=@sale AND state='Confirmed' ORDER BY tender_id
                """,x=>new{channel=x.GetString(0),appliedCentavos=x.GetInt64(1),state=x.GetString(2)},("sale",c.SaleId));
            var priorCount=await s.One("SELECT count(*)::int FROM sales_thermal_print_job WHERE branch_id=@b AND sale_id=@sale AND document_kind='CustomerReceipt'",x=>x.GetInt32(0),("sale",c.SaleId));
            bool isReprint=priorCount>0;
            int copyNumber=isReprint?priorCount:0;
            var billElement=JsonSerializer.Deserialize<JsonElement>(ord.BillJson,Json);
            var payload=JsonSerializer.Serialize(new
            {
                classification="INTERNAL NON-FISCAL CUSTOMER RECEIPT — NOT A BIR OFFICIAL RECEIPT OR STATUTORY TAX INVOICE",
                documentKind="CustomerReceipt",
                ord.BranchName,
                ord.SaleId,
                orderState=ord.State,
                ord.CashierName,
                ord.ConfirmedAt,
                isReprint,
                copyNumber,
                bill=billElement,
                tenders,
                reason=why
            },Json);
            var sha=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
            await s.Change("""
                INSERT INTO sales_thermal_print_job(branch_id,job_id,terminal_id,document_kind,sale_id,is_reprint,copy_number,
                  payload_json,payload_sha256,status,attempt_count,reason,requested_by,source_id)
                VALUES(@b,@job,@term,'CustomerReceipt',@sale,@reprint,@copy,@json,@sha,'Pending',0,@why,@actor,@source)
                """,("job",c.JobId),("term",c.TerminalId),("sale",c.SaleId),("reprint",isReprint),("copy",copyNumber),
                ("json",payload),("sha",sha),("why",why),("actor",s.Actor),("source",c.SourceId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,@kind,@detail,@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("kind",isReprint?"ReprintRequested":"Enqueued"),
                ("detail",isReprint?$"Customer receipt COPY #{copyNumber}: {why}":$"Customer receipt queued: {why}"),("actor",s.Actor));
            return JsonSerializer.Serialize(new{c.JobId,c.SaleId,c.TerminalId,documentKind="CustomerReceipt",isReprint,copyNumber,status="Pending",payloadSha256=sha},Json);
        },ct);
    }

    public Task<MutationOutcome> RequestKitchenTicketThermalPrintAsync(BranchScope scope,SalesRequest r,RequestKitchenTicketPrint c,CancellationToken ct=default,Guid? boundTerminalId=null)
    {
        ShiftClosePrintingEnabled();
        if(scope.Feature!="sales"||scope.Action is not ("confirm-cart" or "kitchen-ack" or "close" or "approve-close" or "register.manage"))
            throw new UnauthorizedAccessException("Kitchen ticket print authority required");
        return tx.ExecuteMutationAsync(scope,new("kitchen-ticket-print",r.Key,Id(r.SourceId),Id(c.JobId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact kitchen ticket print source required");
            var why=Bounded(c.Reason,160);
            var stationFilter=string.IsNullOrWhiteSpace(c.Station)?null:NormalizeStation(c.Station);
            var s=new Sql(w,t);
            var ord=await s.One("""
                SELECT o.sale_id,o.state,o.bill_snapshot::text,o.confirmed_at,COALESCE(bp."Name",o.branch_id::text),sh.terminal_id
                FROM sales_order o
                JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
                LEFT JOIN branch_profiles bp ON bp."BranchId"=o.branch_id
                WHERE o.branch_id=@b AND o.sale_id=@sale FOR SHARE OF o
                """,x=>(SaleId:x.GetGuid(0),State:x.GetString(1),BillJson:x.GetString(2),ConfirmedAt:new DateTimeOffset(x.GetDateTime(3),TimeSpan.Zero),BranchName:x.GetString(4),OrderTerminalId:x.GetGuid(5)),("sale",Id(c.SaleId)));
            var terminalId=c.TerminalId!=Guid.Empty?c.TerminalId:ord.OrderTerminalId;
            if(scope.Action is "confirm-cart" or "close"&&boundTerminalId.HasValue&&terminalId!=boundTerminalId.Value)
                throw new UnauthorizedAccessException("Cashier kitchen ticket print must target bound terminal");
            await s.One("SELECT terminal_id FROM sales_register WHERE branch_id=@b AND terminal_id=@term FOR SHARE",x=>x.GetGuid(0),("term",Id(terminalId)));
            using var doc=JsonDocument.Parse(ord.BillJson);
            var items=new List<object>();
            if(doc.RootElement.TryGetProperty("lines",out var arr)&&arr.ValueKind==JsonValueKind.Array)
            {
                foreach(var el in arr.EnumerateArray())
                {
                    var st=el.TryGetProperty("kitchenStation",out var ks)&&ks.ValueKind==JsonValueKind.String?ks.GetString()!:"UNASSIGNED";
                    if(stationFilter is not null&&!string.Equals(st,stationFilter,StringComparison.Ordinal))continue;
                    items.Add(new
                    {
                        station=st,
                        description=el.TryGetProperty("description",out var d)?d.GetString():"",
                        quantity=el.TryGetProperty("quantity",out var q)?q.GetInt32():0
                    });
                }
            }
            Must(items.Count>0,"No kitchen ticket lines match the requested order/station");
            var priorCount=await s.One("SELECT count(*)::int FROM sales_thermal_print_job WHERE branch_id=@b AND sale_id=@sale AND document_kind='KitchenTicket'",x=>x.GetInt32(0),("sale",c.SaleId));
            bool isReprint=priorCount>0;
            int copyNumber=isReprint?priorCount:0;
            var payload=JsonSerializer.Serialize(new
            {
                classification="INTERNAL KITCHEN ORDER TICKET — NON-FISCAL",
                documentKind="KitchenTicket",
                ord.BranchName,
                ord.SaleId,
                orderState=ord.State,
                station=stationFilter??"ALL",
                ord.ConfirmedAt,
                isReprint,
                copyNumber,
                items,
                reason=why
            },Json);
            var sha=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
            await s.Change("""
                INSERT INTO sales_thermal_print_job(branch_id,job_id,terminal_id,document_kind,sale_id,is_reprint,copy_number,
                  payload_json,payload_sha256,status,attempt_count,reason,requested_by,source_id)
                VALUES(@b,@job,@term,'KitchenTicket',@sale,@reprint,@copy,@json,@sha,'Pending',0,@why,@actor,@source)
                """,("job",c.JobId),("term",terminalId),("sale",c.SaleId),("reprint",isReprint),("copy",copyNumber),
                ("json",payload),("sha",sha),("why",why),("actor",s.Actor),("source",c.SourceId));
            await s.Change("INSERT INTO sales_thermal_print_event(branch_id,event_id,job_id,event_kind,detail,actor) VALUES(@b,@ev,@job,@kind,@detail,@actor)",
                ("ev",Guid.NewGuid()),("job",c.JobId),("kind",isReprint?"ReprintRequested":"Enqueued"),
                ("detail",isReprint?$"Kitchen ticket COPY #{copyNumber}: {why}":$"Kitchen ticket queued: {why}"),("actor",s.Actor));
            return JsonSerializer.Serialize(new{c.JobId,c.SaleId,terminalId,documentKind="KitchenTicket",station=stationFilter??"ALL",isReprint,copyNumber,status="Pending",payloadSha256=sha},Json);
        },ct);
    }
}
