using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record RefundChannelEvidence(Guid TenderId, string RefundChannel, string? ExternalReference);
public sealed record RequestHistoricalRefund(
    Guid SourceId, Guid RefundId, Guid SaleId, DateOnly RefundBusinessDate,
    long RequestedAmountCentavos, string? CashFundingSource, Guid? FundingAccountId, Guid? FundingShiftId,
    IReadOnlyList<RefundChannelEvidence> ChannelEvidence, string Reason);
public sealed record DecideHistoricalRefund(Guid SourceId, Guid RefundId, bool Approve, string Reason);
public sealed record HistoricalRefundAllocationRow(
    Guid TenderId, Guid OriginalJournalId, string OriginalKind, string OriginalChannel,
    string RefundChannel, long AllocatedCentavos, string? ExternalReference);
public sealed record HistoricalRefundRow(
    Guid RefundId, Guid SaleId, Guid OriginalShiftId, DateOnly RefundBusinessDate,
    long RequestedAmountCentavos, long ClearingAmountCentavos, long CashAmountCentavos,
    string? CashFundingSource, Guid? FundingAccountId, string State, string Reason,
    Guid RequestedBy, Guid? ApprovedBy, Guid? JournalId, string? DecisionReason,
    DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, IReadOnlyList<HistoricalRefundAllocationRow> Allocations);

public sealed record TenderCapacity(Guid TenderId, Guid OriginalJournalId, string Kind, string Channel, long RemainingCentavos);
public sealed record PlannedRefundAllocation(Guid TenderId, Guid OriginalJournalId, string Kind, string Channel, long AllocatedCentavos);
public sealed record HistoricalRefundCandidateTender(Guid TenderId, string Kind, string Channel, long RemainingCentavos);
public sealed record HistoricalRefundCandidateRow(
    Guid SaleId, Guid ShiftId, DateOnly BusinessDate, string State, long TotalCentavos,
    long RefundableCentavos, IReadOnlyList<HistoricalRefundCandidateTender> Tenders);

public sealed record RecordReturnRecovery(
    Guid SourceId, Guid RecoveryId, Guid ApprovalId, Guid SaleId, Guid OriginalMovementId, long ExpectedStockVersion,
    string Condition, decimal Quantity, DateOnly BusinessDate, string Reason);
public sealed record ApproveReturnRecovery(Guid SourceId, Guid RequesterId, RecordReturnRecovery Command);
public sealed record ReturnRecoveryRow(
    Guid RecoveryId, Guid SaleId, Guid? OriginalMovementId, Guid LocationId, Guid ItemId,
    bool IsRecipeProduct, string Condition, decimal Quantity, long HistoricalCostCentavos,
    long RestoredCostCentavos, Guid? ReturnMovementId, Guid? JournalId, DateOnly BusinessDate,
    string Reason, Guid RequestedBy, Guid ApprovedBy, DateTimeOffset CreatedAt);

public sealed partial class PostgresErpTransactions
{
    private static void HistoricalRefundEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Historical refunds and return recovery require development/qualification profile");
#endif
    }

    // R04-D13: Clearing-first partial mixed-tender allocation bounded by remaining original components.
    // Example: 600 Cash + 400 GCash, refund 500 -> 400 GCash + 100 Cash.
    public static IReadOnlyList<PlannedRefundAllocation> ComputeClearingFirstAllocation(
        IReadOnlyList<TenderCapacity> tenders, long requestedAmountCentavos)
    {
        PositiveMoney(requestedAmountCentavos);
        long totalRemaining = tenders.Aggregate(0L, (acc, t) => checked(acc + Math.Max(0, t.RemainingCentavos)));
        if (requestedAmountCentavos > totalRemaining)
            throw new InvalidOperationException("Refund amount exceeds remaining original tender capacity");

        var ordered = tenders
            .Where(t => t.RemainingCentavos > 0)
            .OrderBy(t => t.Kind == "ManualClearing" ? 0 : 1)
            .ThenBy(t => t.TenderId)
            .ToArray();

        var plan = new List<PlannedRefundAllocation>();
        long remaining = requestedAmountCentavos;
        foreach (var t in ordered)
        {
            if (remaining <= 0) break;
            long take = Math.Min(remaining, t.RemainingCentavos);
            plan.Add(new(t.TenderId, t.OriginalJournalId, t.Kind, t.Channel, take));
            remaining = checked(remaining - take);
        }
        if (remaining != 0) throw new InvalidOperationException("Unable to allocate requested refund");
        return plan;
    }

    public Task<ErpResult> RequestHistoricalRefundAsync(PlatformWork w, RequestHistoricalRefund c, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "settle_document");
        Required(c.RefundId); Required(c.SaleId); PositiveMoney(c.RequestedAmountCentavos);
        if (c.SourceId != c.RefundId) throw new ArgumentException("Source-bound historical refund identity required");
        if (c.RefundBusinessDate == DateOnly.MinValue || c.RefundBusinessDate == DateOnly.MaxValue)
            throw new ArgumentException("Valid refund business date required");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_historical_refund_request", c.SourceId, c, async s =>
        {
            var sale = await s.One("""
                SELECT o.shift_id,o.state,sh.business_date
                FROM sales_order o JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
                WHERE o.branch_id=@branch AND o.sale_id=@sale FOR SHARE OF o,sh
                """, r => (ShiftId: r.GetGuid(0), State: r.GetString(1), Day: Day(r, 2)), ("sale", c.SaleId));
            if (sale.State == "Voided") throw new InvalidOperationException("Voided sale cannot be refunded");
            if (c.RefundBusinessDate < sale.Day) throw new ArgumentException("Refund business date cannot precede sale business date");

            var tenders = await s.Read("""
                SELECT t.tender_id,j.journal_id,t.kind,CASE WHEN t.kind='Cash' THEN 'CASH' ELSE upper(coalesce(t.channel,'')) END,
                  t.applied_centavos
                    - COALESCE((SELECT sum(sr.amount_centavos) FROM sales_reversal sr WHERE sr.branch_id=t.branch_id AND sr.original_tender_id=t.tender_id),0)
                    - COALESCE((SELECT sum(a.allocated_centavos) FROM erp_historical_refund_allocation a
                                JOIN erp_historical_refund hr ON hr.branch_id=a.branch_id AND hr.refund_id=a.refund_id
                                WHERE a.branch_id=t.branch_id AND a.tender_id=t.tender_id AND hr.state<>'Rejected'),0)
                FROM sales_tender t
                JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id
                  AND j.posting_type=CASE t.kind WHEN 'Cash' THEN 'tender_cash' WHEN 'ManualClearing' THEN 'tender_clearing' END
                  AND j.reversal_of IS NULL
                WHERE t.branch_id=@branch AND t.sale_id=@sale AND t.state='Confirmed' AND t.kind IN ('Cash','ManualClearing')
                ORDER BY t.tender_id FOR UPDATE OF t
                """, r => new TenderCapacity(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt64(4)), ("sale", c.SaleId));

            var plan = ComputeClearingFirstAllocation(tenders, c.RequestedAmountCentavos);
            long clearingTotal = plan.Where(x => x.Kind == "ManualClearing").Sum(x => x.AllocatedCentavos);
            long cashTotal = plan.Where(x => x.Kind == "Cash").Sum(x => x.AllocatedCentavos);

            string? fundingSource = null;
            Guid? fundingAccount = null;
            Guid? fundingShift = null;
            if (cashTotal > 0)
            {
                if (c.CashFundingSource is not ("CurrentDrawer" or "TreasuryCash") || c.FundingAccountId is not Guid fAcc || fAcc == Guid.Empty)
                    throw new ArgumentException("Explicit cash funding source (CurrentDrawer or TreasuryCash) and active funding account required");
                await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@acc AND active", r => r.GetGuid(0), ("acc", fAcc));
                if (c.CashFundingSource == "CurrentDrawer")
                {
                    if (c.FundingShiftId is not Guid fs || fs == Guid.Empty)
                        throw new ArgumentException("Open current funding shift required for CurrentDrawer cash refund");
                    await s.One("SELECT shift_id FROM sales_shift WHERE branch_id=@branch AND shift_id=@sh AND state='Open' FOR SHARE", r => r.GetGuid(0), ("sh", fs));
                    fundingShift = fs;
                }
                fundingSource = c.CashFundingSource;
                fundingAccount = fAcc;
            }
            else if (c.CashFundingSource is not null || c.FundingAccountId is not null)
            {
                throw new ArgumentException("Cash funding source applies only when cash component is refunded");
            }

            var evMap = (c.ChannelEvidence ?? Array.Empty<RefundChannelEvidence>()).ToDictionary(x => x.TenderId);
            if (evMap.Count != (c.ChannelEvidence?.Count ?? 0)) throw new ArgumentException("Duplicate channel evidence tender");
            foreach (var ev in evMap.Values)
            {
                if (!plan.Any(p => p.TenderId == ev.TenderId))
                    throw new InvalidOperationException("Refund channel evidence does not match clearing-first allocation plan");
            }

            var resolved = new List<(PlannedRefundAllocation Plan, string RefundChannel, string? Ref)>(plan.Count);
            foreach (var item in plan)
            {
                if (!evMap.TryGetValue(item.TenderId, out var ev))
                    throw new ArgumentException($"Channel evidence required for original tender {item.TenderId}");
                var reqCh = ev.RefundChannel?.Trim().ToUpperInvariant() ?? "";
                if (!string.Equals(reqCh, item.Channel, StringComparison.Ordinal))
                    throw new InvalidOperationException("Cross-channel refund substitution is prohibited; original payment channel required");
                string? extRef = null;
                if (item.Kind == "ManualClearing")
                {
                    extRef = FinanceReference(ev.ExternalReference ?? "");
                    if (await s.One("""
                        SELECT EXISTS(SELECT 1 FROM erp_historical_refund_allocation a
                          JOIN erp_historical_refund hr ON hr.branch_id=a.branch_id AND hr.refund_id=a.refund_id
                          WHERE a.branch_id=@branch AND a.external_reference=@ref AND hr.state<>'Rejected')
                        """, r => r.GetBoolean(0), ("ref", extRef)))
                        throw new InvalidOperationException("Duplicate clearing refund external reference");
                }
                else if (!string.IsNullOrWhiteSpace(ev.ExternalReference))
                {
                    throw new ArgumentException("Cash refund allocation does not take an external clearing reference");
                }
                resolved.Add((item, reqCh, extRef));
            }

            await s.Changed("""
                INSERT INTO erp_historical_refund(
                  branch_id,refund_id,sale_id,original_shift_id,refund_business_date,
                  requested_amount_centavos,clearing_amount_centavos,cash_amount_centavos,
                  cash_funding_source,funding_account_id,funding_shift_id,reason,state,requested_by,source_id)
                VALUES(@branch,@id,@sale,@osh,@day,@req,@clr,@cash,NULLIF(@fsrc,''),@facc,@fsh,@reason,'PendingApproval',@actor,@source)
                """,
                ("id", c.RefundId), ("sale", c.SaleId), ("osh", sale.ShiftId), ("day", c.RefundBusinessDate),
                ("req", c.RequestedAmountCentavos), ("clr", clearingTotal), ("cash", cashTotal),
                ("fsrc", fundingSource ?? ""), ("facc", fundingAccount), ("fsh", fundingShift),
                ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));

            foreach (var (item, reqCh, extRef) in resolved)
            {
                await s.Changed("""
                    INSERT INTO erp_historical_refund_allocation(
                      branch_id,refund_id,tender_id,original_journal_id,original_kind,original_channel,refund_channel,allocated_centavos,external_reference)
                    VALUES(@branch,@id,@tid,@j,@kind,@och,@rch,@amt,NULLIF(@ref,''))
                    """,
                    ("id", c.RefundId), ("tid", item.TenderId), ("j", item.OriginalJournalId),
                    ("kind", item.Kind), ("och", item.Channel), ("rch", reqCh),
                    ("amt", item.AllocatedCentavos), ("ref", extRef ?? ""));
            }
            return Document();
        }, ct);
    }

    public Task<ErpResult> DecideHistoricalRefundAsync(PlatformWork w, DecideHistoricalRefund c, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "approve_finance");
        Required(c.RefundId);
        if (c.SourceId == c.RefundId) throw new ArgumentException("Separate decision source identity required");
        c = c with { Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_historical_refund_decide", c.SourceId, c, async s =>
        {
            var header = await s.One("""
                SELECT refund_id,sale_id,refund_business_date,requested_amount_centavos,clearing_amount_centavos,cash_amount_centavos,
                  funding_account_id,state,requested_by
                FROM erp_historical_refund WHERE branch_id=@branch AND refund_id=@id FOR UPDATE
                """, r => (
                    Id: r.GetGuid(0), SaleId: r.GetGuid(1), Day: Day(r, 2),
                    Total: r.GetInt64(3), Clearing: r.GetInt64(4), Cash: r.GetInt64(5),
                    FundingAccount: NullableGuid(r, 6), State: r.GetString(7), RequestedBy: r.GetGuid(8)), ("id", c.RefundId));
            if (header.State != "PendingApproval") throw new InvalidOperationException("Historical refund already decided");
            if (header.RequestedBy == s.Actor) throw new UnauthorizedAccessException("Independent approval required for historical refund");

            if (!c.Approve)
            {
                await s.Changed("""
                    UPDATE erp_historical_refund
                    SET state='Rejected',approved_by=@actor,decision_source_id=@source,decision_reason=@reason,decided_at=now()
                    WHERE branch_id=@branch AND refund_id=@id AND state='PendingApproval'
                    """, ("actor", s.Actor), ("source", c.SourceId), ("reason", c.Reason), ("id", header.Id));
                return Document();
            }

            var allocs = await s.Read("""
                SELECT tender_id,original_journal_id,original_kind,original_channel,refund_channel,allocated_centavos
                FROM erp_historical_refund_allocation WHERE branch_id=@branch AND refund_id=@id ORDER BY tender_id
                """, r => (
                    TenderId: r.GetGuid(0), JournalId: r.GetGuid(1), Kind: r.GetString(2),
                    OrigCh: r.GetString(3), RefCh: r.GetString(4), Amount: r.GetInt64(5)), ("id", header.Id));
            if (allocs.Count == 0 || allocs.Sum(x => x.Amount) != header.Total)
                throw new InvalidOperationException("Historical refund allocation mismatch");

            var journalLines = new List<JournalLine>();
            foreach (var a in allocs)
            {
                var origLines = JournalRules.Validate(await Lines(s, a.JournalId), true);
                var origControl = origLines.Single(x => x.CreditCentavos > 0).AccountId;
                var origClearingOrCash = origLines.Single(x => x.DebitCentavos > 0).AccountId;
                // DR original tender control (revenue/clearing control), CR original clearing account (for electronic) or explicit authorized cash funding account (for cash)
                var creditAccount = a.Kind == "ManualClearing"
                    ? origClearingOrCash
                    : (header.FundingAccount ?? throw new InvalidOperationException("Missing explicit cash funding account"));
                if (origControl == creditAccount) throw new InvalidOperationException("Invalid refund posting accounts");
                journalLines.Add(new(origControl, a.Amount, 0));
                journalLines.Add(new(creditAccount, 0, a.Amount));
            }

            var journalId = await Journal(s, c.SourceId, header.SaleId, "historical_refund", header.Day, journalLines, null, null, null,
                $"Historical refund {header.Id:N}: {c.Reason}");

            await s.Changed("""
                UPDATE erp_historical_refund
                SET state='Executed',approved_by=@actor,decision_source_id=@source,decision_reason=@reason,journal_id=@journal,decided_at=now()
                WHERE branch_id=@branch AND refund_id=@id AND state='PendingApproval'
                """, ("actor", s.Actor), ("source", c.SourceId), ("reason", c.Reason), ("journal", journalId), ("id", header.Id));
            return Document(journalId);
        }, ct);
    }

    public async Task<List<HistoricalRefundRow>> HistoricalRefundsAsync(PlatformWork w, Guid? saleId, int limit, int offset, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "finance_read");
        var s = new Sql(w, ct);
        var headers = await s.Read("""
            SELECT refund_id,sale_id,original_shift_id,refund_business_date,requested_amount_centavos,clearing_amount_centavos,
              cash_amount_centavos,cash_funding_source,funding_account_id,state,reason,requested_by,approved_by,journal_id,
              decision_reason,created_at,decided_at
            FROM erp_historical_refund
            WHERE branch_id=@branch AND (@sale IS NULL OR sale_id=@sale)
            ORDER BY created_at DESC,refund_id DESC LIMIT @limit OFFSET @offset
            """, r => (
                Id: r.GetGuid(0), SaleId: r.GetGuid(1), OrigShift: r.GetGuid(2), Day: Day(r, 3),
                Req: r.GetInt64(4), Clr: r.GetInt64(5), Cash: r.GetInt64(6),
                Src: r.IsDBNull(7) ? null : r.GetString(7), Acc: NullableGuid(r, 8), State: r.GetString(9),
                Reason: r.GetString(10), ReqBy: r.GetGuid(11), AppBy: NullableGuid(r, 12), Journal: NullableGuid(r, 13),
                DecReason: r.IsDBNull(14) ? null : r.GetString(14), Created: new DateTimeOffset(r.GetDateTime(15), TimeSpan.Zero),
                Decided: r.IsDBNull(16) ? (DateTimeOffset?)null : new DateTimeOffset(r.GetDateTime(16), TimeSpan.Zero)),
            Page(limit, offset).Append(("sale", (object?)saleId)).ToArray());

        var rows = new List<HistoricalRefundRow>(headers.Count);
        foreach (var h in headers)
        {
            var allocs = await s.Read("""
                SELECT tender_id,original_journal_id,original_kind,original_channel,refund_channel,allocated_centavos,external_reference
                FROM erp_historical_refund_allocation WHERE branch_id=@branch AND refund_id=@id ORDER BY tender_id
                """, r => new HistoricalRefundAllocationRow(
                    r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5),
                    r.IsDBNull(6) ? null : r.GetString(6)), ("id", h.Id));
            rows.Add(new(h.Id, h.SaleId, h.OrigShift, h.Day, h.Req, h.Clr, h.Cash, h.Src, h.Acc, h.State, h.Reason,
                h.ReqBy, h.AppBy, h.Journal, h.DecReason, h.Created, h.Decided, allocs));
        }
        return rows;
    }

    private static RecordReturnRecovery NormalizeReturnRecovery(RecordReturnRecovery c)
    {
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.RecoveryId); Required(c.ApprovalId); Required(c.SaleId); Required(c.OriginalMovementId);
        Version(c.ExpectedStockVersion);
        if (c.SourceId != c.RecoveryId) throw new ArgumentException("Source-bound return recovery identity required");
        if (c.ApprovalId == c.SourceId) throw new ArgumentException("Distinct approval identity required");
        if (c.Condition is not ("Resellable" or "Damaged" or "Wasted" or "NotReturned"))
            throw new ArgumentException("Condition must be Resellable, Damaged, Wasted, or NotReturned");
        return c with { Quantity = Quantity(c.Quantity), Reason = FinanceReason(c.Reason) };
    }

    public Task<ErpResult> ApproveReturnRecoveryAsync(PlatformWork w, ApproveReturnRecovery c, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "approve_finance"); Required(c.RequesterId);
        c = c with { Command = NormalizeReturnRecovery(c.Command) };
        return Execute(w, "proc_approve_return_recovery", c.SourceId, c, async s =>
        {
            await IssueFinanceApproval(s, w, c.Command.ApprovalId, c.RequesterId, "return_recovery", c.Command);
            return Document();
        }, ct);
    }

    // R04-D14: Condition-based physical return recovery.
    // Only eligible non-recipe Resellable stock is restored at exact proportional historical cost (with full-return residual).
    // Damaged, Wasted, NotReturned restore zero stock. Recipe-driven consumed products NEVER restore ingredients automatically.
    public Task<ErpResult> RecordReturnRecoveryAsync(PlatformWork w, RecordReturnRecovery c, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "stock_manage");
        c = NormalizeReturnRecovery(c);

        return Execute(w, "proc_return_recovery", c.SourceId, c, async s =>
        {
            var approval = await ConsumeFinanceApproval(s, c.ApprovalId, "return_recovery", c);
            await RequireUnusedApproval(s, c.ApprovalId);
            var billJson = await s.One("SELECT bill_snapshot::text FROM sales_order WHERE branch_id=@branch AND sale_id=@sale FOR SHARE",
                r => r.GetString(0), ("sale", c.SaleId));

            var original = await s.One("""
                SELECT location_id,item_id,-quantity_delta,-value_delta_centavos,journal_id,subject_id,event_source
                FROM erp_stock_movement
                WHERE branch_id=@branch AND movement_id=@id AND subject_id=@sale AND effect_kind='consume'
                """, r => new Original(new(r.GetGuid(0), r.GetGuid(1)), r.GetDecimal(2), r.GetInt64(3), NullableGuid(r, 4), r.GetGuid(5), r.GetGuid(6)),
                ("id", c.OriginalMovementId), ("sale", c.SaleId));

            // Determine from immutable bill_snapshot whether this consumed item belongs to a recipe-driven product
            bool isRecipeProduct = false;
            using (var doc = JsonDocument.Parse(billJson))
            {
                if (doc.RootElement.TryGetProperty("lines", out var linesEl) && linesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var line in linesEl.EnumerateArray())
                    {
                        bool lineHasRecipe = line.TryGetProperty("recipeVersionId", out var rv) && rv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rv.GetString());
                        if (!lineHasRecipe) continue;
                        if (line.TryGetProperty("components", out var comps) && comps.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var comp in comps.EnumerateArray())
                            {
                                if (comp.TryGetProperty("itemId", out var itemEl) && itemEl.TryGetGuid(out var compItem) && compItem == original.Key.ItemId)
                                    isRecipeProduct = true;
                            }
                        }
                    }
                }
            }
            if (isRecipeProduct && c.Condition == "Resellable")
                throw new InvalidOperationException("No automatic ingredient recovery for consumed recipe products; classify as Damaged, Wasted, or NotReturned");

            var prior = await s.One("""
                SELECT COALESCE(sum(quantity),0), COALESCE(sum(historical_cost_centavos),0)::bigint
                FROM erp_return_recovery WHERE branch_id=@branch AND original_movement_id=@orig
                """, r => (Qty: r.GetDecimal(0), Cost: r.GetInt64(1)), ("orig", c.OriginalMovementId));
            decimal remainingQty = original.Quantity - prior.Qty;
            if (c.Quantity > remainingQty)
                throw new InvalidOperationException("Return recovery quantity exceeds remaining original consumed quantity");

            long remainingCost = checked(original.Cost - prior.Cost);
            long allocatedHistCost = c.Quantity == remainingQty
                ? remainingCost
                : (long)Math.Round((decimal)original.Cost * c.Quantity / original.Quantity, 0, MidpointRounding.AwayFromZero);
            if (allocatedHistCost > remainingCost) allocatedHistCost = remainingCost;

            long restoredCost = 0;
            Guid? returnMovementId = null;
            Guid? journalId = null;
            IReadOnlyList<StockEffect> effects = Empty;

            if (c.Condition == "Resellable")
            {
                restoredCost = allocatedHistCost;
                var b = await Load(s, original.Key); Expect(b, c.ExpectedStockVersion);
                var next = StockRules.ReturnConsumed(b.Stock, c.Quantity, restoredCost);
                if (restoredCost > 0)
                {
                    if (original.Journal is not Guid oldJournal) throw new InvalidOperationException("Missing original cost journal");
                    var origLines = JournalRules.Validate(await Lines(s, oldJournal), true);
                    var invAccount = origLines.Single(x => x.CreditCentavos > 0).AccountId;
                    var cogsAccount = origLines.Single(x => x.DebitCentavos > 0).AccountId;
                    journalId = await Journal(s, c.SourceId, c.OriginalMovementId, "stock_return", c.BusinessDate,
                        Pair(new(invAccount, cogsAccount), restoredCost), null, c.ApprovalId, approval.Manager, $"Resellable return recovery: {c.Reason}");
                }
                else
                {
                    await Automatic(s, c.SourceId, c.OriginalMovementId, "cost_of_goods", c.BusinessDate, 0);
                }
                var effect = await Move(s, original.Key, b, next, c.SourceId, "return", c.OriginalMovementId, c.OriginalMovementId, journalId, c.ApprovalId, approval.Manager, c.Reason);
                returnMovementId = effect.MovementId;
                effects = new[] { effect };
            }

            await s.Changed("""
                INSERT INTO erp_return_recovery(
                  branch_id,recovery_id,sale_id,original_movement_id,location_id,item_id,is_recipe_product,
                  condition,quantity,historical_cost_centavos,restored_cost_centavos,return_movement_id,journal_id,
                  business_date,reason,requested_by,approved_by,source_id)
                VALUES(@branch,@id,@sale,@orig,@loc,@item,@recipe,@cond,@qty,@hcost,@rcost,@retmov,@journal,@day,@reason,@req,@approver,@source)
                """,
                ("id", c.RecoveryId), ("sale", c.SaleId), ("orig", c.OriginalMovementId),
                ("loc", original.Key.LocationId), ("item", original.Key.ItemId), ("recipe", isRecipeProduct),
                ("cond", c.Condition), ("qty", c.Quantity), ("hcost", allocatedHistCost), ("rcost", restoredCost),
                ("retmov", returnMovementId), ("journal", journalId), ("day", c.BusinessDate),
                ("reason", c.Reason), ("req", s.Actor), ("approver", approval.Manager), ("source", c.SourceId));

            return new ErpResult(effects, journalId, restoredCost);
        }, ct);
    }

    public async Task<List<HistoricalRefundCandidateRow>> HistoricalRefundCandidatesAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "finance_read");
        var s = new Sql(w, ct);
        var orders = await s.Read("""
            SELECT o.sale_id, o.shift_id, sh.business_date, o.state,
              COALESCE((SELECT sum(t.applied_centavos) FROM sales_tender t
                        WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed' AND t.kind IN ('Cash','ManualClearing')), 0)
            FROM sales_order o
            JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
            WHERE o.branch_id=@branch AND o.state IN ('Fulfilled','Ready','Preparing','Confirmed')
              AND EXISTS (
                SELECT 1 FROM sales_tender t
                WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed' AND t.kind IN ('Cash','ManualClearing')
              )
            ORDER BY sh.business_date DESC, o.sale_id DESC LIMIT @limit OFFSET @offset
            """, r => (SaleId: r.GetGuid(0), ShiftId: r.GetGuid(1), Day: Day(r, 2), State: r.GetString(3), Total: r.GetInt64(4)),
            ("limit", Math.Clamp(limit, 1, 200)), ("offset", Math.Max(0, offset)));
        var result = new List<HistoricalRefundCandidateRow>(orders.Count);
        foreach (var o in orders)
        {
            var tenders = await s.Read("""
                SELECT t.tender_id, t.kind, CASE WHEN t.kind='Cash' THEN 'CASH' ELSE upper(coalesce(t.channel,'')) END,
                  t.applied_centavos
                    - COALESCE((SELECT sum(sr.amount_centavos) FROM sales_reversal sr WHERE sr.branch_id=t.branch_id AND sr.original_tender_id=t.tender_id),0)
                    - COALESCE((SELECT sum(a.allocated_centavos) FROM erp_historical_refund_allocation a
                                JOIN erp_historical_refund hr ON hr.branch_id=a.branch_id AND hr.refund_id=a.refund_id
                                WHERE a.branch_id=t.branch_id AND a.tender_id=t.tender_id AND hr.state<>'Rejected'),0)
                FROM sales_tender t
                WHERE t.branch_id=@branch AND t.sale_id=@sale AND t.state='Confirmed' AND t.kind IN ('Cash','ManualClearing')
                ORDER BY CASE WHEN t.kind='ManualClearing' THEN 0 ELSE 1 END, t.tender_id
                """, r => new HistoricalRefundCandidateTender(r.GetGuid(0), r.GetString(1), r.GetString(2), Math.Max(0, r.GetInt64(3))), ("sale", o.SaleId));
            long refundable = tenders.Sum(x => x.RemainingCentavos);
            if (refundable > 0)
                result.Add(new HistoricalRefundCandidateRow(o.SaleId, o.ShiftId, o.Day, o.State, o.Total, refundable, tenders.Where(x => x.RemainingCentavos > 0).ToArray()));
        }
        return result;
    }

    public Task<List<ReturnRecoveryRow>> ReturnRecoveriesAsync(PlatformWork w, Guid? saleId, int limit, int offset, CancellationToken ct)
    {
        HistoricalRefundEnabled(); Scope(w, "stock_read");
        return new Sql(w, ct).Read("""
            SELECT recovery_id,sale_id,original_movement_id,location_id,item_id,is_recipe_product,condition,
              quantity,historical_cost_centavos,restored_cost_centavos,return_movement_id,journal_id,
              business_date,reason,requested_by,approved_by,created_at
            FROM erp_return_recovery
            WHERE branch_id=@branch AND (@sale IS NULL OR sale_id=@sale)
            ORDER BY created_at DESC,recovery_id DESC LIMIT @limit OFFSET @offset
            """, r => new ReturnRecoveryRow(
                r.GetGuid(0), r.GetGuid(1), NullableGuid(r, 2), r.GetGuid(3), r.GetGuid(4), r.GetBoolean(5), r.GetString(6),
                r.GetDecimal(7), r.GetInt64(8), r.GetInt64(9), NullableGuid(r, 10), NullableGuid(r, 11), Day(r, 12),
                r.GetString(13), r.GetGuid(14), r.GetGuid(15), new DateTimeOffset(r.GetDateTime(16), TimeSpan.Zero)),
            Page(limit, offset).Append(("sale", (object?)saleId)).ToArray());
    }
}
