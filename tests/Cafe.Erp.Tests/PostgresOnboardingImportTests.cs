#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task M01_Onboarding_csv_import_dry_run_duplicate_resolution_and_idempotent_commit()
    {
        await using var f = await Fixture.Create();

        // 1. Dry-run catches invalid base_unit & intra-file duplicate before any write
        var badCsv = """
            name,base_unit,active
            Benguet Espresso Beans,g,true
            Oat Milk 1L,liters,true
            Benguet Espresso Beans,g,true
            """;
        var badPreview = await f.Tx("erp", (w, t) => f.Service.OnboardingImportDryRunAsync(w, new("Items", badCsv), t), "stock_setup");
        Assert.Equal(3, badPreview.TotalRows);
        Assert.Equal(1, badPreview.NewRows);
        Assert.Equal(1, badPreview.DuplicateRows);
        Assert.Equal(1, badPreview.ErrorRows);

        var badBatch = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(badBatch, badBatch, "Items", badCsv, "Skip", "Should fail on validation error"), t), "stock_setup"));

        // 2. Valid Locations + Items + Parties CSV commit persists exact rows
        var locCsv = """
            name,active
            Bar Counter,true
            Dry Pantry,true
            """;
        var locBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(locBatch, locBatch, "Locations", locCsv, "Reject", "Initial branch locations"), t), "stock_setup");
        Assert.Equal(2L, await f.Scalar<long>("SELECT count(*) FROM erp_location WHERE branch_id=@b AND name IN ('Bar Counter','Dry Pantry')"));

        // 3. Re-importing overlapping Locations with Reject is refused; with Skip inserts only the new location
        var locCsv2 = """
            name,active
            Bar Counter,true
            Cold Storage,true
            """;
        var preview2 = await f.Tx("erp", (w, t) => f.Service.OnboardingImportDryRunAsync(w, new("Locations", locCsv2), t), "stock_setup");
        Assert.Equal(1, preview2.DuplicateRows);
        Assert.Equal(1, preview2.NewRows);

        var rejectBatch = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(rejectBatch, rejectBatch, "Locations", locCsv2, "Reject", "Reject duplicate"), t), "stock_setup"));

        var skipBatch = Id();
        await f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(skipBatch, skipBatch, "Locations", locCsv2, "Skip", "Skip existing, insert Cold Storage"), t), "stock_setup");
        Assert.Equal(3L, await f.Scalar<long>("SELECT count(*) FROM erp_location WHERE branch_id=@b AND name IN ('Bar Counter','Dry Pantry','Cold Storage')"));

        // 4. Parties CSV with Update strategy upgrades existing Supplier to also be Customer without removing supplier role
        var partyCsv1 = """
            name,supplier,customer,active
            Cordillera Roasters,true,false,true
            """;
        var pBatch1 = Id();
        await f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(pBatch1, pBatch1, "Parties", partyCsv1, "Reject", "Initial supplier"), t), "party_write");
        var partyCsv2 = """
            name,supplier,customer,active
            Cordillera Roasters,false,true,true
            """;
        var pBatch2 = Id();
        await f.Tx("erp", (w, t) => f.Service.OnboardingImportCommitAsync(w, new(pBatch2, pBatch2, "Parties", partyCsv2, "Update", "Add customer role while preserving supplier"), t), "party_write");
        Assert.True(await f.Scalar<bool>("SELECT supplier AND customer FROM erp_party WHERE branch_id=@b AND name='Cordillera Roasters'"));
    }
}
#endif
