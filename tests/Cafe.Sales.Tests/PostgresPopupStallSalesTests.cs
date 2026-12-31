#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Popup_stall_register_deducts_stall_stock_enforces_curated_menu_and_supports_direct_counter_fulfill()
    {
        await using var f = await Fixture.Create();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'erp','catalog_write')""", ("id", Id()), ("actor", f.Manager));
        await f.Sql("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Coffee','each',true,0); INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Main Bar',true,0)", ("i", f.Stock.ItemId), ("l", f.Stock.LocationId));

        // Ensure Main Store has 10 units @ 1,000 centavos
        var mainQty = await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Stock.LocationId), ("i", f.Stock.ItemId));
        if (mainQty == 0m)
        {
            await f.Sql("UPDATE erp_stock_balance SET quantity=10,value_centavos=1000,version=1 WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Stock.LocationId), ("i", f.Stock.ItemId));
        }

        // Provision a second variant NOT in the Pop-Up curated menu
        var unlistedVariant = Id();
        var unlistedRev = Id();
        await f.Sql(
            "INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@b,@v,@r,'Dine-in Cake',15000,@l,@i,1,true)",
            ("v", unlistedVariant), ("r", unlistedRev), ("l", f.Stock.LocationId), ("i", f.Stock.ItemId));

        // Provision Pop-Up Stall location + DirectCounter register with curated menu = [f.Variant]
        var stallId = Id();
        var stallLocId = Id();
        var popupDrawer = Id();
        var popupTerminal = Id();
        await f.Sql(
            "INSERT INTO erp_location(branch_id,location_id,name,location_kind,active,version) VALUES(@b,@l,'Pop-Up · Weekend Stall','popup_stall',true,0)",
            ("l", stallLocId));
        await f.Sql(
            "INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,5,0,0,500,0)",
            ("l", stallLocId), ("i", f.Stock.ItemId));
        await f.Sql(
            "INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled,label,operating_mode,stock_location_id,fulfillment_style) VALUES(@b,@d,@t,true,'Pop-Up · Weekend Stall','PopUp',@l,'DirectCounter')",
            ("d", popupDrawer), ("t", popupTerminal), ("l", stallLocId));
        await f.Sql(
            "INSERT INTO sales_popup_stall(branch_id,stall_id,name,venue,starts_on,ends_on,status,location_id,drawer_id,terminal_id,menu_variant_ids,notes,created_by,version) VALUES(@b,@s,'Weekend Stall','Park',@d1,@d1,'Active',@l,@dr,@tm,jsonb_build_array(@v::text),'',@actor,0)",
            ("s", stallId), ("d1", f.Day), ("l", stallLocId), ("dr", popupDrawer), ("tm", popupTerminal), ("v", f.Variant), ("actor", f.Manager));

        // Add optional modifier pointing to Main Bar stock; Pop-Up must redirect modifier ingredient deduction to Stall stock!
        var modRev = Id();
        var modGroup = Id();
        var modOpt = Id();
        await f.ConfigureModifiers(new PublishModifiers(
            modRev, f.Variant, modRev, null,
            new[] { new ModifierGroup(modGroup, "Extra", 0, 1, new[] { new ModifierOption(modOpt, "Extra Shot", 2500, new[] { new ModifierIngredient(f.Stock.LocationId, f.Stock.ItemId, 0.5m) }) }) }));

        // Open shift on Pop-Up register
        var popupShiftId = Id();
        var opened = Read<ShiftView>(await f.Call("open", (s, a) => s.OpenAsync(a, Request(), new OpenDrawer(popupShiftId, popupDrawer, popupTerminal, 100000))));
        Custody PopupCustody(long ver) => new(popupShiftId, popupTerminal, opened.Epoch, ver);

        // Unlisted variant is rejected on Pop-Up stall register
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm-cart", (s, a) => s.ConfirmCartAsync(a, Request(), new ConfirmCart(PopupCustody(opened.Version), Id(), new[] { new CartLine(unlistedVariant, unlistedRev, 1) }))));

        // B1: Delivery orders are refused on Pop-Up stall registers (prevents DirectCounter order deadlock)
        var rateRev = Id();
        await f.Sql("INSERT INTO sales_delivery_rate(branch_id,revision_id,description,fee_centavos,enabled) VALUES(@b,@r,'Local',5000,true)", ("r", rateRev));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm-delivery", (s, a) => s.ConfirmDeliveryAsync(a, Request(), new ConfirmDelivery(PopupCustody(opened.Version), Id(), new[] { new CartLine(f.Variant, f.Revision, 1) }, rateRev, "Customer", "09171234567", "123 St"))));

        // Listed variant + optional modifier succeeds and reserves 1.5 units from STALL stock, leaving Main Bar stock untouched!
        var popupSaleId = Id();
        var line = new CartLine(f.Variant, f.Revision, 1)
        {
            ModifierRevisionId = modRev,
            Modifiers = new[] { new ModifierSelection(modGroup, new[] { modOpt }) },
        };
        var sale = Read<SaleView>(await f.Call("confirm-cart", (s, a) => s.ConfirmCartAsync(a, Request(), new ConfirmCart(PopupCustody(opened.Version), popupSaleId, new[] { line }))));
        Assert.Equal(12500, sale.TotalCentavos);
        Assert.Equal(1.5m, await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Stock.ItemId)));
        Assert.Equal(0m, await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Stock.LocationId), ("i", f.Stock.ItemId)));

        // Pay by cash
        var exchangeId = Id();
        var intent = Read<ExchangeView>(await f.Call("cash-intent", (s, a) => s.BeginCashAsync(a, Request(), new CashIntent(PopupCustody(opened.Version), popupSaleId, sale.Version, exchangeId, 12500))));
        var paid = Read<SaleView>(await f.Call("cash-complete", (s, a) => s.CompleteCashAsync(a, Request(), new CompleteCash(PopupCustody(intent.ShiftVersion), popupSaleId, sale.Version, exchangeId))));

        // DirectCounter 1-tap Fulfill directly from Confirmed (skipping KitchenAck / Prepare / Ready) succeeds & consumes Stall stock!
        var fulfilled = Read<SaleView>(await f.Call("fulfill", (s, a) => s.FulfillAsync(a, Request(), new KitchenStep(popupSaleId, paid.Version))));
        Assert.Equal("Fulfilled", fulfilled.State);
        Assert.Equal(3.5m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Stock.ItemId)));
        Assert.Equal(0m, await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", stallLocId), ("i", f.Stock.ItemId)));
        Assert.Equal(10m, await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l AND item_id=@i", ("l", f.Stock.LocationId), ("i", f.Stock.ItemId)));
        Assert.Equal(150m, await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a", ("a", f.Cogs)));

        // Close Pop-Up shift cleanly (expected cash = 100000 float + 12500 sale = 112500)
        var afterPayVer = await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", popupShiftId));
        await f.Call("count", (s, a) => s.CountAsync(a, Request(), new BlindCount(PopupCustody(afterPayVer), 112500)));
        var afterCountVer = await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", popupShiftId));
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new CloseDrawer(PopupCustody(afterCountVer), null, "End of pop-up shift")));
        Assert.Equal("Closed", await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", popupShiftId)));

        // Verify a normal Store register STILL refuses direct Confirmed -> Fulfilled (must go through Kitchen Ready)
        await f.Open();
        await f.Confirm();
        await f.Intent();
        var storePaid = Read<SaleView>(await f.Complete(Request()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("fulfill", (s, a) => s.FulfillAsync(a, Request(), new KitchenStep(f.SaleId, storePaid.Version))));
    }
}
#endif
