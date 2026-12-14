using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// R04-D31: Simple cafe table workspace, order transfers & bill splitting (no floor-plan designer)
public sealed record SaveCafeTable(Guid SourceId, Guid TableId, long? ExpectedVersion, string Label, int Seats, bool Enabled = true);
public sealed record UpdateTableStatus(Guid SourceId, Guid TableId, long ExpectedVersion, string Status, Guid? ActiveDraftId = null);
public sealed record TransferTableOrder(
    Guid SourceId, Guid TransferId, Guid FromTableId, long ExpectedFromVersion,
    Guid ToTableId, long ExpectedToVersion, string FromNextStatus, string Reason);
public sealed record SplitDraftPart(Guid ChildDraftId, string? LabelSuffix, IReadOnlyList<CartLine> Lines);
public sealed record SplitOrderDraft(Guid SourceId, Guid SplitId, Guid ParentDraftId, long ExpectedParentVersion, IReadOnlyList<SplitDraftPart> Parts);
public sealed record CafeTableRow(
    Guid TableId, string Label, int Seats, string Status, Guid? ActiveDraftId, Guid? ActiveReservationId,
    bool Enabled, long Version, DateTimeOffset UpdatedAt);

// R04-D30 & R04-D32: Practical cafe reservations linked to tables, advance bookings, deposits & POS conversion
public sealed record CreateCafeReservation(
    Guid SourceId, Guid ReservationId, string CustomerName, string ContactInfo,
    DateTimeOffset ReservedFor, int GuestCount, Guid? TableId = null, Guid? BookingId = null,
    string InitialStatus = "Confirmed", string? Notes = null);
public sealed record UpdateCafeReservation(
    Guid SourceId, Guid ReservationId, long ExpectedVersion, string NextStatus,
    Guid? TableId = null, Guid? BookingId = null, string? CancellationReason = null, string? Notes = null);
public sealed record CafeReservationRow(
    Guid ReservationId, string CustomerName, string ContactInfo, DateTimeOffset ReservedFor,
    int GuestCount, Guid? TableId, string? TableLabel, Guid? BookingId, string Status,
    string? Notes, string? CancellationReason, long Version, DateTimeOffset UpdatedAt);

public sealed partial class SalesTransactions
{
    public Task<MutationOutcome> SaveCafeTableAsync(BranchScope scope, SalesRequest r, SaveCafeTable c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action is not ("register.manage" or "booking-revise")) throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("cafe-table-save", r.Key, Id(r.SourceId), Id(c.TableId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact table source required");
            Must(c.Seats is >= 1 and <= 50, "Table seats must be 1–50");
            var label = Bounded(c.Label, 40);
            var s = new Sql(w, t);
            long nextVersion;
            if (c.ExpectedVersion is null)
            {
                await s.Change("""
                    INSERT INTO sales_cafe_table(branch_id,table_id,label,seats,status,enabled,version,updated_by)
                    VALUES(@b,@id,@label,@seats,'Available',@enabled,0,@actor)
                    """, ("id", c.TableId), ("label", label), ("seats", c.Seats), ("enabled", c.Enabled), ("actor", s.Actor));
                nextVersion = 0;
            }
            else
            {
                await s.Change("""
                    UPDATE sales_cafe_table SET label=@label,seats=@seats,enabled=@enabled,version=version+1,updated_by=@actor,updated_at=clock_timestamp()
                    WHERE branch_id=@b AND table_id=@id AND version=@v
                    """, ("id", c.TableId), ("label", label), ("seats", c.Seats), ("enabled", c.Enabled), ("actor", s.Actor), ("v", c.ExpectedVersion.Value));
                nextVersion = checked(c.ExpectedVersion.Value + 1);
            }
            w.AppendAudit("sales.cafe-table-save", c.TableId.ToString("D"), $"Cafe table {label} ({c.Seats} seats)", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.TableId, label, c.Seats, c.Enabled, version = nextVersion }, Json);
        }, ct);
    }

    public Task<MutationOutcome> UpdateTableStatusAsync(BranchScope scope, SalesRequest r, UpdateTableStatus c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action is not ("confirm-cart" or "booking-revise")) throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("cafe-table-status", r.Key, Id(r.SourceId), Id(c.TableId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact table status source required");
            Must(c.Status is "Available" or "Reserved" or "Occupied" or "AwaitingCleaning", "Valid table status required");
            var s = new Sql(w, t);
            var tbl = await s.One("SELECT label, enabled FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id AND version=@v FOR UPDATE",
                x => (Label: x.GetString(0), Enabled: x.GetBoolean(1)), ("id", c.TableId), ("v", c.ExpectedVersion));
            Must(tbl.Enabled || c.Status == "Available", "Disabled table cannot be occupied or reserved");
            if (c.ActiveDraftId is Guid did)
            {
                Must(c.Status == "Occupied", "Active order draft requires Occupied table status");
                await s.One("SELECT draft_id FROM sales_order_draft WHERE branch_id=@b AND draft_id=@did AND state='Parked' FOR UPDATE",
                    x => x.GetGuid(0), ("did", did));
                await s.Change("UPDATE sales_order_draft SET table_label=@lbl, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND draft_id=@did AND state='Parked'",
                    ("lbl", tbl.Label), ("actor", s.Actor), ("did", did));
            }
            var clearRes = c.Status is "Available" or "AwaitingCleaning";
            await s.Change($"""
                UPDATE sales_cafe_table
                SET status=@st, active_draft_id=@did, {(clearRes ? "active_reservation_id=NULL," : "")} version=version+1, updated_by=@actor, updated_at=clock_timestamp()
                WHERE branch_id=@b AND table_id=@id AND version=@v
                """, ("st", c.Status), ("did", c.ActiveDraftId), ("actor", s.Actor), ("id", c.TableId), ("v", c.ExpectedVersion));
            w.AppendAudit("sales.cafe-table-status", c.TableId.ToString("D"), $"Table {tbl.Label} -> {c.Status}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.TableId, status = c.Status, c.ActiveDraftId, version = checked(c.ExpectedVersion + 1) }, Json);
        }, ct);
    }

    public Task<MutationOutcome> TransferTableOrderAsync(BranchScope scope, SalesRequest r, TransferTableOrder c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action != "confirm-cart") throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("cafe-table-transfer", r.Key, Id(r.SourceId), Id(c.TransferId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId && c.FromTableId != c.ToTableId, "Valid distinct source and destination tables required");
            Must(c.FromNextStatus is "Available" or "AwaitingCleaning", "Origin table must transition to Available or AwaitingCleaning");
            var reason = Bounded(c.Reason, 300);
            var s = new Sql(w, t);

            // Lock tables in deterministic UUID order to prevent deadlocks
            var ordered = new[] { Id(c.FromTableId), Id(c.ToTableId) }.OrderBy(x => x).ToArray();
            foreach (var tid in ordered)
                await s.One("SELECT table_id FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id FOR UPDATE", x => x.GetGuid(0), ("id", tid));

            var from = await s.One("SELECT label, status, active_draft_id, active_reservation_id, version FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id",
                x => (Label: x.GetString(0), Status: x.GetString(1), DraftId: x.IsDBNull(2) ? (Guid?)null : x.GetGuid(2), ResId: x.IsDBNull(3) ? (Guid?)null : x.GetGuid(3), Version: x.GetInt64(4)),
                ("id", c.FromTableId));
            var to = await s.One("SELECT label, status, active_draft_id, active_reservation_id, enabled, version FROM sales_cafe_table WHERE branch_id=@b AND table_id=@id",
                x => (Label: x.GetString(0), Status: x.GetString(1), DraftId: x.IsDBNull(2) ? (Guid?)null : x.GetGuid(2), ActiveRes: x.IsDBNull(3) ? (Guid?)null : x.GetGuid(3), Enabled: x.GetBoolean(4), Version: x.GetInt64(5)),
                ("id", c.ToTableId));

            Must(from.Version == c.ExpectedFromVersion && to.Version == c.ExpectedToVersion, "Table version conflict");
            Must(from.Status == "Occupied" && (from.DraftId is not null || from.ResId is not null), "Origin table must be occupied with an active order or reservation");
            Must(to.Enabled && to.DraftId is null && ((to.Status == "Available" && to.ActiveRes is null) || (to.Status == "Reserved" && from.ResId is not null && to.ActiveRes == from.ResId)),
                "Destination table must be enabled, unoccupied, and free of unrelated active reservations");

            await s.Change("UPDATE sales_cafe_table SET status=@st, active_draft_id=NULL, active_reservation_id=NULL, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@id AND version=@v",
                ("st", c.FromNextStatus), ("actor", s.Actor), ("id", c.FromTableId), ("v", c.ExpectedFromVersion));
            await s.Change("UPDATE sales_cafe_table SET status='Occupied', active_draft_id=@did, active_reservation_id=@rid, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@id AND version=@v",
                ("did", from.DraftId), ("rid", from.ResId), ("actor", s.Actor), ("id", c.ToTableId), ("v", c.ExpectedToVersion));

            if (from.DraftId is Guid draftId)
                await s.Change("UPDATE sales_order_draft SET table_label=@lbl, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND draft_id=@did AND state='Parked'",
                    ("lbl", to.Label), ("actor", s.Actor), ("did", draftId));
            if (from.ResId is Guid resId)
                await s.Change("UPDATE sales_cafe_reservation SET table_id=@to, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND reservation_id=@rid",
                    ("to", c.ToTableId), ("actor", s.Actor), ("rid", resId));

            await s.Change("""
                INSERT INTO sales_table_transfer_log(branch_id,transfer_id,from_table_id,to_table_id,draft_id,reservation_id,reason,actor,source_id)
                VALUES(@b,@tid,@from,@to,@did,@rid,@reason,@actor,@source)
                """, ("tid", c.TransferId), ("from", c.FromTableId), ("to", c.ToTableId), ("did", from.DraftId), ("rid", from.ResId), ("reason", reason), ("actor", s.Actor), ("source", c.SourceId));
            w.AppendAudit("sales.cafe-table-transfer", c.TransferId.ToString("D"), $"Transferred {from.Label} -> {to.Label}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.TransferId, c.FromTableId, c.ToTableId, draftId = from.DraftId, fromVersion = checked(c.ExpectedFromVersion + 1), toVersion = checked(c.ExpectedToVersion + 1) }, Json);
        }, ct);
    }

    public Task<MutationOutcome> SplitOrderDraftAsync(BranchScope scope, SalesRequest r, SplitOrderDraft c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action != "confirm-cart") throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("order-draft-split", r.Key, Id(r.SourceId), Id(c.SplitId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact split source required");
            Id(c.ParentDraftId);
            Must(c.Parts is not null && c.Parts.Count is >= 2 and <= 10, "Bill split requires 2–10 child parts");
            var parts = c.Parts!;
            var childIds = parts.Select(p => Id(p.ChildDraftId)).ToArray();
            Must(childIds.Distinct().Count() == childIds.Length && !childIds.Contains(c.ParentDraftId), "Distinct child draft IDs required");
            foreach (var p in parts)
                Must(p.Lines is not null && p.Lines.Count is >= 1 and <= 100 && p.Lines.All(x => x is not null && x.Quantity is >= 1 and <= 10000), "Each split part requires 1–100 valid lines");

            var s = new Sql(w, t);
            var parent = await s.One("SELECT channel, table_label, notes, lines_json::text, version FROM sales_order_draft WHERE branch_id=@b AND draft_id=@id AND state='Parked' FOR UPDATE",
                x => (Channel: x.GetString(0), TableLabel: x.IsDBNull(1) ? null : x.GetString(1), Notes: x.IsDBNull(2) ? null : x.GetString(2), LinesJson: x.GetString(3), Version: x.GetInt64(4)),
                ("id", c.ParentDraftId));
            Must(parent.Version == c.ExpectedParentVersion, "Parent order draft version changed");
            var parentLines = JsonSerializer.Deserialize<List<CartLine>>(parent.LinesJson, Json) ?? throw new InvalidOperationException("Invalid parent draft lines");

            static Dictionary<string, int> Tally(IEnumerable<CartLine> lines)
            {
                var d = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var l in lines)
                {
                    var key = $"{l.VariantId:D}|{l.Revision:D}|{SelectionKey(l)}";
                    d[key] = checked(d.GetValueOrDefault(key) + l.Quantity);
                }
                return d;
            }
            var origTally = Tally(parentLines);
            var splitTally = Tally(parts.SelectMany(p => p.Lines));
            Must(origTally.Count == splitTally.Count && origTally.All(kv => splitTally.TryGetValue(kv.Key, out var q) && q == kv.Value),
                "Split bill lines must exactly equal parent draft quantities without loss or duplication");

            var linkedTables = await s.Read("SELECT table_id FROM sales_cafe_table WHERE branch_id=@b AND active_draft_id=@did FOR UPDATE",
                x => x.GetGuid(0), ("did", c.ParentDraftId));
            Must(linkedTables.Count <= 1, "Parent draft has ambiguous table association");

            // Mark parent draft Resumed (split closed) and clear its actual table association, if present.
            await s.Change("UPDATE sales_order_draft SET state='Resumed', version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND draft_id=@id AND state='Parked' AND version=@v",
                ("actor", s.Actor), ("id", c.ParentDraftId), ("v", c.ExpectedParentVersion));
            if (linkedTables.Count == 1)
                await s.Change("UPDATE sales_cafe_table SET active_draft_id=NULL, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@table AND active_draft_id=@did",
                    ("actor", s.Actor), ("table", linkedTables[0]), ("did", c.ParentDraftId));

            int idx = 0;
            foreach (var part in parts)
            {
                idx++;
                var suffix = string.IsNullOrWhiteSpace(part.LabelSuffix) ? $"Split {idx}/{parts.Count}" : Bounded(part.LabelSuffix, 16);
                var rawLabel = string.IsNullOrWhiteSpace(parent.TableLabel) ? suffix : $"{parent.TableLabel} ({suffix})";
                var childLabel = rawLabel.Length > 40 ? rawLabel[..40] : rawLabel;
                var childNotes = $"Split from {c.ParentDraftId:D}" + (string.IsNullOrWhiteSpace(parent.Notes) ? "" : $": {parent.Notes}");
                if (childNotes.Length > 300) childNotes = childNotes[..300];
                await s.Change("""
                    INSERT INTO sales_order_draft(branch_id,draft_id,channel,table_label,notes,lines_json,state,version,created_by,updated_by)
                    VALUES(@b,@id,@ch,CAST(@tbl AS text),CAST(@notes AS text),CAST(@lines AS jsonb),'Parked',0,@actor,@actor)
                    """,
                    ("id", part.ChildDraftId), ("ch", parent.Channel), ("tbl", childLabel), ("notes", childNotes),
                    ("lines", JsonSerializer.Serialize(part.Lines, Json)), ("actor", s.Actor));
            }

            await s.Change("""
                INSERT INTO sales_draft_split_log(branch_id,split_id,parent_draft_id,child_draft_ids,actor,source_id)
                VALUES(@b,@sid,@pid,CAST(@cids AS jsonb),@actor,@source)
                """, ("sid", c.SplitId), ("pid", c.ParentDraftId), ("cids", JsonSerializer.Serialize(childIds, Json)), ("actor", s.Actor), ("source", c.SourceId));
            w.AppendAudit("sales.order-draft-split", c.SplitId.ToString("D"), $"Split draft into {parts.Count} bills", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.SplitId, c.ParentDraftId, childDraftIds = childIds }, Json);
        }, ct);
    }

    public Task<List<CafeTableRow>> CafeTablesAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();
        var ok = w.Scope.Feature == "sales" && w.Scope.Action is "menu.read" or "booking.read" or "register.manage" or "shift.read";
        if (!ok) throw new UnauthorizedAccessException();
        if (limit is < 1 or > 100 || offset < 0) throw new ArgumentException("Valid page required");
        return new Sql(w, ct).Read("""
            SELECT table_id, label, seats, status, active_draft_id, active_reservation_id, enabled, version, updated_at
            FROM sales_cafe_table WHERE branch_id=@b
            ORDER BY label ASC LIMIT @limit OFFSET @offset
            """,
            r => new CafeTableRow(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5),
                r.GetBoolean(6), r.GetInt64(7), new DateTimeOffset(r.GetDateTime(8), TimeSpan.Zero)),
            ("limit", limit), ("offset", offset));
    }

    // R04-D30 & R04-D32: Practical cafe reservations
    public Task<MutationOutcome> CreateCafeReservationAsync(BranchScope scope, SalesRequest r, CreateCafeReservation c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action != "booking-reserve") throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("cafe-reservation-create", r.Key, Id(r.SourceId), Id(c.ReservationId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact reservation source required");
            Must(c.GuestCount is >= 1 and <= 100, "Guest count must be 1–100");
            Must(c.InitialStatus is "Pending" or "Confirmed", "Initial reservation status must be Pending or Confirmed");
            var name = Bounded(c.CustomerName, 120);
            var contact = Bounded(c.ContactInfo, 120);
            var notes = string.IsNullOrWhiteSpace(c.Notes) ? null : Bounded(c.Notes, 300);
            var s = new Sql(w, t);

            if (c.BookingId is Guid bid)
                await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@bid FOR SHARE", x => x.GetGuid(0), ("bid", bid));

            if (c.TableId is Guid tid)
            {
                var tbl = await s.One("SELECT seats, status, enabled FROM sales_cafe_table WHERE branch_id=@b AND table_id=@tid FOR UPDATE",
                    x => (Seats: x.GetInt32(0), Status: x.GetString(1), Enabled: x.GetBoolean(2)), ("tid", tid));
                Must(tbl.Enabled, "Assigned table is disabled");
                Must(c.GuestCount <= tbl.Seats, "Guest count exceeds assigned table capacity");
                Must(tbl.Status == "Available", "Assigned table is not currently available");
            }

            await s.Change("""
                INSERT INTO sales_cafe_reservation(branch_id,reservation_id,customer_name,contact_info,reserved_for,guest_count,table_id,booking_id,status,notes,version,created_by,updated_by)
                VALUES(@b,@id,@name,@contact,@when,@guests,@tid,@bid,@status,NULLIF(@notes,''),0,@actor,@actor)
                """,
                ("id", c.ReservationId), ("name", name), ("contact", contact), ("when", c.ReservedFor.UtcDateTime),
                ("guests", c.GuestCount), ("tid", c.TableId), ("bid", c.BookingId), ("status", c.InitialStatus),
                ("notes", notes ?? ""), ("actor", s.Actor));

            if (c.TableId is Guid assignedTid && c.InitialStatus == "Confirmed")
                await s.Change("UPDATE sales_cafe_table SET status='Reserved', active_reservation_id=@rid, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@tid",
                    ("rid", c.ReservationId), ("actor", s.Actor), ("tid", assignedTid));

            w.AppendAudit("sales.cafe-reservation-create", c.ReservationId.ToString("D"), $"Reservation for {name} ({c.GuestCount} guests)", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.ReservationId, status = c.InitialStatus, c.TableId, c.BookingId, version = 0L }, Json);
        }, ct);
    }

    public Task<MutationOutcome> UpdateCafeReservationAsync(BranchScope scope, SalesRequest r, UpdateCafeReservation c, CancellationToken ct = default)
    {
        ChannelsAndDraftsEnabled();
        if (scope.Feature != "sales" || scope.Action != "booking-revise") throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("cafe-reservation-update", r.Key, Id(r.SourceId), Id(c.ReservationId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact reservation update source required");
            Must(c.NextStatus is "Pending" or "Confirmed" or "Seated" or "Completed" or "Cancelled" or "NoShow", "Valid reservation status required");
            string? cancelReason = string.IsNullOrWhiteSpace(c.CancellationReason) ? null : Bounded(c.CancellationReason, 300);
            if (c.NextStatus is "Cancelled" or "NoShow")
                Must(cancelReason is not null, "Documented reason is required when cancelling or marking no-show");
            string? notes = string.IsNullOrWhiteSpace(c.Notes) ? null : Bounded(c.Notes, 300);

            var s = new Sql(w, t);
            var res = await s.One("SELECT guest_count, table_id, booking_id, status, version FROM sales_cafe_reservation WHERE branch_id=@b AND reservation_id=@id FOR UPDATE",
                x => (Guests: x.GetInt32(0), TableId: x.IsDBNull(1) ? (Guid?)null : x.GetGuid(1), BookingId: x.IsDBNull(2) ? (Guid?)null : x.GetGuid(2), Status: x.GetString(3), Version: x.GetInt64(4)),
                ("id", c.ReservationId));
            Must(res.Version == c.ExpectedVersion, "Reservation version conflict");
            Must(res.Status is not ("Completed" or "Cancelled" or "NoShow"), "Closed reservation cannot be modified");

            var effectiveTable = c.TableId ?? res.TableId;
            var effectiveBooking = c.BookingId ?? res.BookingId;
            if (effectiveBooking is Guid bid)
            {
                await s.One("SELECT booking_id FROM sales_booking WHERE branch_id=@b AND booking_id=@bid FOR SHARE", x => x.GetGuid(0), ("bid", bid));
                if (c.NextStatus is "Cancelled" or "NoShow")
                {
                    var heldDeposits = await s.One("""
                        SELECT count(*)::int FROM sales_booking_deposit d
                        WHERE d.branch_id=@b AND d.booking_id=@bid
                          AND NOT EXISTS (SELECT 1 FROM sales_booking_deposit_disposition x WHERE x.branch_id=d.branch_id AND x.deposit_id=d.deposit_id)
                        """, x => x.GetInt32(0), ("bid", bid));
                    Must(heldDeposits == 0, "Cannot cancel or mark no-show while linked booking has undisposed deposits; refund or settle deposit first");

                    var activeStock = await s.One("""
                        SELECT count(*)::int FROM sales_booking_stock c
                        WHERE c.branch_id=@b AND c.booking_id=@bid
                          AND NOT EXISTS (SELECT 1 FROM sales_booking_stock_release r WHERE r.branch_id=c.branch_id AND r.commitment_id=c.commitment_id)
                        """, x => x.GetInt32(0), ("bid", bid));
                    Must(activeStock == 0, "Cannot cancel or mark no-show while linked booking has unreleased stock commitments; release stock first");
                }
            }

            // Release old table if table changed
            if (res.TableId is Guid oldTid && oldTid != effectiveTable)
                await s.Change("UPDATE sales_cafe_table SET status='Available', active_reservation_id=NULL, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@tid AND active_reservation_id=@rid",
                    ("actor", s.Actor), ("tid", oldTid), ("rid", c.ReservationId));

            if (effectiveTable is Guid tid)
            {
                var tbl = await s.One("SELECT seats, status, active_reservation_id, enabled FROM sales_cafe_table WHERE branch_id=@b AND table_id=@tid FOR UPDATE",
                    x => (Seats: x.GetInt32(0), Status: x.GetString(1), ActiveRes: x.IsDBNull(2) ? (Guid?)null : x.GetGuid(2), Enabled: x.GetBoolean(3)), ("tid", tid));
                Must(tbl.Enabled, "Assigned table is disabled");
                Must(res.Guests <= tbl.Seats, "Guest count exceeds assigned table capacity");
                if (c.NextStatus == "Confirmed")
                {
                    Must(tbl.Status == "Available" || tbl.ActiveRes == c.ReservationId, "Table unavailable for confirmation");
                    await s.Change("UPDATE sales_cafe_table SET status='Reserved', active_reservation_id=@rid, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@tid",
                        ("rid", c.ReservationId), ("actor", s.Actor), ("tid", tid));
                }
                else if (c.NextStatus == "Seated")
                {
                    Must(tbl.Status is "Available" or "Reserved" && (tbl.ActiveRes is null || tbl.ActiveRes == c.ReservationId), "Table unavailable for seating");
                    await s.Change("UPDATE sales_cafe_table SET status='Occupied', active_reservation_id=@rid, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@tid",
                        ("rid", c.ReservationId), ("actor", s.Actor), ("tid", tid));
                }
                else if (c.NextStatus is "Completed" or "Cancelled" or "NoShow")
                {
                    var nextTblStatus = c.NextStatus == "Completed" ? "AwaitingCleaning" : "Available";
                    await s.Change("UPDATE sales_cafe_table SET status=@st, active_reservation_id=NULL, version=version+1, updated_by=@actor, updated_at=clock_timestamp() WHERE branch_id=@b AND table_id=@tid AND active_reservation_id=@rid",
                        ("st", nextTblStatus), ("actor", s.Actor), ("tid", tid), ("rid", c.ReservationId));
                }
            }

            await s.Change("""
                UPDATE sales_cafe_reservation
                SET status=@st, table_id=@tid, booking_id=@bid,
                    notes=COALESCE(NULLIF(@notes,''), notes),
                    cancellation_reason=COALESCE(NULLIF(@creason,''), cancellation_reason),
                    cancelled_by=CASE WHEN @st IN ('Cancelled','NoShow') THEN @actor ELSE cancelled_by END,
                    version=version+1, updated_by=@actor, updated_at=clock_timestamp()
                WHERE branch_id=@b AND reservation_id=@id AND version=@v
                """,
                ("st", c.NextStatus), ("tid", effectiveTable), ("bid", effectiveBooking),
                ("notes", notes ?? ""), ("creason", cancelReason ?? ""), ("actor", s.Actor), ("id", c.ReservationId), ("v", c.ExpectedVersion));

            w.AppendAudit("sales.cafe-reservation-update", c.ReservationId.ToString("D"), $"Reservation -> {c.NextStatus}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.ReservationId, status = c.NextStatus, tableId = effectiveTable, bookingId = effectiveBooking, version = checked(c.ExpectedVersion + 1) }, Json);
        }, ct);
    }

    public Task<List<CafeReservationRow>> CafeReservationsAsync(PlatformWork w, string? status, int limit, int offset, CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();
        var ok = w.Scope.Feature == "sales" && w.Scope.Action is "booking.read" or "menu.read" or "shift.read";
        if (!ok) throw new UnauthorizedAccessException();
        if (limit is < 1 or > 100 || offset < 0) throw new ArgumentException("Valid page required");
        if (status is not null && status is not ("Pending" or "Confirmed" or "Seated" or "Completed" or "Cancelled" or "NoShow"))
            throw new ArgumentException("Valid reservation status required");
        return new Sql(w, ct).Read("""
            SELECT r.reservation_id, r.customer_name, r.contact_info, r.reserved_for, r.guest_count,
              r.table_id, t.label, r.booking_id, r.status, r.notes, r.cancellation_reason, r.version, r.updated_at
            FROM sales_cafe_reservation r
            LEFT JOIN sales_cafe_table t ON t.branch_id=r.branch_id AND t.table_id=r.table_id
            WHERE r.branch_id=@b AND (NULLIF(@st::text,'') IS NULL OR r.status=@st::text)
            ORDER BY r.reserved_for ASC, r.reservation_id ASC LIMIT @limit OFFSET @offset
            """,
            x => new CafeReservationRow(x.GetGuid(0), x.GetString(1), x.GetString(2), new DateTimeOffset(x.GetDateTime(3), TimeSpan.Zero),
                x.GetInt32(4), x.IsDBNull(5) ? null : x.GetGuid(5), x.IsDBNull(6) ? null : x.GetString(6),
                x.IsDBNull(7) ? null : x.GetGuid(7), x.GetString(8), x.IsDBNull(9) ? null : x.GetString(9),
                x.IsDBNull(10) ? null : x.GetString(10), x.GetInt64(11), new DateTimeOffset(x.GetDateTime(12), TimeSpan.Zero)),
            ("st", status ?? ""), ("limit", limit), ("offset", offset));
    }
}
