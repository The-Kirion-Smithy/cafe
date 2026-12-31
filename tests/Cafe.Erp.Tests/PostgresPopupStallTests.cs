#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Popup_stall_lifecycle_transfers_from_main_returns_leftovers_writes_off_waste_and_reconciles_ledger()
    {
        await using var f = await Fixture.Create();
        await NamedStock(f, true);
        await MapStockLoss(f);
        // Receive 100 units @ 5,000 centavos (50 centavos/unit) into Main Store stockroom
        await f.Receive(new(Id(), f.Key, 100m, 5000, 0, Day));

        var stallId = Id();
        var stallLocId = Id();
        var drawerId = Id();
        var terminalId = Id();
        var createCmd = new CreatePopupStall(
            Id(),
            stallId,
            stallLocId,
            drawerId,
            terminalId,
            "BGC Weekend Market",
            "BGC High Street",
            Day,
            Day.AddDays(1),
            "DirectCounter",
            150000,
            null,
            "Weekend coffee stall");

        var created = await f.Tx("erp", (w, t) => f.Service.CreatePopupStallAsync(w, createCmd, t), "stock_setup");
        Assert.NotNull(created);
        Assert.Equal("Active", await f.Scalar<string>("SELECT status FROM sales_popup_stall WHERE branch_id=@b AND stall_id=@s", ("s", stallId)));
        Assert.Equal("popup_stall", await f.Scalar<string>("SELECT location_kind FROM erp_location WHERE branch_id=@b AND location_id=@l", ("l", stallLocId)));
        Assert.Equal("PopUp", await f.Scalar<string>("SELECT operating_mode FROM sales_register WHERE branch_id=@b AND drawer_id=@d", ("d", drawerId)));
        Assert.Equal("DirectCounter", await f.Scalar<string>("SELECT fulfillment_style FROM sales_register WHERE branch_id=@b AND drawer_id=@d", ("d", drawerId)));
        Assert.Equal(stallLocId, await f.Scalar<Guid>("SELECT stock_location_id FROM sales_register WHERE branch_id=@b AND drawer_id=@d", ("d", drawerId)));

        // Idempotent replay does not duplicate
        var replayedCreate = await f.Tx("erp", (w, t) => f.Service.CreatePopupStallAsync(w, createCmd, t), "stock_setup");
        Assert.NotNull(replayedCreate);
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM sales_popup_stall WHERE branch_id=@b AND stall_id=@s", ("s", stallId)));

        // Exceeding main stock fails closed with zero mutation
        var overLoad = new LoadPopupStallStock(Id(), Id(), stallId, f.Key.LocationId, Day, new[] { new PopupStockLine(f.Key.ItemId, 150m) }, "Over-load attempt");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Tx("erp", (w, t) => f.Service.LoadPopupStallStockAsync(w, overLoad, t), "stock_manage"));
        Assert.Equal(100m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Key.LocationId), ("i", f.Key.ItemId)));

        // Load 40 units from Main -> Stall (value 2,000 centavos)
        var loadTransferId = Id();
        var loadCmd = new LoadPopupStallStock(Id(), loadTransferId, stallId, f.Key.LocationId, Day, new[] { new PopupStockLine(f.Key.ItemId, 40m) }, "Initial stall load");
        var loaded = await f.Tx("erp", (w, t) => f.Service.LoadPopupStallStockAsync(w, loadCmd, t), "stock_manage");
        Assert.Equal(2000L, loaded.CostCentavos);
        Assert.Equal(60m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Key.LocationId), ("i", f.Key.ItemId)));
        Assert.Equal(3000L, await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Key.LocationId), ("i", f.Key.ItemId)));
        Assert.Equal(40m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Key.ItemId)));
        Assert.Equal(2000L, await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Key.ItemId)));

        // Cannot close stall while stock remains on hand
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Tx("erp", (w, t) => f.Service.ClosePopupStallAsync(w, new ClosePopupStall(Id(), stallId, 0, "Premature close"), t), "stock_manage"));

        // Teardown: return 30 units to Main + write off 10 units as spoilage waste
        var returnTransferId = Id();
        var returnCmd = new ReturnPopupStallStock(
            Id(),
            returnTransferId,
            stallId,
            f.Key.LocationId,
            Day,
            new[] { new PopupReturnLine(f.Key.ItemId, 30m, 10m) },
            "End of pop-up event teardown");
        var returned = await f.Tx("erp", (w, t) => f.Service.ReturnPopupStallStockAsync(w, returnCmd, t), "stock_manage");
        Assert.Equal(2000L, returned.CostCentavos); // 1500 transfer + 500 waste
        Assert.Equal(90m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Key.LocationId), ("i", f.Key.ItemId)));
        Assert.Equal(4500L, await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Key.LocationId), ("i", f.Key.ItemId)));
        Assert.Equal(0m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Key.ItemId)));

        // Summary reflects spoilage waste & transfer log
        var summary = await f.Tx("erp", (w, t) => f.Service.PopupStallSummaryAsync(w, stallId, t), "stock_read");
        Assert.Equal(500L, summary.SpoilageWasteCentavos);
        Assert.Equal(2, summary.Transfers.Count);

        // Close stall cleanly now that stock is 0 and no open shifts exist
        await f.Tx("erp", (w, t) => f.Service.ClosePopupStallAsync(w, new ClosePopupStall(Id(), stallId, 0, "Event complete"), t), "stock_manage");
        Assert.Equal("Closed", await f.Scalar<string>("SELECT status FROM sales_popup_stall WHERE branch_id=@b AND stall_id=@s", ("s", stallId)));
        Assert.False(await f.Scalar<bool>("SELECT enabled FROM sales_register WHERE branch_id=@b AND drawer_id=@d", ("d", drawerId)));
        Assert.False(await f.Scalar<bool>("SELECT active FROM erp_location WHERE branch_id=@b AND location_id=@l", ("l", stallLocId)));

        // General Ledger inventory balance matches physical stock value (4,500 centavos) and COGS/waste is 500 centavos
        Assert.Equal(4500m, await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", f.Inventory)));
        Assert.Equal(500m, await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", f.Cogs)));

        // Ledger reconciliation verifies zero historical stock journal mismatches
        var recon = await f.Tx("erp", (w, t) => f.Service.LedgerReconciliationAsync(w, t), "journal_read");
        Assert.Equal(0, recon.HistoricalStockJournalMismatchCount);
        Assert.Equal(0m, recon.StockMovementDifferenceCentavos);
        Assert.Equal("matched", recon.InventoryStatus);
    }
}
#endif
