#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task M01_Non_expense_shift_obligation_handover_preserves_lineage_fences_duplicates_and_transfers_to_successor_shift()
    {
        await using var f = await Fixture.Create();
        await f.Open();
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@i,@c,@b,'sales','shift.read') ON CONFLICT DO NOTHING", ("i", Id()), ("c", f.Cashier));

        // Park a dine-in draft during shift 1
        var draftId = Id(); var parkSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.ParkOrderDraftAsync(a, new(parkSrc, "m01-ho-park"),
            new(parkSrc, draftId, null, "DineIn", "Table 3", "Ongoing customer tab", new[] { new CartLine(f.Variant, f.Revision, 2) })));

        // Hand over the active ParkedDraft obligation from shift 1
        var hoId = Id(); var hoSrc = Id();
        await f.Call("close", (s, a) => s.RecordShiftObligationHandoverAsync(a, new(hoSrc, "m01-ho-1"),
            new(hoSrc, hoId, f.ShiftId, "ParkedDraft", draftId, "Handing over Table 3 parked tab to evening shift")));

        // Duplicate active PendingAssumption handover for the exact same ParkedDraft is refused by DB unique index!
        var dupSrc = Id();
        await Assert.ThrowsAnyAsync<Exception>(() => f.Call("close", (s, a) => s.RecordShiftObligationHandoverAsync(a, new(dupSrc, "m01-ho-dup"),
            new(dupSrc, Id(), f.ShiftId, "ParkedDraft", draftId, "Duplicate handover attempt"))));

        // Same shift cannot assume its own handed-over obligation
        var sameSrc = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.AssumeShiftObligationHandoverAsync(a, new(sameSrc, "m01-ho-same"),
            new(sameSrc, hoId, f.ShiftId, "Same shift refused"))));

        // Close shift 1 cleanly and open successor shift 2
        var shift1 = f.ShiftId;
        var shVer = await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", shift1));
        var openCentavos = await f.Scalar<long>("SELECT opening_centavos FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", shift1));
        await f.Count(shVer, openCentavos);
        await f.Call("close", (s, a) => s.CloseAsync(a, Request(), new(f.At(shVer + 1), null, "Shift 1 exact close")));

        var shift2 = Id();
        await f.Call("open", (s, a) => s.OpenAsync(a, Request(), new(shift2, f.Drawer, f.Terminal, openCentavos)));

        // Successor shift 2 assumes the handed-over ParkedDraft with original shift/cashier lineage intact
        var assumeSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.AssumeShiftObligationHandoverAsync(a, new(assumeSrc, "m01-ho-assume"),
            new(assumeSrc, hoId, shift2, "Evening shift assumed Table 3 tab")));

        var rows = await f.ReadWork("sales", "shift.read", (s, w, t) => s.ShiftObligationHandoversAsync(w, "Assumed", 20, 0, t));
        var row = Assert.Single(rows);
        Assert.Equal(hoId, row.HandoverId);
        Assert.Equal(shift1, row.OriginShiftId);
        Assert.Equal(f.Cashier, row.OriginCashierId);
        Assert.Equal(shift2, row.SuccessorShiftId);
        Assert.Equal("Assumed", row.State);
    }
}
#endif
