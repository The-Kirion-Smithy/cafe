using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// R04-D27: Standard cafe chart of accounts & predefined posting rules (no general-purpose designer)
public sealed record ProvisionStandardCafeAccounting(Guid SourceId, Guid SetupId, string Reason);
public sealed record StandardAccountSpec(string Code, string Classification, string ControlMapping);
public sealed record StandardPostingRuleSpec(string PostingType, string DebitCode, string CreditCode);
public sealed record StandardAccountingProfile(
    string TemplateVersion, bool GeneralPurposeDesignerEnabled, bool CpaValidated, string ValidationNotice,
    int ActiveAccountCount, int ApprovedPostingMapCount, DateTimeOffset? LastProvisionedAt,
    IReadOnlyList<StandardAccountSpec> StandardAccounts, IReadOnlyList<StandardPostingRuleSpec> StandardPostingRules);

// R04-D28: Monthly accounting period closure (distinct from daily shift close)
public sealed record OpenMonthlyPeriod(Guid SourceId, Guid PeriodId, int Year, int Month);
public sealed record AccountingPeriodRow(Guid PeriodId, DateOnly StartDate, DateOnly EndDate, bool Locked, long Version);
public sealed record CloseMonthlyPeriod(Guid SourceId, Guid CloseId, Guid PeriodId, long ExpectedPeriodVersion, string Reason, bool RequireAllShiftsClosed = true);
public sealed record MonthlyPeriodCloseRow(
    Guid CloseId, Guid PeriodId, string PeriodMonth, DateOnly StartDate, DateOnly EndDate,
    long JournalCount, decimal TotalDebitCentavos, decimal TotalCreditCentavos,
    int OpenShiftCountAtClose, long UnsettledClearingCentavos, string Reason, Guid ClosedBy, DateTimeOffset ClosedAt);

// R04-D29: Internal-only accounting & gated statutory/fiscal functionality
public sealed record FiscalComplianceStatus(
    bool InternalOperationalOnly, bool StatutoryInvoicingEnabled, bool VatCalculationEnabled,
    string RegulatoryGateStatus, string ReceiptDisclaimer, string AccountingDisclaimer);
public sealed record StatutoryInvoiceAttempt(Guid SourceId, Guid DocumentId, string Tin, string Reason);

public sealed partial class PostgresErpTransactions
{
    private const string StandardTemplateVersion = "CAFE-PH-STD-V1";
    private const string StandardCpaNotice = "Standard cafe chart of accounts and predefined posting rules are provisioned for internal operational accounting only; CPA validation is required before external or statutory reliance.";

    private static readonly IReadOnlyList<StandardAccountSpec> CafeStandardAccounts =
    [
        new("1010-CASH-DRAWER", "asset", "cash_drawer"),
        new("1020-TREASURY-SAFE", "asset", "treasury_cash"),
        new("1030-BANK-SETTLEMENT", "asset", "bank_settlement"),
        new("1040-MERCHANT-CLEARING", "asset", "merchant_clearing"),
        new("1100-ACCOUNTS-RECEIVABLE", "asset", "accounts_receivable"),
        new("1200-INVENTORY", "asset", "inventory"),
        new("1250-SUPPLIER-ADVANCES", "asset", "supplier_advances"),
        new("2000-ACCOUNTS-PAYABLE", "liability", "accounts_payable"),
        new("2050-RECEIPT-ACCRUAL", "liability", "receipt_accrual"),
        new("2100-BOOKING-DEPOSITS", "liability", "booking_deposits"),
        new("2150-CUSTOMER-ADVANCES", "liability", "customer_advances"),
        new("4000-SALES-TENDER-CONTROL", "income", "sales_revenue"),
        new("5000-COST-OF-GOODS-SOLD", "cost_of_goods", "cost_of_goods"),
        new("6010-CASH-EXPENSES", "expense", "cash_expenses"),
        new("6020-MERCHANT-FEES", "expense", "merchant_fees"),
        new("6030-STOCK-LOSS-WASTE", "expense", "stock_loss_waste"),
        new("6040-PURCHASE-VARIANCE", "expense", "purchase_variance"),
        new("6050-BAD-DEBT-EXPENSE", "expense", "bad_debt"),
        new("6060-SUPPLIER-CREDITS", "expense", "supplier_credits")
    ];

    private static readonly IReadOnlyList<StandardPostingRuleSpec> CafeStandardPostingRules =
    [
        new("inventory_receipt", "1200-INVENTORY", "2050-RECEIPT-ACCRUAL"),
        new("cost_of_goods", "5000-COST-OF-GOODS-SOLD", "1200-INVENTORY"),
        new("tender_cash", "1010-CASH-DRAWER", "4000-SALES-TENDER-CONTROL"),
        new("tender_clearing", "1040-MERCHANT-CLEARING", "4000-SALES-TENDER-CONTROL"),
        new("drawer_cash_in", "1010-CASH-DRAWER", "1020-TREASURY-SAFE"),
        new("drawer_cash_out", "1020-TREASURY-SAFE", "1010-CASH-DRAWER"),
        new("drawer_drop", "1020-TREASURY-SAFE", "1010-CASH-DRAWER"),
        new("cash_expense", "6010-CASH-EXPENSES", "1010-CASH-DRAWER"),
        new("ap_invoice", "2050-RECEIPT-ACCRUAL", "2000-ACCOUNTS-PAYABLE"),
        new("ap_payment", "2000-ACCOUNTS-PAYABLE", "1030-BANK-SETTLEMENT"),
        new("ar_invoice", "1100-ACCOUNTS-RECEIVABLE", "4000-SALES-TENDER-CONTROL"),
        new("ar_collection", "1010-CASH-DRAWER", "1100-ACCOUNTS-RECEIVABLE"),
        new("booking_deposit_receive", "1010-CASH-DRAWER", "2100-BOOKING-DEPOSITS"),
        new("booking_deposit_apply", "2100-BOOKING-DEPOSITS", "4000-SALES-TENDER-CONTROL"),
        new("booking_deposit_refund", "2100-BOOKING-DEPOSITS", "1010-CASH-DRAWER"),
        new("stock_count_loss", "6030-STOCK-LOSS-WASTE", "1200-INVENTORY"),
        new("stock_waste", "6030-STOCK-LOSS-WASTE", "1200-INVENTORY")
    ];

    private static void StandardAccountingEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Standard cafe accounting and monthly period close require development/qualification profile");
#endif
    }

    public Task<ErpResult> ProvisionStandardCafeAccountingAsync(PlatformWork w, ProvisionStandardCafeAccounting c, CancellationToken ct)
    {
        StandardAccountingEnabled();
        Scope(w, "approve_finance");
        Required(c.SetupId);
        if (c.SourceId != c.SetupId) throw new ArgumentException("Source-bound standard accounting setup required");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_standard_accounting_seed", c.SourceId, c, async s =>
        {
            int accountsAdded = 0;
            var codeToId = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var acc in CafeStandardAccounts)
            {
                var existing = await s.Read("SELECT account_id FROM erp_account WHERE branch_id=@branch AND code=@code",
                    r => r.GetGuid(0), ("code", acc.Code));
                if (existing.Count == 1)
                {
                    codeToId[acc.Code] = existing[0];
                    if (acc.Code == "5000-COST-OF-GOODS-SOLD" && acc.Classification == "cost_of_goods")
                    {
                        await s.Run("""
                            UPDATE erp_account
                            SET classification='cost_of_goods'
                            WHERE branch_id=@branch AND account_id=@id AND control_mapping='cost_of_goods' AND classification='expense'
                            """, ("id", existing[0]));
                    }
                }
                else
                {
                    var newId = DeterministicGuid(s.Branch, "std-coa", DeterministicGuid(Guid.Empty, acc.Code, s.Branch));
                    await s.Changed("""
                        INSERT INTO erp_account(branch_id,account_id,code,active,classification,control_mapping)
                        VALUES(@branch,@id,@code,true,@cls,@ctrl)
                        """,
                        ("id", newId), ("code", acc.Code), ("cls", acc.Classification), ("ctrl", acc.ControlMapping));
                    codeToId[acc.Code] = newId;
                    accountsAdded++;
                }
            }

            int mapsAdded = 0;
            foreach (var rule in CafeStandardPostingRules)
            {
                var existingMaps = await s.Read("""
                    SELECT m.policy_approved, dr.active, cr.active
                    FROM erp_posting_map m
                    JOIN erp_account dr ON dr.branch_id=m.branch_id AND dr.account_id=m.debit_account_id
                    JOIN erp_account cr ON cr.branch_id=m.branch_id AND cr.account_id=m.credit_account_id
                    WHERE m.branch_id=@branch AND m.posting_type=@pt
                    """,
                    r => (Approved: r.GetBoolean(0), DrActive: r.GetBoolean(1), CrActive: r.GetBoolean(2)),
                    ("pt", rule.PostingType));
                if (existingMaps.Count == 0)
                {
                    await s.Changed("""
                        INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved)
                        VALUES(@branch,@pt,@dr,@cr,true)
                        """,
                        ("pt", rule.PostingType), ("dr", codeToId[rule.DebitCode]), ("cr", codeToId[rule.CreditCode]));
                    mapsAdded++;
                }
                else
                {
                    var m = existingMaps[0];
                    if (!m.Approved || !m.DrActive || !m.CrActive)
                        throw new InvalidOperationException($"Existing posting map '{rule.PostingType}' is unapproved or references an inactive account");
                }
            }

            await s.Changed("""
                INSERT INTO erp_standard_accounting_setup(branch_id,setup_id,template_version,cpa_validated,validation_notice,accounts_provisioned,posting_maps_provisioned,actor,source_id)
                VALUES(@branch,@id,@ver,false,@notice,@accs,@maps,@actor,@source)
                """,
                ("id", c.SetupId), ("ver", StandardTemplateVersion), ("notice", StandardCpaNotice),
                ("accs", accountsAdded), ("maps", mapsAdded), ("actor", s.Actor), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public async Task<StandardAccountingProfile> StandardAccountingProfileAsync(PlatformWork w, CancellationToken ct)
    {
        StandardAccountingEnabled();
        if (w.Scope.Feature != "erp" || w.Scope.Action is not ("finance_read" or "journal_read" or "approve_finance"))
            throw new UnauthorizedAccessException();
        var s = new Sql(w, ct);
        var stats = await s.One("""
            SELECT
              (SELECT count(*)::int FROM erp_account WHERE branch_id=@branch AND active),
              (SELECT count(*)::int FROM erp_posting_map WHERE branch_id=@branch AND policy_approved),
              (SELECT max(created_at) FROM erp_standard_accounting_setup WHERE branch_id=@branch)
            """,
            r => (Accounts: r.GetInt32(0), Maps: r.GetInt32(1), LastAt: r.IsDBNull(2) ? (DateTimeOffset?)null : new DateTimeOffset(r.GetDateTime(2), TimeSpan.Zero)));
        return new StandardAccountingProfile(
            StandardTemplateVersion, false, false, StandardCpaNotice,
            stats.Accounts, stats.Maps, stats.LastAt,
            CafeStandardAccounts, CafeStandardPostingRules);
    }

    // R04-D28: Monthly accounting period lifecycle (separate from daily shift close)
    public Task<ErpResult> OpenMonthlyPeriodAsync(PlatformWork w, OpenMonthlyPeriod c, CancellationToken ct)
    {
        StandardAccountingEnabled();
        Scope(w, "approve_finance");
        Required(c.PeriodId);
        if (c.SourceId != c.PeriodId) throw new ArgumentException("Source-bound monthly period identity required");
        if (c.Year is < 2020 or > 2100 || c.Month is < 1 or > 12) throw new ArgumentException("Valid calendar year and month required");
        var start = new DateOnly(c.Year, c.Month, 1);
        var end = new DateOnly(c.Year, c.Month, DateTime.DaysInMonth(c.Year, c.Month));

        return Execute(w, "proc_open_monthly_period", c.SourceId, c, async s =>
        {
            await s.Changed("INSERT INTO erp_period(branch_id,period_id,start_date,end_date,locked,version) VALUES(@branch,@id,@start,@end,false,0)",
                ("id", c.PeriodId), ("start", start), ("end", end));
            return Document();
        }, ct);
    }

    public Task<ErpResult> CloseMonthlyPeriodAsync(PlatformWork w, CloseMonthlyPeriod c, CancellationToken ct)
    {
        StandardAccountingEnabled();
        Scope(w, "approve_finance");
        Required(c.CloseId); Required(c.PeriodId);
        Version(c.ExpectedPeriodVersion);
        if (c.SourceId != c.CloseId) throw new ArgumentException("Source-bound monthly close identity required");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_close_monthly_period", c.SourceId, c, async s =>
        {
            var period = await s.One("SELECT start_date, end_date, locked, version FROM erp_period WHERE branch_id=@branch AND period_id=@id FOR UPDATE",
                r => (Start: Day(r, 0), End: Day(r, 1), Locked: r.GetBoolean(2), Version: r.GetInt64(3)), ("id", c.PeriodId));
            if (period.Locked) throw new InvalidOperationException("Accounting period is already closed");
            if (period.Version != c.ExpectedPeriodVersion) throw new InvalidOperationException("Accounting period version changed");
            if (period.Start.Year != period.End.Year || period.Start.Month != period.End.Month ||
                period.Start.Day != 1 || period.End.Day != DateTime.DaysInMonth(period.End.Year, period.End.Month))
                throw new InvalidOperationException("Monthly close requires a calendar-month accounting period");

            var openShifts = await s.One("""
                SELECT count(*)::int FROM sales_shift
                WHERE branch_id=@branch AND state <> 'Closed' AND business_date BETWEEN @start AND @end
                """, r => r.GetInt32(0), ("start", period.Start), ("end", period.End));
            if (openShifts > 0)
                throw new InvalidOperationException($"Cannot close accounting month while {openShifts} unresolved cashier shift(s) remain in the period");

            var totals = await s.One("""
                SELECT count(DISTINCT j.journal_id), COALESCE(sum(l.debit_centavos),0), COALESCE(sum(l.credit_centavos),0)
                FROM erp_journal j
                JOIN erp_journal_line l ON l.branch_id=j.branch_id AND l.journal_id=j.journal_id
                WHERE j.branch_id=@branch AND j.period_id=@period
                """, r => (Count: r.GetInt64(0), Debit: r.GetDecimal(1), Credit: r.GetDecimal(2)), ("period", c.PeriodId));
            if (totals.Debit != totals.Credit)
                throw new InvalidOperationException("Period trial balance does not balance");

            var clearing = await s.One("""
                SELECT COALESCE(sum(l.debit_centavos - l.credit_centavos), 0)::bigint
                FROM erp_journal_line l
                JOIN erp_journal j ON j.branch_id=l.branch_id AND j.journal_id=l.journal_id
                JOIN erp_account a ON a.branch_id=l.branch_id AND a.account_id=l.account_id
                WHERE l.branch_id=@branch AND j.business_date<=@end
                  AND (a.control_mapping='merchant_clearing' OR a.code ILIKE '%clearing%')
                """, r => r.GetInt64(0), ("end", period.End));

            await s.Changed("UPDATE erp_period SET locked=true, version=version+1 WHERE branch_id=@branch AND period_id=@id AND version=@ver AND NOT locked",
                ("id", c.PeriodId), ("ver", c.ExpectedPeriodVersion));

            var monthLabel = period.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            await s.Changed("""
                INSERT INTO erp_monthly_period_close(
                  branch_id,close_id,period_id,period_month,start_date,end_date,
                  journal_count,total_debit_centavos,total_credit_centavos,
                  open_shift_count_at_close,unsettled_clearing_centavos,reason,closed_by,source_id)
                VALUES(@branch,@cid,@pid,@month,@start,@end,@jcnt,@dr,@cr,@oshifts,@clr,@reason,@actor,@source)
                """,
                ("cid", c.CloseId), ("pid", c.PeriodId), ("month", monthLabel), ("start", period.Start), ("end", period.End),
                ("jcnt", totals.Count), ("dr", totals.Debit), ("cr", totals.Credit),
                ("oshifts", openShifts), ("clr", clearing), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public Task<List<AccountingPeriodRow>> AccountingPeriodsAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        StandardAccountingEnabled();
        if (w.Scope.Feature != "erp" || w.Scope.Action is not ("finance_read" or "journal_read" or "approve_finance"))
            throw new UnauthorizedAccessException();
        Page(limit, offset);
        return new Sql(w, ct).Read("""
            SELECT period_id, start_date, end_date, locked, version
            FROM erp_period WHERE branch_id=@branch
            ORDER BY start_date DESC, period_id LIMIT @limit OFFSET @offset
            """,
            r => new AccountingPeriodRow(r.GetGuid(0), Day(r, 1), Day(r, 2), r.GetBoolean(3), r.GetInt64(4)),
            ("limit", limit), ("offset", offset));
    }

    public Task<List<MonthlyPeriodCloseRow>> MonthlyPeriodClosesAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        StandardAccountingEnabled();
        if (w.Scope.Feature != "erp" || w.Scope.Action is not ("finance_read" or "journal_read" or "approve_finance"))
            throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT close_id, period_id, period_month, start_date, end_date, journal_count,
              total_debit_centavos, total_credit_centavos, open_shift_count_at_close,
              unsettled_clearing_centavos, reason, closed_by, closed_at
            FROM erp_monthly_period_close
            WHERE branch_id=@branch
            ORDER BY period_month DESC, closed_at DESC LIMIT @limit OFFSET @offset
            """,
            r => new MonthlyPeriodCloseRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), Day(r, 3), Day(r, 4),
                r.GetInt64(5), r.GetDecimal(6), r.GetDecimal(7), r.GetInt32(8), r.GetInt64(9),
                r.GetString(10), r.GetGuid(11), new DateTimeOffset(r.GetDateTime(12), TimeSpan.Zero)),
            Page(limit, offset));
    }

    // R04-D29: Internal-only accounting & strictly gated statutory/fiscal functionality
    public Task<FiscalComplianceStatus> FiscalComplianceStatusAsync(PlatformWork w, CancellationToken ct)
    {
        StandardAccountingEnabled();
        if (w.Scope.Feature != "erp" || w.Scope.Action is not ("finance_read" or "journal_read" or "approve_finance"))
            throw new UnauthorizedAccessException();
        return Task.FromResult(new FiscalComplianceStatus(
            InternalOperationalOnly: true,
            StatutoryInvoicingEnabled: false,
            VatCalculationEnabled: false,
            RegulatoryGateStatus: "GATED_PENDING_REGULATORY_VALIDATION",
            ReceiptDisclaimer: "INTERNAL OPERATIONAL RECEIPT ONLY — NOT A BIR OFFICIAL RECEIPT OR STATUTORY TAX INVOICE",
            AccountingDisclaimer: "INTERNAL MANAGEMENT ACCOUNTING ONLY — STATUTORY INVOICING AND TAX FILING REMAIN GATED PENDING REGULATORY VALIDATION"));
    }

    public Task<ErpResult> IssueStatutoryInvoiceAsync(PlatformWork w, StatutoryInvoiceAttempt c, CancellationToken ct)
    {
        StandardAccountingEnabled();
        Scope(w, "approve_finance");
        throw new InvalidOperationException("Statutory invoicing and fiscal tax issuance are strictly gated pending Philippine regulatory/BIR validation (R04-D29)");
    }
}
