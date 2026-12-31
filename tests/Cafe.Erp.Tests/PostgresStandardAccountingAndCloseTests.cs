#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Standard_cafe_accounting_monthly_period_close_and_gated_fiscal_compliance()
    {
        await using var f = await Fixture.Create();

        // R04-D27: Provision fixed standard cafe CoA & predefined posting rules (no general-purpose designer; CPA review required)
        var setupId = Id();
        await f.Tx("erp", (w, t) => f.Service.ProvisionStandardCafeAccountingAsync(w, new(setupId, setupId, "Initial cafe standard CoA setup"), t), "approve_finance", f.ManagerSession);
        var profile = await f.Tx("erp", (w, t) => f.Service.StandardAccountingProfileAsync(w, t), "finance_read");
        Assert.Equal("CAFE-PH-STD-V1", profile.TemplateVersion);
        Assert.False(profile.GeneralPurposeDesignerEnabled);
        Assert.False(profile.CpaValidated);
        Assert.True(profile.ActiveAccountCount >= 19);
        Assert.True(profile.ApprovedPostingMapCount >= 17);
        Assert.NotNull(profile.LastProvisionedAt);

        // Idempotent second provisioning does not duplicate accounts or maps
        var setupId2 = Id();
        await f.Tx("erp", (w, t) => f.Service.ProvisionStandardCafeAccountingAsync(w, new(setupId2, setupId2, "Re-verify standard template"), t), "approve_finance", f.ManagerSession);
        Assert.Equal(0, await f.Scalar<int>("SELECT accounts_provisioned FROM erp_standard_accounting_setup WHERE branch_id=@b AND setup_id=@id", ("id", setupId2)));

        // R04-D28: Open December 2026 monthly period (separate from Nov 2026 seeded period), post balanced activity, enforce shift closure gate, then close month
        var decPeriodId = Id();
        await f.Tx("erp", (w, t) => f.Service.OpenMonthlyPeriodAsync(w, new(decPeriodId, decPeriodId, 2026, 12), t), "approve_finance", f.ManagerSession);
        var decDay = new DateOnly(2026, 12, 15);
        await f.Post(new(Id(), Id(), TenderPosting.Cash, 4500, decDay));
        await f.Post(new(Id(), Id(), TenderPosting.ManualClearing, 3200, decDay));

        // Seeded open shift is on 2026-11-30 -> closing November 2026 with RequireAllShiftsClosed=true is refused!
        var novPeriodId = await f.Scalar<Guid>("SELECT period_id FROM erp_period WHERE branch_id=@b AND start_date=DATE '2026-11-01'");
        var novCloseFail = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.CloseMonthlyPeriodAsync(w, new(novCloseFail, novCloseFail, novPeriodId, 0, "Try close with open shift", true), t), "approve_finance", f.ManagerSession));

        // Closing December 2026 (no open shifts in Dec) succeeds, locks period, records journal totals & unsettled clearing snapshot!
        var decCloseId = Id();
        await f.Tx("erp", (w, t) => f.Service.CloseMonthlyPeriodAsync(w, new(decCloseId, decCloseId, decPeriodId, 0, "December 2026 month-end close", true), t), "approve_finance", f.ManagerSession);
        Assert.True(await f.Scalar<bool>("SELECT locked FROM erp_period WHERE branch_id=@b AND period_id=@id", ("id", decPeriodId)));
        var closes = await f.Tx("erp", (w, t) => f.Service.MonthlyPeriodClosesAsync(w, 10, 0, t), "journal_read");
        var decClose = Assert.Single(closes);
        Assert.Equal("2026-12", decClose.PeriodMonth);
        Assert.Equal(2, decClose.JournalCount);
        Assert.Equal(7700m, decClose.TotalDebitCentavos);
        Assert.Equal(7700m, decClose.TotalCreditCentavos);
        Assert.Equal(0, decClose.OpenShiftCountAtClose);

        // Posting into closed December 2026 month is strictly refused!
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Post(new(Id(), Id(), TenderPosting.Cash, 500, decDay)));

        // R04-D29: Internal-only accounting status & strict statutory invoice refusal
        var fiscal = await f.Tx("erp", (w, t) => f.Service.FiscalComplianceStatusAsync(w, t), "finance_read");
        Assert.True(fiscal.InternalOperationalOnly);
        Assert.False(fiscal.StatutoryInvoicingEnabled);
        Assert.False(fiscal.VatCalculationEnabled);
        Assert.Contains("GATED", fiscal.RegulatoryGateStatus);

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.IssueStatutoryInvoiceAsync(w, new(Id(), Id(), "123-456-789-000", "Attempt BIR invoice"), t), "approve_finance", f.ManagerSession));
    }

    [Fact]
    public async Task M01_P0B_03_monthly_close_refuses_counted_shifts_unconditionally_and_verifies_existing_posting_maps()
    {
        await using var f = await Fixture.Create();

        // Transition seeded Open shift on 2026-11-30 to Counted (unresolved!)
        await f.Run("UPDATE sales_shift SET state='Counted' WHERE branch_id=@b AND state='Open'");
        var novPeriodId = await f.Scalar<Guid>("SELECT period_id FROM erp_period WHERE branch_id=@b AND start_date=DATE '2026-11-01'");

        // M01-P0B-03: Monthly close MUST refuse Counted shift even if caller passes RequireAllShiftsClosed=false!
        var closeBypass = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.CloseMonthlyPeriodAsync(w, new(closeBypass, closeBypass, novPeriodId, 0, "Try bypass with Counted shift", false), t), "approve_finance", f.ManagerSession));
        Assert.False(await f.Scalar<bool>("SELECT locked FROM erp_period WHERE branch_id=@b AND period_id=@id", ("id", novPeriodId)));

        // Close the shift -> stale version still refused; current version succeeds
        await f.Run("UPDATE sales_shift SET state='Closed' WHERE branch_id=@b AND state='Counted'");
        var staleClose = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.CloseMonthlyPeriodAsync(w, new(staleClose, staleClose, novPeriodId, 99, "Stale version"), t), "approve_finance", f.ManagerSession));

        var okClose = Id();
        await f.Tx("erp", (w, t) => f.Service.CloseMonthlyPeriodAsync(w, new(okClose, okClose, novPeriodId, 0, "All shifts closed"), t), "approve_finance", f.ManagerSession);
        Assert.True(await f.Scalar<bool>("SELECT locked FROM erp_period WHERE branch_id=@b AND period_id=@id", ("id", novPeriodId)));

        // Existing unapproved posting map causes ProvisionStandardCafeAccountingAsync to refuse rather than silently succeed
        await f.Run("UPDATE erp_posting_map SET policy_approved=false WHERE branch_id=@b AND posting_type='tender_cash'");
        var badProvision = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.ProvisionStandardCafeAccountingAsync(w, new(badProvision, badProvision, "Verify corrupted map"), t), "approve_finance", f.ManagerSession));
    }

    [Fact]
    public async Task Item_classification_metadata_persists_and_standard_cogs_classifies_gross_margin()
    {
        await using var f = await Fixture.Create();

        // Standard café accounting classifies 5000-COST-OF-GOODS-SOLD under cost_of_goods (not operating expense)
        var setupId = Id();
        await f.Tx("erp", (w, t) => f.Service.ProvisionStandardCafeAccountingAsync(w, new(setupId, setupId, "Verify COGS classification"), t), "approve_finance", f.ManagerSession);
        var cogsClass = await f.Scalar<string>("SELECT classification FROM erp_account WHERE branch_id=@b AND code='5000-COST-OF-GOODS-SOLD'");
        Assert.Equal("cost_of_goods", cogsClass);

        // Save item with category, item_type, and brand; verify persistence, update, and invalid-type refusal
        var itemId = Id();
        await f.Tx("erp", (w, t) => f.Service.SaveItemAsync(w, new(Id(), itemId, "Oat Milk Barista", "ml", true, null, "Dairy & Milk", "ingredient", "Oatside"), t), "stock_setup");
        var rows = await f.Tx("erp", (w, t) => f.Service.ItemsAsync(w, 50, 0, t), "stock_read");
        var saved = Assert.Single(rows, r => r.ItemId == itemId);
        Assert.Equal("Dairy & Milk", saved.Category);
        Assert.Equal("ingredient", saved.ItemType);
        Assert.Equal("Oatside", saved.Brand);

        await f.Tx("erp", (w, t) => f.Service.SaveItemAsync(w, new(Id(), itemId, "Oat Milk 1L Carton", "ml", true, saved.Version, "Retail & Bottled", "packaged_retail", "Oatside PH"), t), "stock_setup");
        var updated = Assert.Single(await f.Tx("erp", (w, t) => f.Service.ItemsAsync(w, 50, 0, t), "stock_read"), r => r.ItemId == itemId);
        Assert.Equal("Retail & Bottled", updated.Category);
        Assert.Equal("packaged_retail", updated.ItemType);
        Assert.Equal("Oatside PH", updated.Brand);

        await Assert.ThrowsAsync<ArgumentException>(() => f.Tx("erp", (w, t) => f.Service.SaveItemAsync(w, new(Id(), Id(), "Bad Type Item", "each", true, null, "Misc", "invalid_kind", null), t), "stock_setup"));
    }

    [Fact]
    public async Task Movements_direction_filter_and_revoked_approver_session_reports_approval_stale()
    {
        await using var f = await Fixture.Create();
        await f.Run("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Milk','ml',true,0); INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Pantry',true,0)", ("i", f.Key.ItemId), ("l", f.Key.LocationId));
        await f.Run("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,'stock_waste',@d,@c,true)", ("d", f.Cogs), ("c", f.Inventory));
        await f.Receive(new(Id(), f.Key, 1000, 10000, 0, Day));

        var reqId = Id();
        var approvalId = Id();
        var cmd = new StockOperation(Id(), reqId, approvalId, "waste", f.Key, 1, 50, null, null, null, Day, "Spilled milk");
        await f.Tx("erp", (w, t) => f.Service.RequestStockOperationAsync(w, new(Id(), cmd), t), "stock_manage");
        await f.Tx("erp", (w, t) => f.Service.ApproveStockOperationAsync(w, new(Id(), f.Actor, cmd), t), "approve_finance", f.ManagerSession);

        var activeRows = await f.Tx("erp", (w, t) => f.Service.StockOperationsAsync(w, 20, 0, false, t), "stock_manage");
        Assert.Equal("approved", Assert.Single(activeRows, r => r.Command.RequestId == reqId).State);

        // Revoking the approver session immediately surfaces approval_stale instead of stale approved
        await f.Run("UPDATE sessions SET \"Revoked\"=true WHERE \"Id\"=@id", ("id", f.ManagerSession));
        var staleRows = await f.Tx("erp", (w, t) => f.Service.StockOperationsAsync(w, 20, 0, false, t), "stock_manage");
        Assert.Equal("approval_stale", Assert.Single(staleRows, r => r.Command.RequestId == reqId).State);

        // Direction filter returns inbound receipts cleanly and rejects unknown directions
        var inbound = await f.Tx("erp", (w, t) => f.Service.MovementsAsync(w, 20, 0, t, "inbound"), "stock_read");
        Assert.NotEmpty(inbound);
        Assert.All(inbound, m => Assert.True(m.QuantityDelta > 0));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Tx("erp", (w, t) => f.Service.MovementsAsync(w, 20, 0, t, "invalid"), "stock_read"));
    }
}
#endif
