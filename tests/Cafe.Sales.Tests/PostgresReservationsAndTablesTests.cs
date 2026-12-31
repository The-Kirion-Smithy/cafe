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

        // An unassigned Counter draft has no table row to clear, but still splits atomically.
        var counterDraft = Id(); var counterSource = Id();
        await f.Call("confirm-cart", (s, a) => s.ParkOrderDraftAsync(a, new(counterSource, "counter-park"),
            new(counterSource, counterDraft, null, "Counter", null, null, new[] { new CartLine(f.Variant, f.Revision, 3) })));
        var counterChildA = Id(); var counterChildB = Id(); var counterSplitSource = Id(); var counterSplitId = Id();
        var counterSplit = new SplitOrderDraft(counterSplitSource, counterSplitId, counterDraft, 0, new[]
        {
            new SplitDraftPart(counterChildA, "First", new[] { new CartLine(f.Variant, f.Revision, 2) }),
            new SplitDraftPart(counterChildB, "Second", new[] { new CartLine(f.Variant, f.Revision, 1) })
        });
        await f.Call("confirm-cart", (s, a) => s.SplitOrderDraftAsync(a, new(counterSplitSource, "counter-split"), counterSplit));
        await f.Call("confirm-cart", (s, a) => s.SplitOrderDraftAsync(a, new(counterSplitSource, "counter-split"), counterSplit));
        Assert.Equal("Resumed", await f.Scalar<string>("SELECT state FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id", ("id", counterDraft)));
        Assert.Equal(1L, await f.Scalar<long>("SELECT count(*) FROM sales_draft_split_log WHERE branch_id=@b AND split_id=@id", ("id", counterSplitId)));
        Assert.Equal(2L, await f.Scalar<long>("SELECT count(*) FROM sales_order_draft WHERE branch_id=@b AND draft_id IN (@first,@second)", ("first", counterChildA), ("second", counterChildB)));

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

    [Fact]
    public async Task M01_P0B_01_and_02_refuse_unrelated_reservation_overwrite_and_linked_booking_cancellation_with_deposits_or_stock()
    {
        await using var f = await Fixture.Create();
        await f.Open();
        await f.Sql("INSERT INTO branch_grants(\"Id\",\"ActorId\",\"BranchId\",\"Feature\",\"Action\") VALUES(@i1,@m,@b,'sales','booking-revise'),(@i2,@m,@b,'sales','booking-reserve'),(@i3,@m,@b,'sales','booking-resource-save'),(@i4,@m,@b,'sales','booking-cancel'),(@i5,@m,@b,'sales','menu.read'),(@i6,@m,@b,'erp','settle_document'),(@i7,@c,@b,'erp','approve_finance') ON CONFLICT DO NOTHING",
            ("i1", Id()), ("i2", Id()), ("i3", Id()), ("i4", Id()), ("i5", Id()), ("i6", Id()), ("i7", Id()), ("m", f.Manager), ("c", f.Cashier));

        var t1 = Id(); var t2 = Id();
        var s1 = Id(); await f.Call("booking-revise", (s, a) => s.SaveCafeTableAsync(a, new(s1, "m01-t1"), new(s1, t1, null, "M01-T1", 4)), f.Manager);
        var s2 = Id(); await f.Call("booking-revise", (s, a) => s.SaveCafeTableAsync(a, new(s2, "m01-t2"), new(s2, t2, null, "M01-T2", 4)), f.Manager);

        // Seat ResA on Table 1 and confirm unrelated ResB on Table 2
        var resA = Id(); var rASrc = Id();
        await f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(rASrc, "m01-ra"),
            new(rASrc, resA, "Guest A", "0917-000-0001", DateTimeOffset.UtcNow.AddHours(1), 2, t1, null, "Confirmed")), f.Manager);
        var seatASrc = Id();
        await f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(seatASrc, "m01-ra-seat"),
            new(seatASrc, resA, 0, "Seated")), f.Manager);

        var resB = Id(); var rBSrc = Id();
        await f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(rBSrc, "m01-rb"),
            new(rBSrc, resB, "Guest B", "0917-000-0002", DateTimeOffset.UtcNow.AddHours(2), 2, t2, null, "Confirmed")), f.Manager);
        Assert.Equal("Reserved", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t2)));

        // M01-P0B-01: Transferring Table 1 onto Table 2 (Reserved for unrelated ResB) MUST be refused!
        var badXfer = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("confirm-cart", (s, a) => s.TransferTableOrderAsync(a, new(badXfer, "m01-bad-xfer"),
            new(badXfer, Id(), t1, 2, t2, 1, "Available", "Should not overwrite Guest B"))));
        Assert.Equal(resB, await f.Scalar<Guid>("SELECT active_reservation_id FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t2)));

        // M01-P0B-02: Linked booking with undisposed deposit & committed stock blocks reservation cancellation until resolved
        var t3 = Id(); var s3 = Id();
        await f.Call("booking-revise", (s, a) => s.SaveCafeTableAsync(a, new(s3, "m01-t3"), new(s3, t3, null, "M01-T3", 6)), f.Manager);
        var venueId = Id();
        await f.Call("booking-resource-save", (s, a) => s.SaveBookingResourceAsync(a, new(Id(), "m01-res-v"), new(venueId, null, "Event Hall", "Event", 20, true)), f.Manager);
        var bookingId = Id(); var starts = DateTimeOffset.UtcNow.AddDays(2); var ends = starts.AddHours(3);
        await f.Call("booking-reserve", (s, a) => s.ReserveBookingAsync(a, new(Id(), "m01-bk"),
            new(bookingId, venueId, 0, "Event", "Event Host", "0917-555-8888", starts, ends, 4, "Main Hall", "Deposit event")), f.Manager);

        // Seed booking_deposit_receive & booking_deposit_refund posting maps and record deposit + stock commitment
        var depAcc = Id();
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'2100-DEP',true,'liability')", ("id", depAcc));
        await f.Sql("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,'booking_deposit_receive',(SELECT debit_account_id FROM erp_posting_map WHERE branch_id=@b AND posting_type='tender_cash'),@dep,true),(@b,'booking_deposit_refund',@dep,(SELECT debit_account_id FROM erp_posting_map WHERE branch_id=@b AND posting_type='tender_cash'),true) ON CONFLICT DO NOTHING", ("dep", depAcc));
        var day = await f.Scalar<DateOnly>("SELECT business_date FROM sales_shift WHERE branch_id=@b AND shift_id=@s", ("s", f.ShiftId));

        var depId = Id(); var depSrc = Id();
        await f.Call("booking-reserve", (s, a) => s.RecordBookingDepositAsync(a, new(depSrc, "m01-dep"),
            new(depSrc, depId, bookingId, 5000, "Cash", "OR-DEP-M01", day)), f.Manager);

        var bVer1 = await f.Scalar<long>("SELECT version FROM sales_booking WHERE branch_id=@b AND booking_id=@id", ("id", bookingId));
        var commitId = Id(); var cSrc = Id();
        await f.Call("booking-reserve", (s, a) => s.CommitBookingStockAsync(a, new(cSrc, "m01-stk"),
            new(cSrc, bookingId, bVer1, commitId, f.Variant, f.Revision, 2)), f.Manager);

        var linkedRes = Id(); var lrSrc = Id();
        await f.Call("booking-reserve", (s, a) => s.CreateCafeReservationAsync(a, new(lrSrc, "m01-lres"),
            new(lrSrc, linkedRes, "Event Host", "0917-555-8888", starts, 4, t3, bookingId, "Confirmed")), f.Manager);

        // Refused while deposit is held and stock is committed
        var blockedCancel = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(blockedCancel, "m01-lres-cancel-1"),
            new(blockedCancel, linkedRes, 0, "Cancelled", CancellationReason: "Host cancelled")), f.Manager));

        // Release stock, cancel booking
        var bVer2 = await f.Scalar<long>("SELECT version FROM sales_booking WHERE branch_id=@b AND booking_id=@id", ("id", bookingId));
        var relSrc = Id();
        await f.Call("booking-revise", (s, a) => s.ReleaseBookingStockAsync(a, new(relSrc, "m01-rel"),
            new(relSrc, bookingId, bVer2, "Event cancelled")), f.Manager);
        var bVer3 = await f.Scalar<long>("SELECT version FROM sales_booking WHERE branch_id=@b AND booking_id=@id", ("id", bookingId));
        await f.Call("booking-cancel", (s, a) => s.CancelBookingAsync(a, new(Id(), "m01-cb"),
            new(bookingId, bVer3, "Host cancelled")), f.Manager);

        // Still blocked until deposit is refunded!
        var blockedCancel2 = Id();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(blockedCancel2, "m01-lres-cancel-2"),
            new(blockedCancel2, linkedRes, 0, "Cancelled", CancellationReason: "Deposit still held")), f.Manager));

        var refSrc = Id();
        await f.Exec("erp", "approve_finance", (s, a) => s.RefundBookingDepositAsync(a, new(refSrc, "m01-ref"),
            new(refSrc, Id(), depId, bookingId, day, "REF-M01", "Deposit refunded on cancel")), f.Cashier);

        // Now linked reservation cancellation succeeds cleanly and releases table t3!
        var okLinkedCancel = Id();
        await f.Call("booking-revise", (s, a) => s.UpdateCafeReservationAsync(a, new(okLinkedCancel, "m01-lres-cancel-ok"),
            new(okLinkedCancel, linkedRes, 0, "Cancelled", CancellationReason: "Deposit refunded and stock released")), f.Manager);
        Assert.Equal("Available", await f.Scalar<string>("SELECT status FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id", ("id", t3)));
    }
}
#endif
