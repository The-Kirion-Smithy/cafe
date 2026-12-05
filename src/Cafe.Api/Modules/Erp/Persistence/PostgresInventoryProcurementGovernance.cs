using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record SaveStockAdjustmentPolicy(
    Guid SourceId, Guid RevisionId, Guid? ExpectedRevisionId,
    decimal MaxSelfAdjustQty, long MaxSelfAdjustCentavos, decimal InvestigationQty, long InvestigationCentavos,
    bool Enabled, string Reason);
public sealed record StockAdjustmentPolicyRow(
    Guid RevisionId, decimal MaxSelfAdjustQty, long MaxSelfAdjustCentavos, decimal InvestigationQty,
    long InvestigationCentavos, bool Enabled, string Reason);
public sealed record RecordStockDiscrepancyInvestigation(
    Guid SourceId, Guid InvestigationId, Guid RequestId, string RootCause, string Findings);

public sealed record StartCycleCount(
    Guid SourceId, Guid SessionId, string Mode, Guid LocationId, IReadOnlyList<Guid>? ItemIds, bool FreezeItems, string Reason);
public sealed record RecordCycleCountLine(Guid SourceId, Guid SessionId, Guid ItemId, decimal CountedQuantity);
public sealed record CloseCycleCount(Guid SourceId, Guid SessionId);
public sealed record CycleCountLineRow(
    Guid ItemId, decimal BaselineQty, long BaselineVersion, decimal? CountedQty,
    decimal ConcurrentNetDelta, decimal? AdjustedVariance, Guid? CountedBy);
public sealed record CycleCountSessionRow(
    Guid SessionId, string Mode, Guid LocationId, bool FreezeItems, string State, string Reason,
    Guid OpenedBy, Guid? ClosedBy, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, IReadOnlyList<CycleCountLineRow> Lines);

public sealed record SaveProcurementPolicy(
    Guid SourceId, Guid RevisionId, Guid? ExpectedRevisionId, Guid? SupplierId,
    long DirectPurchaseLimitCentavos, int ReceivingQtyToleranceBps, int ReceivingPriceToleranceBps,
    string ThreeWayMatchMode, long InvoiceVarianceToleranceCentavos, bool Enabled, string Reason);
public sealed record ProcurementPolicyRow(
    Guid RevisionId, Guid? SupplierId, long DirectPurchaseLimitCentavos, int ReceivingQtyToleranceBps,
    int ReceivingPriceToleranceBps, string ThreeWayMatchMode, long InvoiceVarianceToleranceCentavos,
    bool Enabled, string Reason);

public sealed record RecordDirectPurchase(
    Guid SourceId, Guid PurchaseId, Guid ApDocumentId, Guid SupplierId, StockKey Key,
    decimal Quantity, long CostCentavos, long ExpectedStockVersion, string SupplierReference,
    DateOnly BusinessDate, string Reason);

public sealed record ApproveReceivingVariance(
    Guid SourceId, Guid ApprovalId, Guid OrderId, Guid ReceiptId, decimal ActualQuantity,
    long ActualCostCentavos, Guid RequestedBy, string Reason);
public sealed record ReceiveOrderWithVariance(
    Guid SourceId, Guid OrderId, Guid ReceiptId, decimal ActualQuantity, long ActualCostCentavos,
    long ExpectedOrderVersion, long ExpectedStockVersion, DateOnly BusinessDate, Guid? VarianceApprovalId);

public sealed record ApproveThreeWayException(
    Guid SourceId, Guid ApprovalId, Guid InvoiceId, Guid ReceiptId, long InvoiceAmountCentavos,
    Guid RequestedBy, string Reason);
public sealed record MatchInvoiceThreeWay(
    Guid SourceId, Guid InvoiceId, Guid ReceiptId, Guid SupplierId, string SupplierReference,
    long AmountCentavos, DateOnly BusinessDate, Guid? VarianceAccountId, Guid? ExceptionApprovalId, string Reason);

public sealed partial class PostgresErpTransactions
{
    private static void GovernanceEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Inventory and procurement governance requires development/qualification profile");
#endif
    }

    // R04-D18: Stock adjustment thresholds & significant discrepancy investigation
    public Task<ErpResult> SaveStockAdjustmentPolicyAsync(PlatformWork w, SaveStockAdjustmentPolicy c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_finance"); Required(c.RevisionId);
        if (c.SourceId != c.RevisionId) throw new ArgumentException("Source-bound stock adjustment policy required");
        if (c.MaxSelfAdjustQty < 0 || c.MaxSelfAdjustCentavos < 0 || c.InvestigationQty < c.MaxSelfAdjustQty || c.InvestigationCentavos < c.MaxSelfAdjustCentavos)
            throw new ArgumentException("Valid non-decreasing adjustment thresholds required");
        c = c with { Reason = Label(c.Reason) };
        return Execute(w, "proc_stock_adjust_policy", c.SourceId, c, async s =>
        {
            var prior = await s.Read("SELECT revision_id FROM erp_stock_adjustment_policy p WHERE p.branch_id=@branch AND NOT EXISTS(SELECT 1 FROM erp_stock_adjustment_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)", r => r.GetGuid(0));
            if (prior.Count > 1 || (prior.Count == 0 ? null : (Guid?)prior[0]) != c.ExpectedRevisionId)
                throw new InvalidOperationException("Stock adjustment policy revision changed");
            await s.Changed("""
                INSERT INTO erp_stock_adjustment_policy(branch_id,revision_id,prior_revision_id,max_self_adjust_qty,max_self_adjust_centavos,investigation_qty,investigation_centavos,enabled,reason,source_id,actor)
                VALUES(@branch,@rev,@prior,@mq,@mc,@iq,@ic,@enabled,@reason,@source,@actor)
                """,
                ("rev", c.RevisionId), ("prior", c.ExpectedRevisionId), ("mq", c.MaxSelfAdjustQty), ("mc", c.MaxSelfAdjustCentavos),
                ("iq", c.InvestigationQty), ("ic", c.InvestigationCentavos), ("enabled", c.Enabled), ("reason", c.Reason), ("source", c.SourceId), ("actor", s.Actor));
            return Document();
        }, ct);
    }

    public Task<List<StockAdjustmentPolicyRow>> StockAdjustmentPoliciesAsync(PlatformWork w, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "stock_read");
        return new Sql(w, ct).Read("""
            SELECT p.revision_id,p.max_self_adjust_qty,p.max_self_adjust_centavos,p.investigation_qty,p.investigation_centavos,p.enabled,p.reason
            FROM erp_stock_adjustment_policy p WHERE p.branch_id=@branch
              AND NOT EXISTS(SELECT 1 FROM erp_stock_adjustment_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            """, r => new StockAdjustmentPolicyRow(r.GetGuid(0), r.GetDecimal(1), r.GetInt64(2), r.GetDecimal(3), r.GetInt64(4), r.GetBoolean(5), r.GetString(6)));
    }

    public Task<ErpResult> RecordStockDiscrepancyInvestigationAsync(PlatformWork w, RecordStockDiscrepancyInvestigation c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_finance"); Required(c.InvestigationId); Required(c.RequestId);
        if (c.SourceId != c.InvestigationId) throw new ArgumentException("Source-bound stock discrepancy investigation required");
        var root = Label(c.RootCause); var findings = FinanceReason(c.Findings);
        c = c with { RootCause = root, Findings = findings };
        return Execute(w, "proc_stock_discrepancy_investigation", c.SourceId, c, async s =>
        {
            var req = await s.One("SELECT requester_id,command_json FROM erp_stock_command WHERE branch_id=@branch AND request_id=@id",
                r => (Requester: r.GetGuid(0), Json: r.GetString(1)), ("id", c.RequestId));
            if (req.Requester == s.Actor) throw new UnauthorizedAccessException("Independent supervisor investigation required");
            var cmd = System.Text.Json.JsonSerializer.Deserialize<StockOperation>(req.Json, Json) ?? throw new InvalidOperationException("Invalid stored stock command");
            var plan = await PlanStock(s, cmd);
            decimal qty = Math.Abs(plan.Old.Stock.OnHand - plan.Next.OnHand);
            await s.Changed("""
                INSERT INTO erp_stock_discrepancy_investigation(branch_id,investigation_id,request_id,variance_qty,variance_centavos,root_cause,findings,investigated_by,source_id)
                VALUES(@branch,@id,@req,@qty,@cost,@root,@find,@actor,@source)
                """, ("id", c.InvestigationId), ("req", c.RequestId), ("qty", qty), ("cost", plan.Cost), ("root", c.RootCause), ("find", c.Findings), ("actor", s.Actor), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    private static async Task RequireStockDiscrepancyInvestigationIfSignificant(Sql s, Guid requestId, string kind, decimal qtyDelta, long costCentavos, Guid requester)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        if (kind is not ("count" or "waste")) return;
        var pol = await s.Read("""
            SELECT p.investigation_qty,p.investigation_centavos,p.enabled
            FROM erp_stock_adjustment_policy p WHERE p.branch_id=@branch
              AND NOT EXISTS(SELECT 1 FROM erp_stock_adjustment_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            """, r => (Qty: r.GetDecimal(0), Cost: r.GetInt64(1), Enabled: r.GetBoolean(2)));
        if (pol.Count == 1 && pol[0].Enabled && (qtyDelta > pol[0].Qty || costCentavos > pol[0].Cost))
        {
            if (!await s.One("SELECT EXISTS(SELECT 1 FROM erp_stock_discrepancy_investigation WHERE branch_id=@branch AND request_id=@id AND investigated_by<>@req)",
                r => r.GetBoolean(0), ("id", requestId), ("req", requester)))
                throw new InvalidOperationException("Significant inventory discrepancy requires independent investigation before approval");
        }
#else
        await Task.CompletedTask;
#endif
    }

    private static async Task EnsureNotFrozenByCycleCount(Sql s, StockKey key, string kind)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        if (kind == "count") return;
        if (await s.One("""
            SELECT EXISTS(
              SELECT 1 FROM erp_cycle_count_session cs
              JOIN erp_cycle_count_line cl ON cl.branch_id=cs.branch_id AND cl.session_id=cs.session_id
              WHERE cs.branch_id=@branch AND cs.state='Open' AND cs.freeze_items
                AND cs.location_id=@loc AND cl.item_id=@item
            )
            """, r => r.GetBoolean(0), ("loc", key.LocationId), ("item", key.ItemId)))
            throw new InvalidOperationException("Item is temporarily restricted by an open cycle count session");
#else
        await Task.CompletedTask;
#endif
    }

    // R04-D19: Full, selective, and continuous cycle counts with temporary freeze and concurrent movement accounting
    public Task<ErpResult> StartCycleCountAsync(PlatformWork w, StartCycleCount c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "stock_manage"); Required(c.SessionId); Required(c.LocationId);
        if (c.SourceId != c.SessionId) throw new ArgumentException("Source-bound cycle count session required");
        if (c.Mode is not ("Full" or "Selective" or "Continuous")) throw new ArgumentException("Mode must be Full, Selective, or Continuous");
        if (c.Mode == "Selective" && (c.ItemIds is null || c.ItemIds.Count == 0)) throw new ArgumentException("Selective cycle count requires target items");
        c = c with { Reason = Label(c.Reason) };
        return Execute(w, "proc_cycle_count_start", c.SourceId, c, async s =>
        {
            await s.Changed("""
                INSERT INTO erp_cycle_count_session(branch_id,session_id,mode,location_id,freeze_items,state,reason,opened_by,source_id)
                VALUES(@branch,@id,@mode,@loc,@freeze,'Open',@reason,@actor,@source)
                """, ("id", c.SessionId), ("mode", c.Mode), ("loc", c.LocationId), ("freeze", c.FreezeItems), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));

            var balances = c.Mode == "Full"
                ? await s.Read("SELECT item_id,quantity,version FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@loc ORDER BY item_id FOR SHARE",
                    r => (ItemId: r.GetGuid(0), Qty: r.GetDecimal(1), Ver: r.GetInt64(2)), ("loc", c.LocationId))
                : await LoadSelectedBalances(s, c.LocationId, c.ItemIds!);
            if (balances.Count == 0) throw new InvalidOperationException("No stock balances found for cycle count");
            foreach (var b in balances)
            {
                await s.Changed("INSERT INTO erp_cycle_count_line(branch_id,session_id,item_id,baseline_qty,baseline_version) VALUES(@branch,@sid,@item,@qty,@ver)",
                    ("sid", c.SessionId), ("item", b.ItemId), ("qty", b.Qty), ("ver", b.Ver));
            }
            return Document();
        }, ct);
    }

    private static async Task<List<(Guid ItemId, decimal Qty, long Ver)>> LoadSelectedBalances(Sql s, Guid locationId, IReadOnlyList<Guid> items)
    {
        var list = new List<(Guid, decimal, long)>();
        foreach (var item in items.Select(Required).Distinct().OrderBy(x => x))
            list.Add(await s.One("SELECT item_id,quantity,version FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@loc AND item_id=@item FOR SHARE",
                r => (r.GetGuid(0), r.GetDecimal(1), r.GetInt64(2)), ("loc", locationId), ("item", item)));
        return list;
    }

    public Task<ErpResult> RecordCycleCountLineAsync(PlatformWork w, RecordCycleCountLine c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "stock_manage"); Required(c.SessionId); Required(c.ItemId);
        if (!StockRules.Representable(c.CountedQuantity)) throw new ArgumentException("Valid nonnegative counted quantity required");
        return Execute(w, "proc_cycle_count_line", c.SourceId, c, async s =>
        {
            var sess = await s.One("SELECT location_id,state FROM erp_cycle_count_session WHERE branch_id=@branch AND session_id=@sid FOR UPDATE",
                r => (Loc: r.GetGuid(0), State: r.GetString(1)), ("sid", c.SessionId));
            if (sess.State != "Open") throw new InvalidOperationException("Cycle count session is closed");
            var line = await s.One("SELECT baseline_qty,baseline_version FROM erp_cycle_count_line WHERE branch_id=@branch AND session_id=@sid AND item_id=@item FOR UPDATE",
                r => (BaseQty: r.GetDecimal(0), BaseVer: r.GetInt64(1)), ("sid", c.SessionId), ("item", c.ItemId));
            // Account for ALL concurrent committed stock movements since baseline_version!
            var concurrentDelta = await s.One("""
                SELECT COALESCE(sum(quantity_delta),0) FROM erp_stock_movement
                WHERE branch_id=@branch AND location_id=@loc AND item_id=@item AND resulting_version>@bver
                """, r => r.GetDecimal(0), ("loc", sess.Loc), ("item", c.ItemId), ("bver", line.BaseVer));
            var expectedNow = line.BaseQty + concurrentDelta;
            var variance = c.CountedQuantity - expectedNow;
            await s.Changed("""
                UPDATE erp_cycle_count_line
                SET counted_qty=@cnt,concurrent_net_delta=@delta,adjusted_variance=@var,counted_by=@actor,counted_at=clock_timestamp()
                WHERE branch_id=@branch AND session_id=@sid AND item_id=@item
                """, ("cnt", c.CountedQuantity), ("delta", concurrentDelta), ("var", variance), ("actor", s.Actor), ("sid", c.SessionId), ("item", c.ItemId));
            return Document();
        }, ct);
    }

    public Task<ErpResult> CloseCycleCountAsync(PlatformWork w, CloseCycleCount c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_finance"); Required(c.SessionId);
        return Execute(w, "proc_cycle_count_close", c.SourceId, c, async s =>
        {
            var uncounted = await s.One("SELECT count(*) FROM erp_cycle_count_line WHERE branch_id=@branch AND session_id=@sid AND counted_qty IS NULL", r => r.GetInt64(0), ("sid", c.SessionId));
            if (uncounted > 0) throw new InvalidOperationException("All cycle count items must be counted before closing session");
            await s.Changed("UPDATE erp_cycle_count_session SET state='Closed',closed_by=@actor,closed_at=clock_timestamp() WHERE branch_id=@branch AND session_id=@sid AND state='Open'",
                ("actor", s.Actor), ("sid", c.SessionId));
            return Document();
        }, ct);
    }

    public async Task<List<CycleCountSessionRow>> CycleCountSessionsAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "stock_read");
        var s = new Sql(w, ct);
        var headers = await s.Read("""
            SELECT session_id,mode,location_id,freeze_items,state,reason,opened_by,closed_by,opened_at,closed_at
            FROM erp_cycle_count_session WHERE branch_id=@branch ORDER BY opened_at DESC LIMIT @limit OFFSET @offset
            """, r => (Id: r.GetGuid(0), Mode: r.GetString(1), Loc: r.GetGuid(2), Freeze: r.GetBoolean(3), State: r.GetString(4),
                Reason: r.GetString(5), OpenedBy: r.GetGuid(6), ClosedBy: NullableGuid(r, 7),
                OpenedAt: new DateTimeOffset(r.GetDateTime(8), TimeSpan.Zero),
                ClosedAt: r.IsDBNull(9) ? (DateTimeOffset?)null : new DateTimeOffset(r.GetDateTime(9), TimeSpan.Zero)), Page(limit, offset));
        var rows = new List<CycleCountSessionRow>(headers.Count);
        foreach (var h in headers)
        {
            var lines = await s.Read("""
                SELECT item_id,baseline_qty,baseline_version,counted_qty,concurrent_net_delta,adjusted_variance,counted_by
                FROM erp_cycle_count_line WHERE branch_id=@branch AND session_id=@sid ORDER BY item_id
                """, r => new CycleCountLineRow(r.GetGuid(0), r.GetDecimal(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetDecimal(3),
                    r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetDecimal(5), NullableGuid(r, 6)), ("sid", h.Id));
            rows.Add(new(h.Id, h.Mode, h.Loc, h.Freeze, h.State, h.Reason, h.OpenedBy, h.ClosedBy, h.OpenedAt, h.ClosedAt, lines));
        }
        return rows;
    }

    // R04-D21, R04-D22, R04-D23: Procurement pathway policy, direct purchase, receiving tolerances & three-way match
    public Task<ErpResult> SaveProcurementPolicyAsync(PlatformWork w, SaveProcurementPolicy c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_finance"); Required(c.RevisionId);
        if (c.SourceId != c.RevisionId) throw new ArgumentException("Source-bound procurement policy required");
        if (c.DirectPurchaseLimitCentavos < 0 || c.ReceivingQtyToleranceBps is < 0 or > 10000 || c.ReceivingPriceToleranceBps is < 0 or > 10000 || c.InvoiceVarianceToleranceCentavos < 0)
            throw new ArgumentOutOfRangeException(nameof(c));
        if (c.ThreeWayMatchMode is not ("Strict" or "Tolerance" or "SimplifiedDirect"))
            throw new ArgumentException("Valid three-way match mode required");
        c = c with { Reason = Label(c.Reason) };
        return Execute(w, "proc_procurement_policy", c.SourceId, c, async s =>
        {
            if (c.SupplierId is Guid sup)
                await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@sup AND supplier AND active FOR SHARE", r => r.GetGuid(0), ("sup", sup));
            var prior = await s.Read("""
                SELECT revision_id FROM erp_procurement_policy p
                WHERE p.branch_id=@branch AND p.supplier_id IS NOT DISTINCT FROM @sup
                  AND NOT EXISTS(SELECT 1 FROM erp_procurement_policy n WHERE n.branch_id=p.branch_id AND n.supplier_id IS NOT DISTINCT FROM p.supplier_id AND n.prior_revision_id=p.revision_id)
                """, r => r.GetGuid(0), ("sup", c.SupplierId));
            if (prior.Count > 1 || (prior.Count == 0 ? null : (Guid?)prior[0]) != c.ExpectedRevisionId)
                throw new InvalidOperationException("Procurement policy revision changed");
            await s.Changed("""
                INSERT INTO erp_procurement_policy(branch_id,revision_id,prior_revision_id,supplier_id,direct_purchase_limit_centavos,receiving_qty_tolerance_bps,receiving_price_tolerance_bps,three_way_match_mode,invoice_variance_tolerance_centavos,enabled,reason,source_id,actor)
                VALUES(@branch,@rev,@prior,@sup,@dlim,@qtol,@ptol,@mode,@itol,@enabled,@reason,@source,@actor)
                """,
                ("rev", c.RevisionId), ("prior", c.ExpectedRevisionId), ("sup", c.SupplierId), ("dlim", c.DirectPurchaseLimitCentavos),
                ("qtol", c.ReceivingQtyToleranceBps), ("ptol", c.ReceivingPriceToleranceBps), ("mode", c.ThreeWayMatchMode),
                ("itol", c.InvoiceVarianceToleranceCentavos), ("enabled", c.Enabled), ("reason", c.Reason), ("source", c.SourceId), ("actor", s.Actor));
            return Document();
        }, ct);
    }

    private static async Task<ProcurementPolicyRow?> ResolveProcurementPolicy(Sql s, Guid supplierId)
    {
        var rows = await s.Read("""
            SELECT p.revision_id,p.supplier_id,p.direct_purchase_limit_centavos,p.receiving_qty_tolerance_bps,
              p.receiving_price_tolerance_bps,p.three_way_match_mode,p.invoice_variance_tolerance_centavos,p.enabled,p.reason
            FROM erp_procurement_policy p
            WHERE p.branch_id=@branch AND (p.supplier_id=@sup OR p.supplier_id IS NULL)
              AND NOT EXISTS(SELECT 1 FROM erp_procurement_policy n WHERE n.branch_id=p.branch_id AND n.supplier_id IS NOT DISTINCT FROM p.supplier_id AND n.prior_revision_id=p.revision_id)
            ORDER BY CASE WHEN p.supplier_id IS NOT NULL THEN 0 ELSE 1 END ASC
            LIMIT 1
            """, r => new ProcurementPolicyRow(r.GetGuid(0), NullableGuid(r, 1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetInt64(6), r.GetBoolean(7), r.GetString(8)), ("sup", supplierId));
        return rows.SingleOrDefault();
    }

    public Task<List<ProcurementPolicyRow>> ProcurementPoliciesAsync(PlatformWork w, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "procurement_read");
        return new Sql(w, ct).Read("""
            SELECT p.revision_id,p.supplier_id,p.direct_purchase_limit_centavos,p.receiving_qty_tolerance_bps,
              p.receiving_price_tolerance_bps,p.three_way_match_mode,p.invoice_variance_tolerance_centavos,p.enabled,p.reason
            FROM erp_procurement_policy p
            WHERE p.branch_id=@branch
              AND NOT EXISTS(SELECT 1 FROM erp_procurement_policy n WHERE n.branch_id=p.branch_id AND n.supplier_id IS NOT DISTINCT FROM p.supplier_id AND n.prior_revision_id=p.revision_id)
            ORDER BY p.supplier_id NULLS FIRST
            """, r => new ProcurementPolicyRow(r.GetGuid(0), NullableGuid(r, 1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetInt64(6), r.GetBoolean(7), r.GetString(8)));
    }

    // R04-D21 & R04-D23 (direct pathway): preserves common inventory/MWA + GL + AP authority within configured spending threshold
    public Task<ErpResult> RecordDirectPurchaseAsync(PlatformWork w, RecordDirectPurchase c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "purchase_receive");
        Required(c.PurchaseId); Required(c.ApDocumentId); Required(c.SupplierId); Key(c.Key); Version(c.ExpectedStockVersion);
        PositiveMoney(c.CostCentavos);
        if (c.SourceId != c.PurchaseId) throw new ArgumentException("Source-bound direct purchase identity required");
        if (c.ApDocumentId == c.PurchaseId) throw new ArgumentException("Distinct AP document identity required");
        c = c with { Quantity = Quantity(c.Quantity), SupplierReference = FinanceReference(c.SupplierReference), Reason = FinanceReason(c.Reason) };

        return Execute(w, "proc_direct_purchase", c.SourceId, c, async s =>
        {
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@sup AND supplier AND active FOR SHARE", r => r.GetGuid(0), ("sup", c.SupplierId));
            var pol = await ResolveProcurementPolicy(s, c.SupplierId);
            if (pol is null || !pol.Enabled) throw new InvalidOperationException("Enabled procurement policy required for direct purchase");
            if (c.CostCentavos > pol.DirectPurchaseLimitCentavos)
                throw new InvalidOperationException("Amount exceeds direct purchase threshold; formal PR->PO->RR->Invoice pathway required");

            var b = await Load(s, c.Key); Expect(b, c.ExpectedStockVersion);
            var next = StockRules.Receive(b.Stock, c.Quantity, c.CostCentavos);
            var receiptJournal = await Automatic(s, c.SourceId, c.PurchaseId, "inventory_receipt", c.BusinessDate, c.CostCentavos)
                ?? throw new InvalidOperationException("Missing receipt journal");
            var effect = await Move(s, c.Key, b, next, c.SourceId, "receive", c.PurchaseId, null, receiptJournal);
            var apMap = await Mapped(s, "ap_invoice");
            var invoiceJournal = await Journal(s, c.ApDocumentId, c.ApDocumentId, "ap_invoice", c.BusinessDate, Pair(apMap, c.CostCentavos), null, null, null, $"Direct purchase {c.SupplierReference}: {c.Reason}");
            await s.Changed("INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES(@branch,@doc,@sup,'AP',@amt,@amt,0,@source,@j,@day,now())",
                ("doc", c.ApDocumentId), ("sup", c.SupplierId), ("amt", c.CostCentavos), ("source", c.ApDocumentId), ("j", invoiceJournal), ("day", c.BusinessDate));
            await s.Changed("""
                INSERT INTO erp_direct_purchase(branch_id,purchase_id,supplier_id,location_id,item_id,quantity,cost_centavos,supplier_reference,movement_id,receipt_journal_id,invoice_journal_id,ap_document_id,policy_revision_id,business_date,reason,actor,source_id)
                VALUES(@branch,@id,@sup,@loc,@item,@qty,@cost,@ref,@mov,@rj,@ij,@doc,@pol,@day,@reason,@actor,@source)
                """,
                ("id", c.PurchaseId), ("sup", c.SupplierId), ("loc", c.Key.LocationId), ("item", c.Key.ItemId),
                ("qty", c.Quantity), ("cost", c.CostCentavos), ("ref", c.SupplierReference), ("mov", effect.MovementId),
                ("rj", receiptJournal), ("ij", invoiceJournal), ("doc", c.ApDocumentId), ("pol", pol.RevisionId),
                ("day", c.BusinessDate), ("reason", c.Reason), ("actor", s.Actor), ("source", c.SourceId));
            return new ErpResult(new[] { effect }, invoiceJournal, c.CostCentavos);
        }, ct);
    }

    // R04-D22: Receiving quantity/price variance controls + independent approval beyond configured limits (original PO preserved!)
    public Task<ErpResult> ApproveReceivingVarianceAsync(PlatformWork w, ApproveReceivingVariance c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_purchase"); Required(c.ApprovalId); Required(c.OrderId); Required(c.ReceiptId); Required(c.RequestedBy);
        if (c.SourceId != c.ApprovalId) throw new ArgumentException("Source-bound variance approval required");
        if (c.RequestedBy == w.Scope.ActorId) throw new UnauthorizedAccessException("Independent approval required for receiving variance");
        if (c.ActualCostCentavos < 0) throw new ArgumentOutOfRangeException(nameof(c.ActualCostCentavos));
        c = c with { ActualQuantity = Quantity(c.ActualQuantity), Reason = FinanceReason(c.Reason) };
        return Execute(w, "proc_approve_recv_variance", c.SourceId, c, async s =>
        {
            await LoadPo(s, c.OrderId);
            await s.Changed("""
                INSERT INTO erp_receiving_variance_approval(branch_id,approval_id,order_id,receipt_id,actual_qty,actual_cost_centavos,requested_by,approved_by,reason,source_id)
                VALUES(@branch,@aid,@po,@rr,@qty,@cost,@req,@actor,@reason,@source)
                """, ("aid", c.ApprovalId), ("po", c.OrderId), ("rr", c.ReceiptId), ("qty", c.ActualQuantity), ("cost", c.ActualCostCentavos), ("req", c.RequestedBy), ("actor", s.Actor), ("reason", c.Reason), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public Task<ErpResult> ReceiveOrderWithVarianceAsync(PlatformWork w, ReceiveOrderWithVariance c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "purchase_receive"); Required(c.OrderId); Required(c.ReceiptId); Version(c.ExpectedOrderVersion); Version(c.ExpectedStockVersion);
        if (c.ActualCostCentavos < 0) throw new ArgumentOutOfRangeException(nameof(c.ActualCostCentavos));
        c = c with { ActualQuantity = Quantity(c.ActualQuantity) };
        return Execute(w, "proc_receipt_variance", c.SourceId, c, async s =>
        {
            var po = await LoadPo(s, c.OrderId);
            if (po.Version != c.ExpectedOrderVersion) throw new InvalidOperationException("PO version conflict");
            var pol = await ResolveProcurementPolicy(s, po.Supplier);
            int qtyTolBps = pol is { Enabled: true } ? pol.ReceivingQtyToleranceBps : 0;
            int priceTolBps = pol is { Enabled: true } ? pol.ReceivingPriceToleranceBps : 0;

            decimal remainingPoQty = Math.Max(0m, po.Quantity - po.Received);
            if (remainingPoQty == 0m) throw new InvalidOperationException("PO quantity already fulfilled; further purchases require a new approved order");
            decimal overQty = c.ActualQuantity > remainingPoQty ? c.ActualQuantity - remainingPoQty : 0m;
            int qtyVarBps = overQty == 0m ? 0 : (int)Math.Ceiling(overQty * 10000m / po.Quantity);
            long expectedCost = (long)Math.Round((decimal)po.Total * c.ActualQuantity / po.Quantity, 0, MidpointRounding.AwayFromZero);
            long costDiff = Math.Abs(checked(c.ActualCostCentavos - expectedCost));
            int priceVarBps = expectedCost == 0 ? (costDiff > 0 ? 10000 : 0) : (int)Math.Ceiling((decimal)costDiff * 10000m / expectedCost);

            bool exceeded = qtyVarBps > qtyTolBps || priceVarBps > priceTolBps;
            if (exceeded)
            {
                if (c.VarianceApprovalId is not Guid aid || aid == Guid.Empty)
                    throw new InvalidOperationException("Receiving quantity or price variance exceeds configured tolerance; independent approval required");
                await s.One("""
                    SELECT approval_id FROM erp_receiving_variance_approval
                    WHERE branch_id=@branch AND approval_id=@aid AND order_id=@po AND receipt_id=@rr
                      AND actual_qty=@qty AND actual_cost_centavos=@cost AND requested_by=@actor AND approved_by<>@actor
                    """, r => r.GetGuid(0), ("aid", aid), ("po", c.OrderId), ("rr", c.ReceiptId), ("qty", c.ActualQuantity), ("cost", c.ActualCostCentavos), ("actor", s.Actor));
            }

            var b = await Load(s, po.Key); Expect(b, c.ExpectedStockVersion);
            var next = StockRules.Receive(b.Stock, c.ActualQuantity, c.ActualCostCentavos);
            var j = await Automatic(s, c.SourceId, c.ReceiptId, "inventory_receipt", c.BusinessDate, c.ActualCostCentavos);
            var effect = await Move(s, po.Key, b, next, c.SourceId, "receive", c.ReceiptId, null, j);

            // Record immutable variance evidence before its canonical receipt. The PO commitment stays unchanged.
            await s.Changed("""
                INSERT INTO erp_receiving_variance(branch_id,receipt_id,order_id,expected_qty,actual_qty,expected_cost_centavos,actual_cost_centavos,qty_variance_bps,price_variance_bps,exceeded_tolerance,approval_id,movement_id,journal_id,business_date,actor)
                VALUES(@branch,@rr,@po,@eq,@aq,@ec,@ac,@qvb,@pvb,@exc,@aid,@mov,@j,@day,@actor)
                """,
                ("rr", c.ReceiptId), ("po", c.OrderId), ("eq", Math.Min(remainingPoQty, c.ActualQuantity)), ("aq", c.ActualQuantity),
                ("ec", expectedCost), ("ac", c.ActualCostCentavos), ("qvb", qtyVarBps), ("pvb", priceVarBps),
                ("exc", exceeded), ("aid", exceeded ? c.VarianceApprovalId : null), ("mov", effect.MovementId), ("j", j), ("day", c.BusinessDate), ("actor", s.Actor));
            await s.Changed("INSERT INTO erp_receiving_report(branch_id,receipt_id,order_id,supplier_id,quantity,cost_centavos,movement_id,source_id,actor,business_date,created_at) VALUES(@branch,@id,@po,@supplier,@q,@cost,@movement,@source,@actor,@day,now())",
                ("id", c.ReceiptId), ("po", c.OrderId), ("supplier", po.Supplier), ("q", c.ActualQuantity), ("cost", c.ActualCostCentavos), ("movement", effect.MovementId), ("source", c.SourceId), ("actor", s.Actor), ("day", c.BusinessDate));
            await s.Changed("UPDATE erp_purchase_order SET received_qty=@qty,received_centavos=@cost,version=version+1 WHERE branch_id=@branch AND order_id=@id AND version=@version",
                ("qty", checked(po.Received + c.ActualQuantity)), ("cost", checked(po.ReceivedCost + c.ActualCostCentavos)), ("id", c.OrderId), ("version", c.ExpectedOrderVersion));
            return new ErpResult(new[] { effect }, j, c.ActualCostCentavos);
        }, ct);
    }

    // R04-D23: Configurable three-way match (PO <-> RR <-> Supplier Invoice) with variance tolerances & independent exception approval
    public Task<ErpResult> ApproveThreeWayExceptionAsync(PlatformWork w, ApproveThreeWayException c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "approve_finance"); Required(c.ApprovalId); Required(c.InvoiceId); Required(c.ReceiptId); Required(c.RequestedBy); PositiveMoney(c.InvoiceAmountCentavos);
        if (c.SourceId != c.ApprovalId) throw new ArgumentException("Source-bound three-way exception approval required");
        if (c.RequestedBy == w.Scope.ActorId) throw new UnauthorizedAccessException("Independent approval required for three-way match exception");
        c = c with { Reason = FinanceReason(c.Reason) };
        return Execute(w, "proc_approve_3way_exception", c.SourceId, c, async s =>
        {
            await s.One("SELECT receipt_id FROM erp_receiving_report WHERE branch_id=@branch AND receipt_id=@rr", r => r.GetGuid(0), ("rr", c.ReceiptId));
            await s.Changed("""
                INSERT INTO erp_three_way_exception_approval(branch_id,approval_id,invoice_id,receipt_id,invoice_amount_centavos,requested_by,approved_by,reason,source_id)
                VALUES(@branch,@aid,@inv,@rr,@amt,@req,@actor,@reason,@source)
                """, ("aid", c.ApprovalId), ("inv", c.InvoiceId), ("rr", c.ReceiptId), ("amt", c.InvoiceAmountCentavos), ("req", c.RequestedBy), ("actor", s.Actor), ("reason", c.Reason), ("source", c.SourceId));
            return Document();
        }, ct);
    }

    public Task<ErpResult> MatchInvoiceThreeWayAsync(PlatformWork w, MatchInvoiceThreeWay c, CancellationToken ct)
    {
        GovernanceEnabled(); Scope(w, "ap_invoice"); Required(c.InvoiceId); Required(c.ReceiptId); Required(c.SupplierId); PositiveMoney(c.AmountCentavos);
        c = c with { SupplierReference = FinanceReference(c.SupplierReference), Reason = FinanceReason(c.Reason) };
        return Execute(w, "proc_invoice_3way", c.SourceId, c, async s =>
        {
            var rr = await s.One("""
                SELECT rr.order_id,rr.supplier_id,rr.cost_centavos,rr.movement_id,rr.source_id,po.total_centavos
                FROM erp_receiving_report rr JOIN erp_purchase_order po ON po.branch_id=rr.branch_id AND po.order_id=rr.order_id
                WHERE rr.branch_id=@branch AND rr.receipt_id=@rr FOR UPDATE OF po
                """, r => (OrderId: r.GetGuid(0), SupplierId: r.GetGuid(1), Cost: r.GetInt64(2), MovementId: r.GetGuid(3), SourceId: r.GetGuid(4), PoTotal: r.GetInt64(5)), ("rr", c.ReceiptId));
            if (rr.SupplierId != c.SupplierId) throw new InvalidOperationException("Invoice supplier does not match receiving report");
            if (await s.One("SELECT EXISTS(SELECT 1 FROM erp_supplier_return WHERE branch_id=@branch AND receipt_id=@rr) OR EXISTS(SELECT 1 FROM erp_supplier_invoice WHERE branch_id=@branch AND receipt_id=@rr) OR EXISTS(SELECT 1 FROM erp_three_way_match WHERE branch_id=@branch AND receipt_id=@rr)", r => r.GetBoolean(0), ("rr", c.ReceiptId)))
                throw new InvalidOperationException("Receipt already invoiced or returned");

            var pol = await ResolveProcurementPolicy(s, c.SupplierId);
            string mode = pol is { Enabled: true } ? pol.ThreeWayMatchMode : "Strict";
            long tol = (pol is { Enabled: true } && mode == "Tolerance") ? pol.InvoiceVarianceToleranceCentavos : 0;
            long variance = checked(c.AmountCentavos - rr.Cost);
            long absVar = Math.Abs(variance);
            bool exceeded = absVar > tol;

            if (exceeded)
            {
                if (c.ExceptionApprovalId is not Guid aid || aid == Guid.Empty)
                    throw new InvalidOperationException("Three-way invoice variance exceeds configured tolerance; independent exception approval required");
                await s.One("""
                    SELECT approval_id FROM erp_three_way_exception_approval
                    WHERE branch_id=@branch AND approval_id=@aid AND invoice_id=@inv AND receipt_id=@rr
                      AND invoice_amount_centavos=@amt AND requested_by=@actor AND approved_by<>@actor
                    """, r => r.GetGuid(0), ("aid", aid), ("inv", c.InvoiceId), ("rr", c.ReceiptId), ("amt", c.AmountCentavos), ("actor", s.Actor));
            }

            var apMap = await Mapped(s, "ap_invoice");
            if (rr.Cost > 0)
            {
                var originalJournal = await s.One("SELECT journal_id FROM erp_stock_movement WHERE branch_id=@branch AND movement_id=@movement AND subject_id=@receipt AND event_source=@source AND effect_kind='receive' AND value_delta_centavos=@amount AND journal_id IS NOT NULL", r=>r.GetGuid(0), ("movement",rr.MovementId), ("receipt",c.ReceiptId), ("source",rr.SourceId), ("amount",rr.Cost));
                var original = await OriginalPair(s, originalJournal, rr.SourceId, c.ReceiptId, "inventory_receipt", rr.Cost);
                if (apMap.Debit != original.Credit) throw new InvalidOperationException("Invoice does not clear original receipt control account");
            }
            var lines = new List<JournalLine>();
            if (variance == 0)
            {
                lines.Add(new(apMap.Debit, c.AmountCentavos, 0));
                lines.Add(new(apMap.Credit, 0, c.AmountCentavos));
            }
            else
            {
                if (c.VarianceAccountId is not Guid vAcc || vAcc == Guid.Empty || vAcc == apMap.Debit || vAcc == apMap.Credit)
                    throw new ArgumentException("Active distinct purchase price variance account required when invoice differs from receipt");
                if (rr.Cost > 0) lines.Add(new(apMap.Debit, rr.Cost, 0)); // clear exact RR accrual
                if (variance > 0) lines.Add(new(vAcc, variance, 0)); // unfavorable variance DR
                else lines.Add(new(vAcc, 0, -variance)); // favorable variance CR
                lines.Add(new(apMap.Credit, 0, c.AmountCentavos)); // recognize full AP invoice liability
            }

            var journalId = await Journal(s, c.SourceId, c.InvoiceId, "ap_invoice", c.BusinessDate, lines, null, null, null, $"Three-way match {c.SupplierReference}: {c.Reason}");
            await s.Changed("INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES(@branch,@id,@sup,'AP',@amt,@amt,0,@source,@j,@day,now())",
                ("id", c.InvoiceId), ("sup", c.SupplierId), ("amt", c.AmountCentavos), ("source", c.SourceId), ("j", journalId), ("day", c.BusinessDate));
            await s.Changed("""
                INSERT INTO erp_three_way_match(branch_id,invoice_id,order_id,receipt_id,po_total_centavos,rr_cost_centavos,invoice_amount_centavos,variance_centavos,exceeded_tolerance,approval_id,journal_id,reason,actor)
                VALUES(@branch,@inv,@po,@rr,@poTot,@rrCost,@invAmt,@var,@exc,@aid,@j,@reason,@actor)
                """,
                ("inv", c.InvoiceId), ("po", rr.OrderId), ("rr", c.ReceiptId), ("poTot", rr.PoTotal), ("rrCost", rr.Cost),
                ("invAmt", c.AmountCentavos), ("var", variance), ("exc", exceeded), ("aid", exceeded ? c.ExceptionApprovalId : null),
                ("j", journalId), ("reason", c.Reason), ("actor", s.Actor));
            return Document(journalId);
        }, ct);
    }
}
