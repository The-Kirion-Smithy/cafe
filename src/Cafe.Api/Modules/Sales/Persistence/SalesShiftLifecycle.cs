using System.Text.Json;
using Cafe.Api.Modules.Sales.Domain;
using Cafe.Api.Platform;
using Forge.OperationalLifecycle;

namespace Cafe.Api.Modules.Sales;

public sealed record PauseShiftCommand(Custody Custody, string Reason);
public sealed record ResumeShiftCommand(Custody Custody);
public sealed record InitiateCloseCommand(Custody Custody, string Reason, bool IsEmergencyOutage = false);
public sealed record RequestVarianceAuthorizationCommand(Custody Custody, string VarianceNote);
public sealed record AuthorizeAndCloseCommand(
    Guid ShiftId,
    long ShiftVersion,
    long CountVersion,
    Guid ApprovalId,
    string Reason,
    IReadOnlyList<Guid>? DailyExpenseHandovers = null);

public sealed partial class SalesTransactions
{
    private sealed record ShiftLifecycleRow(
        Guid ShiftId,
        Guid DrawerId,
        Guid TerminalId,
        Guid CashierId,
        DateOnly BusinessDate,
        DateTimeOffset OpenedAtUtc,
        long Version,
        long Epoch,
        string State,
        long OpeningCentavos,
        string RegisterLabel,
        string? PauseReason,
        DateTimeOffset? PausedAtUtc,
        string? CloseReason,
        DateTimeOffset? CloseInitiatedAtUtc,
        string? VarianceNote);

    private Task<MutationOutcome> RunLifecycle<T>(
        BranchScope scope,
        SalesRequest r,
        string operationName,
        string requiredScopeAction,
        Guid resource,
        T command,
        Func<PlatformWork, Sql, CancellationToken, Task<object>> effect,
        CancellationToken ct)
    {
        if (scope.Feature != "sales" || scope.Action != requiredScopeAction)
            throw new UnauthorizedAccessException();
        Id(scope.ActorId); Id(scope.BranchId); Id(scope.SessionId); Id(resource); Id(r.SourceId);
        var identity = new MutationIdentity(operationName, r.Key, r.SourceId, resource.ToString("D"), Digest(command));
        return tx.ExecuteMutationAsync(scope, identity, async (w, t) =>
        {
            object result;
            try { result = await effect(w, new Sql(w, t), t); }
            catch (OverflowException) { throw new ArgumentException("Quantity or monetary limit exceeded"); }
            w.AppendAudit("sales." + operationName, resource.ToString("D"), "Authoritative lifecycle transition", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(result, Json);
        }, ct);
    }

    private static Task<ShiftLifecycleRow> ShiftLifecycleBy(Sql s, Guid shiftId) =>
        s.One("""
            SELECT sh.shift_id, sh.drawer_id, sh.terminal_id, sh.cashier_id, sh.business_date, sh.opened_at,
                   sh.version, sh.custody_epoch, sh.state, sh.opening_centavos,
                   COALESCE(NULLIF(trim(reg.label), ''), 'Drawer ' || left(sh.drawer_id::text, 8)),
                   sh.pause_reason, sh.paused_at, sh.close_reason, sh.close_initiated_at, sh.variance_note
            FROM sales_shift sh
            LEFT JOIN sales_register reg ON reg.branch_id = sh.branch_id AND reg.drawer_id = sh.drawer_id
            WHERE sh.branch_id = @b AND sh.shift_id = @id
            FOR UPDATE OF sh
            """,
            r => new ShiftLifecycleRow(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetGuid(2),
                r.GetGuid(3),
                r.GetFieldValue<DateOnly>(4),
                new DateTimeOffset(r.GetDateTime(5), TimeSpan.Zero),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetString(8),
                r.GetInt64(9),
                r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : new DateTimeOffset(r.GetDateTime(12), TimeSpan.Zero),
                r.IsDBNull(13) ? null : r.GetString(13),
                r.IsDBNull(14) ? null : new DateTimeOffset(r.GetDateTime(14), TimeSpan.Zero),
                r.IsDBNull(15) ? null : r.GetString(15)),
            ("id", shiftId));

    private static async Task<Count?> LatestCountOrDefault(Sql s, Guid shiftId)
    {
        var rows = await s.Read(
            "SELECT count_version, actual_centavos, expected_centavos FROM sales_count WHERE branch_id=@b AND shift_id=@id ORDER BY count_version DESC LIMIT 1",
            x => new Count(x.GetInt64(0), x.GetInt64(1), x.GetInt64(2)),
            ("id", shiftId));
        return rows.Count == 1 ? rows[0] : null;
    }

    private static async Task<Count> LatestCountBy(Sql s, Shift sh)
    {
        var count = await LatestCountOrDefault(s, sh.Id);
        Must(count is not null, "Submitted blind count required");
        return count!;
    }

    private static async Task<ShiftLifecycleRow> OwnLifecycle(Sql s, Custody c)
    {
        var sh = await ShiftLifecycleBy(s, c.ShiftId);
        Must(sh.CashierId == s.Actor && sh.TerminalId == c.TerminalId && sh.Epoch == c.Epoch, "Original custody/epoch required");
        Must(await s.One(
            "SELECT EXISTS(SELECT 1 FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND terminal_id=@terminal AND enabled)",
            x => x.GetBoolean(0), ("drawer", sh.DrawerId), ("terminal", sh.TerminalId)), "Register unavailable");
        return sh;
    }

    private static PosShiftRecord ToEngineRecord(ShiftLifecycleRow sh, Count? count = null, Guid? approvedById = null) =>
        CafePosShiftLifecycleAdapter.BuildRecord(
            sh.ShiftId,
            sh.State,
            sh.RegisterLabel,
            sh.CashierId,
            sh.OpenedAtUtc,
            sh.OpeningCentavos,
            sh.PauseReason,
            sh.PausedAtUtc,
            sh.CloseReason,
            count?.Actual,
            count?.Expected,
            sh.VarianceNote,
            approvedById,
            sh.Version);

    public Task<MutationOutcome> PauseShiftAsync(BranchScope scope, SalesRequest r, PauseShiftCommand c, CancellationToken ct = default) =>
        RunLifecycle(scope, r, "pause", "open", c.Custody.ShiftId, c, async (w, s, t) =>
        {
            var sh = await OwnLifecycle(s, c.Custody);
            var actor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate: true, canSupervise: false);
            var record = ToEngineRecord(sh);
            var next = CafePosShiftLifecycleAdapter.RequireTransitionSuccess(
                CafePosShiftLifecycleAdapter.Engine.PauseShift(
                    record,
                    actor,
                    new PauseShiftRequest(c.Reason, ExpectedVersion: c.Custody.Version)));
            await NoPending(s, sh.ShiftId);
            var nextDbState = CafePosShiftLifecycleAdapter.ToDbState(next.State);
            await s.Change(
                "UPDATE sales_shift SET version=version+1, state=@state, pause_reason=@reason, paused_at=now() WHERE branch_id=@b AND shift_id=@id AND version=@v",
                ("state", nextDbState), ("reason", next.PauseReason!), ("id", sh.ShiftId), ("v", sh.Version));
            return new ShiftView(sh.ShiftId, sh.Epoch, checked(sh.Version + 1), nextDbState);
        }, ct);

    public Task<MutationOutcome> ResumeShiftAsync(BranchScope scope, SalesRequest r, ResumeShiftCommand c, CancellationToken ct = default) =>
        RunLifecycle(scope, r, "resume", "open", c.Custody.ShiftId, c, async (w, s, t) =>
        {
            var sh = await OwnLifecycle(s, c.Custody);
            var actor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate: true, canSupervise: false);
            var record = ToEngineRecord(sh);
            var next = CafePosShiftLifecycleAdapter.RequireTransitionSuccess(
                CafePosShiftLifecycleAdapter.Engine.ResumeShift(record, actor, expectedVersion: c.Custody.Version));
            var nextDbState = CafePosShiftLifecycleAdapter.ToDbState(next.State);
            await s.Change(
                "UPDATE sales_shift SET version=version+1, state=@state, pause_reason=NULL, paused_at=NULL WHERE branch_id=@b AND shift_id=@id AND version=@v",
                ("state", nextDbState), ("id", sh.ShiftId), ("v", sh.Version));
            return new ShiftView(sh.ShiftId, sh.Epoch, checked(sh.Version + 1), nextDbState);
        }, ct);

    public Task<MutationOutcome> InitiateCloseAsync(BranchScope scope, SalesRequest r, InitiateCloseCommand c, CancellationToken ct = default) =>
        RunLifecycle(scope, r, "initiate-close", "count", c.Custody.ShiftId, c, async (w, s, t) =>
        {
            var sh = await OwnLifecycle(s, c.Custody);
            var actor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate: true, canSupervise: false);
            var record = ToEngineRecord(sh);
            var next = CafePosShiftLifecycleAdapter.RequireTransitionSuccess(
                CafePosShiftLifecycleAdapter.Engine.InitiateClose(
                    record,
                    actor,
                    new InitiateCloseRequest(c.Reason, c.IsEmergencyOutage, ExpectedVersion: c.Custody.Version)));
            await Clear(s, sh.ShiftId);
            var nextDbState = CafePosShiftLifecycleAdapter.ToDbState(next.State);
            await s.Change(
                "UPDATE sales_shift SET version=version+1, state=@state, pause_reason=NULL, paused_at=NULL, close_reason=@reason, close_initiated_at=now() WHERE branch_id=@b AND shift_id=@id AND version=@v",
                ("state", nextDbState), ("reason", next.CloseReason!), ("id", sh.ShiftId), ("v", sh.Version));
            return new ShiftView(sh.ShiftId, sh.Epoch, checked(sh.Version + 1), nextDbState);
        }, ct);

    public Task<MutationOutcome> RequestVarianceAuthorizationAsync(BranchScope scope, SalesRequest r, RequestVarianceAuthorizationCommand c, CancellationToken ct = default) =>
        RunLifecycle(scope, r, "request-variance-authorization", "close", c.Custody.ShiftId, c, async (w, s, t) =>
        {
            var sh = await OwnLifecycle(s, c.Custody);
            var count = await LatestCountOrDefault(s, sh.ShiftId);
            var actor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate: true, canSupervise: false);
            var record = ToEngineRecord(sh, count);
            var next = CafePosShiftLifecycleAdapter.RequireTransitionSuccess(
                CafePosShiftLifecycleAdapter.Engine.RequestVarianceAuthorization(
                    record,
                    actor,
                    new RequestVarianceAuthorizationRequest(c.VarianceNote, ExpectedVersion: c.Custody.Version)));
            var nextDbState = CafePosShiftLifecycleAdapter.ToDbState(next.State);
            await s.Change(
                "UPDATE sales_shift SET version=version+1, state=@state, variance_note=@note, variance_requested_at=now() WHERE branch_id=@b AND shift_id=@id AND version=@v",
                ("state", nextDbState), ("note", next.VarianceNote!), ("id", sh.ShiftId), ("v", sh.Version));
            return new ShiftView(sh.ShiftId, sh.Epoch, checked(sh.Version + 1), nextDbState);
        }, ct);

    public Task<MutationOutcome> AuthorizeAndCloseAsync(BranchScope scope, SalesRequest r, AuthorizeAndCloseCommand c, CancellationToken ct = default) =>
        RunLifecycle(scope, r, "authorize-close", "approve-close", c.ShiftId, c, async (w, s, t) =>
        {
            var shRow = await ShiftLifecycleBy(s, c.ShiftId);
            if (shRow.CashierId == s.Actor)
                throw new UnauthorizedAccessException("Shift cashier cannot self-approve a variance closeout under dual-custody policy.");
            var sh = new Shift(shRow.ShiftId, shRow.DrawerId, shRow.TerminalId, shRow.CashierId, shRow.BusinessDate, shRow.Version, shRow.Epoch, shRow.State, shRow.OpeningCentavos);
            var count = await LatestCountOrDefault(s, sh.Id);
            Must(count is not null && count.Version == c.CountVersion, "Submitted count snapshot mismatch");
            Must(count!.Expected == await Expected(s, sh), "Count snapshot changed");
            var supervisor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate: false, canSupervise: true);
            var record = ToEngineRecord(shRow, count);
            var reasonText = Reason(c.Reason);
            var next = CafePosShiftLifecycleAdapter.RequireTransitionSuccess(
                CafePosShiftLifecycleAdapter.Engine.AuthorizeAndFinalizeClose(
                    record,
                    supervisor,
                    new AuthorizeAndFinalizeRequest(reasonText, ExpectedVersion: c.ShiftVersion)));

            await Clear(s, sh.Id);
            await RequireDiscrepancyInvestigationIfSignificant(s, sh, count);
            await Approve(s, sh, null, c.ApprovalId, "close", CloseDigest(sh, count, reasonText));
            await s.Change("UPDATE sales_approval SET consumed_at=now() WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NULL", ("id", c.ApprovalId));
            await RecordDailyExpenseHandovers(s, sh, count, c.DailyExpenseHandovers, r.SourceId);
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            var disposition = await RequireClosingDisposition(s, sh, count);
            await s.Change("INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by,disposition_policy_revision_id) VALUES(@b,@id,@v,now(),@manager,@disposition)",
                ("id", sh.Id), ("v", count.Version), ("manager", s.Actor), ("disposition", disposition));
#else
            await s.Change("INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by) VALUES(@b,@id,@v,now(),@manager)",
                ("id", sh.Id), ("v", count.Version), ("manager", s.Actor));
#endif
            var nextDbState = CafePosShiftLifecycleAdapter.ToDbState(next.State);
            await Bump(s, sh, nextDbState);
            await CreateShiftCloseSummaryAndPrintJobAsync(w, s, sh, count, s.Actor, r.SourceId, reasonText, t);
            return View(sh, nextDbState);
        }, ct);

    public async Task<CafeShiftLifecycleResponse> ReadShiftLifecycleAsync(
        PlatformWork w,
        Guid terminalId,
        bool canOperate,
        bool canSupervise,
        CancellationToken ct)
    {
        var s = new Sql(w, ct);
        var activeRows = await s.Read("""
            SELECT sh.shift_id, sh.drawer_id, sh.terminal_id, sh.cashier_id, sh.business_date, sh.opened_at,
                   sh.version, sh.custody_epoch, sh.state, sh.opening_centavos,
                   COALESCE(NULLIF(trim(reg.label), ''), 'Drawer ' || left(sh.drawer_id::text, 8)),
                   sh.pause_reason, sh.paused_at, sh.close_reason, sh.close_initiated_at, sh.variance_note
            FROM sales_shift sh
            LEFT JOIN sales_register reg ON reg.branch_id = sh.branch_id AND reg.drawer_id = sh.drawer_id
            WHERE sh.branch_id = @b AND sh.cashier_id = @actor AND sh.terminal_id = @term AND sh.state <> 'Closed'
            LIMIT 1
            """,
            r => new ShiftLifecycleRow(
                r.GetGuid(0),
                r.GetGuid(1),
                r.GetGuid(2),
                r.GetGuid(3),
                r.GetFieldValue<DateOnly>(4),
                new DateTimeOffset(r.GetDateTime(5), TimeSpan.Zero),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetString(8),
                r.GetInt64(9),
                r.GetString(10),
                r.IsDBNull(11) ? null : r.GetString(11),
                r.IsDBNull(12) ? null : new DateTimeOffset(r.GetDateTime(12), TimeSpan.Zero),
                r.IsDBNull(13) ? null : r.GetString(13),
                r.IsDBNull(14) ? null : new DateTimeOffset(r.GetDateTime(14), TimeSpan.Zero),
                r.IsDBNull(15) ? null : r.GetString(15)),
            ("actor", s.Actor), ("term", terminalId));

        // Load latest closed shift summary for this cashier/terminal to populate LastClosedSummary cleanly
        Guid? lastClosedShiftId = null;
        string? lastClosingRef = null;
        PosShiftSummary? lastClosedSummary = null;
        var closedRows = await s.Read("""
            SELECT sh.shift_id,
                   COALESCE(NULLIF(trim(reg.label), ''), 'Drawer ' || left(sh.drawer_id::text, 8)),
                   sh.cashier_id,
                   cl.approved_by,
                   COALESCE(NULLIF(trim(sh.close_reason), ''), 'End-of-shift close'),
                   sh.opening_centavos,
                   c.actual_centavos,
                   c.expected_centavos,
                   sh.opened_at,
                   cl.closed_at
            FROM sales_close cl
            JOIN sales_shift sh ON sh.branch_id = cl.branch_id AND sh.shift_id = cl.shift_id
            JOIN sales_count c ON c.branch_id = cl.branch_id AND c.shift_id = cl.shift_id AND c.count_version = cl.count_version
            LEFT JOIN sales_register reg ON reg.branch_id = sh.branch_id AND reg.drawer_id = sh.drawer_id
            WHERE sh.branch_id = @b AND sh.cashier_id = @actor AND sh.terminal_id = @term
            ORDER BY cl.closed_at DESC, sh.shift_id DESC
            LIMIT 1
            """,
            r => (
                ShiftId: r.GetGuid(0),
                RegisterLabel: r.GetString(1),
                CashierId: r.GetGuid(2),
                ApprovedBy: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3),
                CloseReason: r.GetString(4),
                Opening: r.GetInt64(5),
                Actual: r.GetInt64(6),
                Expected: r.GetInt64(7),
                OpenedAt: new DateTimeOffset(r.GetDateTime(8), TimeSpan.Zero),
                ClosedAt: new DateTimeOffset(r.GetDateTime(9), TimeSpan.Zero)),
            ("actor", s.Actor), ("term", terminalId));

        if (closedRows.Count == 1)
        {
            var cl = closedRows[0];
            lastClosedShiftId = cl.ShiftId;
            var variance = checked(cl.Actual - cl.Expected);
            var hasSummaryTable = await s.One("SELECT to_regclass('public.sales_shift_close_summary') IS NOT NULL", x => x.GetBoolean(0));
            if (hasSummaryTable)
            {
                var refs = await s.Read(
                    "SELECT closing_reference FROM sales_shift_close_summary WHERE branch_id=@b AND shift_id=@id LIMIT 1",
                    x => x.GetString(0), ("id", cl.ShiftId));
                if (refs.Count == 1) lastClosingRef = refs[0];
            }
            lastClosedSummary = new PosShiftSummary(
                ShiftId: CafePosShiftLifecycleAdapter.ToEngineId(cl.ShiftId),
                WorkstationName: cl.RegisterLabel,
                OpenedByUserId: CafePosShiftLifecycleAdapter.ToEngineId(cl.CashierId),
                ClosedByUserId: CafePosShiftLifecycleAdapter.ToEngineId(cl.ApprovedBy ?? cl.CashierId),
                VarianceApprovedByUserId: cl.ApprovedBy.HasValue ? CafePosShiftLifecycleAdapter.ToEngineId(cl.ApprovedBy.Value) : null,
                CloseReason: cl.CloseReason,
                OpeningFloatCentavos: cl.Opening,
                CountedCashCentavos: cl.Actual,
                ExpectedCashCentavos: cl.Expected,
                CashVarianceCentavos: variance,
                RemittedCashCentavos: cl.Actual,
                RetainedFloatCentavos: 0,
                VarianceFlagged: variance != 0,
                MetersDeferred: false,
                OpenedAtUtc: cl.OpenedAt,
                ClosedAtUtc: cl.ClosedAt);
        }

        if (activeRows.Count == 0)
        {
            var actor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate, canSupervise);
            var closedRec = CafePosShiftLifecycleAdapter.BuildRecord(
                null, "Closed", null, null, null, 0, null, null, null, null, null, null, null, 0, lastClosedSummary);
            var closedSnapshot = CafePosShiftLifecycleAdapter.Engine.BuildSnapshot(closedRec, actor);
            return new CafeShiftLifecycleResponse(closedSnapshot, null, lastClosedShiftId, lastClosingRef);
        }

        var sh = activeRows[0];
        Count? count = sh.State is "Counted" or "ClosingAuthorization"
            ? await LatestCountOrDefault(s, sh.ShiftId)
            : null;

        Guid? approvalId = null;
        string? approvalReason = null;
        if (sh.State is "Counted" or "ClosingAuthorization" && count is not null)
        {
            var apprRows = await s.Read("""
                SELECT a.approval_id, COALESCE(c.reason, 'Supervisor variance approval')
                FROM sales_approval a
                LEFT JOIN sales_approval_context c ON c.branch_id = a.branch_id AND c.approval_id = a.approval_id
                WHERE a.branch_id = @b AND a.shift_id = @shift AND a.action = 'close'
                  AND a.requested_by = @actor AND a.approved_by <> @actor
                  AND a.consumed_at IS NULL AND a.expires_at > now()
                ORDER BY a.expires_at DESC
                LIMIT 1
                """,
                x => (Id: x.GetGuid(0), Reason: x.GetString(1)),
                ("shift", sh.ShiftId), ("actor", s.Actor));
            if (apprRows.Count == 1)
            {
                approvalId = apprRows[0].Id;
                approvalReason = apprRows[0].Reason;
            }
        }

        // Enforce dual-control: the cashier who opened the shift is NEVER treated as an independent supervisor on their own shift.
        var canSuperviseThisShift = canSupervise && s.Actor != sh.CashierId;
        var activeActor = CafePosShiftLifecycleAdapter.BuildActor(s.Actor, canOperate, canSuperviseThisShift);
        var activeRec = ToEngineRecord(sh, count) with { LastClosedSummary = lastClosedSummary };
        var snapshot = CafePosShiftLifecycleAdapter.Engine.BuildSnapshot(activeRec, activeActor);
        var custodyDto = new CafeLifecycleCustodyDto(
            sh.ShiftId,
            sh.DrawerId,
            sh.TerminalId,
            sh.CashierId,
            sh.Epoch,
            sh.Version,
            sh.State,
            sh.BusinessDate,
            sh.RegisterLabel,
            count?.Version,
            sh.VarianceNote,
            approvalId.HasValue,
            approvalId,
            approvalReason);

        return new CafeShiftLifecycleResponse(snapshot, custodyDto, lastClosedShiftId, lastClosingRef);
    }
}
