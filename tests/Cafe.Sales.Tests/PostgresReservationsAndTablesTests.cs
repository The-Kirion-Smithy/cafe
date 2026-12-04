#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System;
using System.Threading.Tasks;
using Cafe.Api.Modules.Sales;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Cafe_reservations_table_workspace_order_transfers_and_bill_splitting()
    {
        await using var f = await Fixture.Create();
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@i1,@m,@b,'sales','booking-revise'),(@i2,@m,@b,'sales','booking-reserve')",
            ("i1", Id()), ("i2", Id()), ("m", f.Manager));

        // R04-D31: Simple table workspace (Available -> Reserved -> Occupied -> AwaitingCleaning -> Available)
        var t1 = Id(); var t2 = Id();
        var s1 = Id();
        await f.Call("booking-revise", (s, a) => s.SaveCafeTableAsync(a, new(s1, "tbl-1"), new(s1, t1, null, "Table 1", 4)), f.Manager);
        var s2 = Id();
        await f.Call("booking-revise", (s, a) => s.SaveCafeTableAsync(a, new(s2, "tbl-2"), new(s2, t2, null, "Table 2", 6)), f.Manager);

        // R04-D30 & R04-D32: Create practical cafe reservation assigned to Table 1 -> Table 1 becomes Reserved
        var resId = Id(); var rSrc = Id();
        await f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(rSrc, "res-1"),
            new(rSrc, resId, "Maria Santos", "0917-555-0101", DateTimeOffset.UtcNow.AddHours(2), 3, t1, null, "Confirmed", "Window seat")), f.Manager);
        Assert.Equal("Reserved", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t1)));

        // Over-capacity reservation on Table 1 (4 seats) is refused
        var badResSrc = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(badResSrc, "res-bad"),
            new(badResSrc, Id(), "Big Group", "0917-555-0102", DateTimeOffset.UtcNow.AddHours(3), 5, t1)), f.Manager));

        // Seat reservation -> Table 1 becomes Occupied
        var seatSrc = Id();
        await f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(seatSrc, "res-seat"),
            new(seatSrc, resId, 0, "Seated")), f.Manager);
        Assert.Equal("Occupied", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t1)));

        // Park dine-in order draft with 3 lattes and bind to Table 1
        var draftId = Id(); var parkSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.ParkOrderDraftAsync(a, new(parkSrc, "park-1"),
            new(parkSrc, draftId, null, "DineIn", "Table 1", "Birthday table", new[] { new CartLine(f.Variant, f.Revision, 3) })));
        var bindSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.UpdateTableStatusAsync(a, new(bindSrc, "bind-1"),
            new(bindSrc, t1, 2, "Occupied", draftId)));

        // R04-D31: Transfer order & seated reservation from Table 1 -> Table 2 (Table 1 -> AwaitingCleaning, Table 2 -> Occupied)
        var xferSrc = Id(); var xferId = Id();
        await f.Call("confirm-cart", (s, a) => s.TransferTableOrderAsync(a, new(xferSrc, "xfer-1"),
            new(xferSrc, xferId, t1, 3, t2, 0, "AwaitingCleaning", "Guests moved to larger table")));
        Assert.Equal("AwaitingCleaning", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t1)));
        Assert.Equal("Occupied", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t2)));
        Assert.Equal("Table 2", await f.Scalar<string>("SELECT table_label FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id", ("id", draftId)));

        // R04-D31: Bill splitting — mismatched split quantity is refused; exact 2+1 split creates 2 parked child drafts and closes parent
        var badSplitSrc = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.SplitOrderDraftAsync(a, new(badSplitSrc, "split-bad"),
            new(badSplitSrc, Id(), draftId, 1, new[]
            {
                new SplitDraftPart(Id(), "Guest A", new[] { new CartLine(f.Variant, f.Revision, 2) }),
                new SplitDraftPart(Id(), "Guest B", new[] { new CartLine(f.Variant, f.Revision, 2) })
            }))));

        var child1 = Id(); var child2 = Id(); var splitSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.SplitOrderDraftAsync(a, new(splitSrc, "split-ok"),
            new(splitSrc, Id(), draftId, 1, new[]
            {
                new SplitDraftPart(child1, "Guest A", new[] { new CartLine(f.Variant, f.Revision, 2) }),
                new SplitDraftPart(child2, "Guest B", new[] { new CartLine(f.Variant, f.Revision, 1) })
            })));
        Assert.Equal("Resumed", await f.Scalar<string>("SELECT state FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id", ("id", draftId)));
        Assert.Equal("Parked", await f.Scalar<string>("SELECT state FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id", ("id", child1)));
        Assert.Equal("Parked", await f.Scalar<string>("SELECT state FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id", ("id", child2)));

        // R04-D32: Cancellation requires documented reason; documented cancellation frees reserved table back to Available
        var t1CleanSrc = Id();
        await f.Call("confirm-cart", (s, a) => s.UpdateTableStatusAsync(a, new(t1CleanSrc, "clean-1"), new(t1CleanSrc, t1, 4, "Available")));
        var res2 = Id(); var r2Src = Id();
        await f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(r2Src, "res-2"),
            new(r2Src, res2, "Jose Reyes", "0917-555-0199", DateTimeOffset.UtcNow.AddHours(4), 2, t1, null, "Confirmed")), f.Manager);
        Assert.Equal("Reserved", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t1)));

        var badCancelSrc = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(badCancelSrc, "cancel-bad"),
            new(badCancelSrc, res2, 0, "Cancelled", CancellationReason: null)), f.Manager));

        var okCancelSrc = Id();
        await f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(okCancelSrc, "cancel-ok"),
            new(okCancelSrc, res2, 0, "Cancelled", CancellationReason: "Guest rescheduled to next week")), f.Manager);
        Assert.Equal("Available", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t1)));
    }
}
#endif
