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
}
#endif
