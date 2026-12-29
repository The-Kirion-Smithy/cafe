using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// R04-D06 / R04-D10: Non-expense shift obligation handover with immutable lineage & duplicate fence
public sealed record RecordShiftObligationHandover(
    Guid SourceId, Guid HandoverId, Guid OriginShiftId, string ObligationKind, Guid ObligationRefId, string Notes);
public sealed record AssumeShiftObligationHandover(
    Guid SourceId, Guid HandoverId, Guid SuccessorShiftId, string Notes);
public sealed record ShiftObligationHandoverRow(
    Guid HandoverId, string ObligationKind, Guid ObligationRefId,
    Guid OriginShiftId, Guid OriginCashierId, DateOnly OriginBusinessDate,
    Guid? SuccessorShiftId, Guid? AssumedBy, DateTimeOffset? AssumedAt,
    string State, string Notes, DateTimeOffset CreatedAt);

public sealed partial class SalesTransactions
{
    public Task<MutationOutcome> RecordShiftObligationHandoverAsync(BranchScope scope, SalesRequest r, RecordShiftObligationHandover c, CancellationToken ct = default)
    {
        ExpenseRequestsEnabled();
        if (scope.Feature != "sales" || scope.Action is not ("close" or "approve-close")) throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("shift-obligation-handover", r.Key, Id(r.SourceId), Id(c.HandoverId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact handover source required");
            Must(c.ObligationKind is "ParkedDraft" or "TableOccupancy" or "PendingEvidenceReview", "Unsupported shift obligation kind");
            var notes = Bounded(c.Notes, 300);
            var s = new Sql(w, t);
            var sh = await s.One("SELECT cashier_id, business_date, state FROM sales_shift WHERE branch_id=@b AND shift_id=@id FOR SHARE",
                x => (Cashier: x.GetGuid(0), Day: x.GetFieldValue<DateOnly>(1), State: x.GetString(2)), ("id", Id(c.OriginShiftId)));
            Must(sh.State is "Open" or "Paused" or "ClosingBlindCount" or "Counted" or "ClosingAuthorization", "Origin shift must be active or closing to hand over obligation");

            // Verify the referenced obligation actually exists and is active in this branch
            if (c.ObligationKind == "ParkedDraft")
                await s.One("SELECT draft_id FROM sales_order_draft WHERE branch_id=@b AND draft_id=@ref AND state='Parked' FOR SHARE", x => x.GetGuid(0), ("ref", Id(c.ObligationRefId)));
            else if (c.ObligationKind == "TableOccupancy")
                await s.One("SELECT table_id FROM sales_cafe_table WHERE branch_id=@b AND table_id=@ref AND status='Occupied' FOR SHARE", x => x.GetGuid(0), ("ref", Id(c.ObligationRefId)));
            else
                await s.One("SELECT tender_id FROM sales_tender WHERE branch_id=@b AND tender_id=@ref AND state='Pending' FOR SHARE", x => x.GetGuid(0), ("ref", Id(c.ObligationRefId)));

            await s.Change("""
                INSERT INTO sales_shift_obligation_handover(
                  branch_id,handover_id,obligation_kind,obligation_ref_id,
                  origin_shift_id,origin_cashier_id,origin_business_date,
                  state,notes,created_by,source_id)
                VALUES(@b,@hid,@kind,@ref,@osh,@ocash,@oday,'PendingAssumption',@notes,@actor,@source)
                """,
                ("hid", Id(c.HandoverId)), ("kind", c.ObligationKind), ("ref", c.ObligationRefId),
                ("osh", c.OriginShiftId), ("ocash", sh.Cashier), ("oday", sh.Day),
                ("notes", notes), ("actor", s.Actor), ("source", c.SourceId));

            w.AppendAudit("sales.shift-obligation-handover", c.HandoverId.ToString("D"),
                $"Handed over {c.ObligationKind} {c.ObligationRefId:D} from shift {c.OriginShiftId:D}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.HandoverId, c.ObligationKind, c.ObligationRefId, state = "PendingAssumption" }, Json);
        }, ct);
    }

    public Task<MutationOutcome> AssumeShiftObligationHandoverAsync(BranchScope scope, SalesRequest r, AssumeShiftObligationHandover c, CancellationToken ct = default)
    {
        ExpenseRequestsEnabled();
        if (scope.Feature != "sales" || scope.Action is not ("open" or "confirm-cart" or "close" or "approve-close")) throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("shift-obligation-assume", r.Key, Id(r.SourceId), Id(c.HandoverId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId, "Exact handover assumption source required");
            var notes = Bounded(c.Notes, 300);
            var s = new Sql(w, t);
            var h = await s.One("SELECT origin_shift_id, obligation_kind, obligation_ref_id, state FROM sales_shift_obligation_handover WHERE branch_id=@b AND handover_id=@id FOR UPDATE",
                x => (OriginShift: x.GetGuid(0), Kind: x.GetString(1), RefId: x.GetGuid(2), State: x.GetString(3)), ("id", Id(c.HandoverId)));
            Must(h.State == "PendingAssumption", "Obligation handover is not awaiting assumption");
            Must(h.OriginShift != Id(c.SuccessorShiftId), "Successor shift must differ from origin shift");
            var succ = await s.One("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@id FOR SHARE",
                x => x.GetString(0), ("id", c.SuccessorShiftId));
            Must(succ == "Open", "Successor shift must be Open to assume handover obligation");

            await s.Change("""
                UPDATE sales_shift_obligation_handover
                SET successor_shift_id=@succ, assumed_by=@actor, assumed_at=clock_timestamp(),
                    state='Assumed', notes=notes || ' | Assumed: ' || @notes
                WHERE branch_id=@b AND handover_id=@id AND state='PendingAssumption'
                """,
                ("succ", c.SuccessorShiftId), ("actor", s.Actor), ("notes", notes), ("id", c.HandoverId));

            w.AppendAudit("sales.shift-obligation-assume", c.HandoverId.ToString("D"),
                $"Assumed {h.Kind} {h.RefId:D} into shift {c.SuccessorShiftId:D}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.HandoverId, c.SuccessorShiftId, state = "Assumed" }, Json);
        }, ct);
    }

    public Task<List<ShiftObligationHandoverRow>> ShiftObligationHandoversAsync(PlatformWork w, string? state, int limit, int offset, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        var ok = w.Scope.Feature == "sales" && w.Scope.Action is "shift.read" or "approve-close" or "approve-cash-operation";
        if (!ok) throw new UnauthorizedAccessException();
        if (limit is < 1 or > 100 || offset < 0) throw new ArgumentException("Valid page required");
        if (state is not null && state is not ("PendingAssumption" or "Assumed" or "Resolved"))
            throw new ArgumentException("Valid handover state required");
        return new Sql(w, ct).Read("""
            SELECT handover_id, obligation_kind, obligation_ref_id, origin_shift_id, origin_cashier_id,
                   origin_business_date, successor_shift_id, assumed_by, assumed_at, state, notes, created_at
            FROM sales_shift_obligation_handover
            WHERE branch_id=@b AND (@st::text IS NULL OR state=@st::text)
            ORDER BY created_at DESC, handover_id
            LIMIT @limit OFFSET @offset
            """,
            x => new ShiftObligationHandoverRow(
                x.GetGuid(0), x.GetString(1), x.GetGuid(2), x.GetGuid(3), x.GetGuid(4),
                x.GetFieldValue<DateOnly>(5), x.IsDBNull(6) ? null : x.GetGuid(6),
                x.IsDBNull(7) ? null : x.GetGuid(7), x.IsDBNull(8) ? null : x.GetFieldValue<DateTimeOffset>(8),
                x.GetString(9), x.GetString(10), x.GetFieldValue<DateTimeOffset>(11)),
            ("st", state), ("limit", limit), ("offset", offset));
    }
}
