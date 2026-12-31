using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record PopupStallRow(
    Guid StallId,
    string Name,
    string Venue,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string Status,
    Guid LocationId,
    string LocationName,
    Guid DrawerId,
    Guid TerminalId,
    string RegisterLabel,
    string FulfillmentStyle,
    IReadOnlyList<Guid>? MenuVariantIds,
    string Notes,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    int StockedItemCount,
    long StockValueCentavos,
    int OpenShiftCount,
    int ClosedShiftCount);

public sealed record PopupStallTransferRow(
    Guid TransferId,
    Guid StallId,
    string Direction,
    Guid SourceLocationId,
    string SourceLocationName,
    Guid DestinationLocationId,
    string DestinationLocationName,
    int LineCount,
    long TransferCostCentavos,
    long WasteCostCentavos,
    Guid? TransferJournalId,
    Guid? WasteJournalId,
    DateOnly BusinessDate,
    string Reason,
    DateTimeOffset CreatedAt);

public sealed record PopupStallSummary(
    PopupStallRow Stall,
    IReadOnlyList<StockRow> StockBalances,
    IReadOnlyList<PopupStallTransferRow> Transfers,
    int OrderCount,
    long GrossSalesCentavos,
    long ConsumedCostCentavos,
    long SpoilageWasteCentavos,
    long NetProfitCentavos,
    long CashTenderCentavos,
    long ElectronicTenderCentavos);

public sealed record CreatePopupStall(
    Guid SourceId,
    Guid StallId,
    Guid LocationId,
    Guid DrawerId,
    Guid TerminalId,
    string Name,
    string Venue,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string FulfillmentStyle,
    long OpeningFloatCentavos,
    IReadOnlyList<Guid>? MenuVariantIds,
    string Notes);

public sealed record UpdatePopupStall(
    Guid SourceId,
    Guid StallId,
    long ExpectedVersion,
    string Name,
    string Venue,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string FulfillmentStyle,
    IReadOnlyList<Guid>? MenuVariantIds,
    string Notes);

public sealed record PopupStockLine(Guid ItemId, decimal Quantity);

public sealed record LoadPopupStallStock(
    Guid SourceId,
    Guid TransferId,
    Guid StallId,
    Guid SourceLocationId,
    DateOnly BusinessDate,
    IReadOnlyList<PopupStockLine> Lines,
    string Reason);

public sealed record PopupReturnLine(Guid ItemId, decimal ReturnQuantity, decimal WasteQuantity);

public sealed record ReturnPopupStallStock(
    Guid SourceId,
    Guid TransferId,
    Guid StallId,
    Guid DestinationLocationId,
    DateOnly BusinessDate,
    IReadOnlyList<PopupReturnLine> Lines,
    string Reason);

public sealed record ClosePopupStall(
    Guid SourceId,
    Guid StallId,
    long ExpectedVersion,
    string Reason);

public sealed partial class PostgresErpTransactions
{
    private static string NormalizeStallName(string? value)
    {
        var s = value?.Trim() ?? "";
        if (s.Length is < 1 or > 120) throw new ArgumentException("Stall name required (1–120 characters)");
        return s;
    }

    private static string NormalizeStallVenue(string? value)
    {
        var s = value?.Trim() ?? "";
        if (s.Length > 160) throw new ArgumentException("Venue too long (max 160 characters)");
        return s;
    }

    private static string NormalizeStallNotes(string? value)
    {
        var s = value?.Trim() ?? "";
        if (s.Length > 500) throw new ArgumentException("Notes too long (max 500 characters)");
        return s;
    }

    private static string NormalizeFulfillmentStyle(string? value)
    {
        var s = string.IsNullOrWhiteSpace(value) ? "DirectCounter" : value.Trim();
        if (s is not ("KitchenBoard" or "DirectCounter"))
            throw new ArgumentException("Fulfillment style must be DirectCounter or KitchenBoard");
        return s;
    }

    private static IReadOnlyList<Guid>? NormalizeMenuVariants(IReadOnlyList<Guid>? ids)
    {
        if (ids is null) return null;
        if (ids.Count > 200) throw new ArgumentException("Too many stall menu variants (max 200)");
        var distinct = ids.Select(Required).Distinct().ToArray();
        return distinct.Length == 0 ? null : distinct;
    }

    private static IReadOnlyList<Guid>? ParseMenuVariants(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return JsonSerializer.Deserialize<List<Guid>>(raw, Json);
    }

    private static PopupStallRow StallRowFrom(System.Data.Common.DbDataReader r) => new(
        r.GetGuid(0),
        r.GetString(1),
        r.GetString(2),
        r.GetFieldValue<DateOnly>(3),
        r.GetFieldValue<DateOnly>(4),
        r.GetString(5),
        r.GetGuid(6),
        r.GetString(7),
        r.GetGuid(8),
        r.GetGuid(9),
        r.GetString(10),
        r.GetString(11),
        r.IsDBNull(12) ? null : ParseMenuVariants(r.GetString(12)),
        r.GetString(13),
        r.GetInt64(14),
        new DateTimeOffset(r.GetDateTime(15), TimeSpan.Zero),
        r.IsDBNull(16) ? null : new DateTimeOffset(r.GetDateTime(16), TimeSpan.Zero),
        r.GetInt32(17),
        r.GetInt64(18),
        r.GetInt32(19),
        r.GetInt32(20));

    private const string PopupStallSelect = """
        SELECT st.stall_id, st.name, st.venue, st.starts_on, st.ends_on, st.status,
               st.location_id, l.name, st.drawer_id, st.terminal_id,
               COALESCE(NULLIF(trim(reg.label), ''), st.name),
               reg.fulfillment_style, st.menu_variant_ids::text, st.notes, st.version,
               st.created_at, st.closed_at,
               COALESCE((SELECT count(*)::int FROM erp_stock_balance b WHERE b.branch_id=st.branch_id AND b.location_id=st.location_id AND b.quantity>0), 0),
               COALESCE((SELECT sum(b.value_centavos)::bigint FROM erp_stock_balance b WHERE b.branch_id=st.branch_id AND b.location_id=st.location_id), 0),
               COALESCE((SELECT count(*)::int FROM sales_shift sh WHERE sh.branch_id=st.branch_id AND sh.drawer_id=st.drawer_id AND sh.state<>'Closed'), 0),
               COALESCE((SELECT count(*)::int FROM sales_shift sh WHERE sh.branch_id=st.branch_id AND sh.drawer_id=st.drawer_id AND sh.state='Closed'), 0)
        FROM sales_popup_stall st
        JOIN erp_location l ON l.branch_id=st.branch_id AND l.location_id=st.location_id
        JOIN sales_register reg ON reg.branch_id=st.branch_id AND reg.drawer_id=st.drawer_id
        """;

    public Task<List<PopupStallRow>> PopupStallsAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        if (!((w.Scope.Feature == "erp" && w.Scope.Action == "stock_read") || (w.Scope.Feature == "sales" && w.Scope.Action == "shift.read")))
            throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read(
            PopupStallSelect + " WHERE st.branch_id=@branch ORDER BY CASE st.status WHEN 'Active' THEN 0 WHEN 'Draft' THEN 1 ELSE 2 END, st.starts_on DESC, st.created_at DESC LIMIT @limit OFFSET @offset",
            StallRowFrom,
            Page(limit, offset));
    }

    public async Task<PopupStallSummary> PopupStallSummaryAsync(PlatformWork w, Guid stallId, CancellationToken ct)
    {
        if (!((w.Scope.Feature == "erp" && w.Scope.Action == "stock_read") || (w.Scope.Feature == "sales" && w.Scope.Action == "report.read")))
            throw new UnauthorizedAccessException();
        Required(stallId);
        var s = new Sql(w, ct);
        var stall = await s.One(
            PopupStallSelect + " WHERE st.branch_id=@branch AND st.stall_id=@id",
            StallRowFrom,
            ("id", stallId));
        var balances = await s.Read(
            "SELECT location_id,item_id,quantity,reserved,allocated,value_centavos,version FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@loc ORDER BY item_id",
            r => new StockRow(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetInt64(5), r.GetInt64(6)),
            ("loc", stall.LocationId));
        var transfers = await s.Read("""
            SELECT t.transfer_id, t.stall_id, t.direction, t.source_location_id, sl.name,
                   t.destination_location_id, dl.name, t.line_count, t.transfer_cost_centavos,
                   t.waste_cost_centavos, t.transfer_journal_id, t.waste_journal_id,
                   t.business_date, t.reason, t.created_at
            FROM sales_popup_stall_transfer t
            JOIN erp_location sl ON sl.branch_id=t.branch_id AND sl.location_id=t.source_location_id
            JOIN erp_location dl ON dl.branch_id=t.branch_id AND dl.location_id=t.destination_location_id
            WHERE t.branch_id=@branch AND t.stall_id=@id
            ORDER BY t.created_at DESC, t.transfer_id
            LIMIT 100
            """,
            r => new PopupStallTransferRow(
                r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetString(4),
                r.GetGuid(5), r.GetString(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9),
                NullableGuid(r, 10), NullableGuid(r, 11), r.GetFieldValue<DateOnly>(12),
                r.GetString(13), new DateTimeOffset(r.GetDateTime(14), TimeSpan.Zero)),
            ("id", stallId));

        var salesStats = await s.One("""
            WITH paid_orders AS (
              SELECT o.sale_id, (o.bill_snapshot->>'total')::bigint AS total_centavos
              FROM sales_order o
              JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
              WHERE o.branch_id=@branch AND sh.drawer_id=@drawer AND o.state<>'Voided'
                AND COALESCE((SELECT sum(td.applied_centavos) FROM sales_tender td WHERE td.branch_id=o.branch_id AND td.sale_id=o.sale_id AND td.state='Confirmed'), 0) = (o.bill_snapshot->>'total')::bigint
            ),
            refunds AS (
              SELECT
                COALESCE(sum(r.requested_amount_centavos), 0)::bigint AS total_refund,
                COALESCE(sum(r.cash_amount_centavos), 0)::bigint AS cash_refund,
                COALESCE(sum(r.clearing_amount_centavos), 0)::bigint AS clearing_refund
              FROM erp_historical_refund r
              JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.original_shift_id
              WHERE r.branch_id=@branch AND sh.drawer_id=@drawer AND r.state='Executed'
            )
            SELECT
              (SELECT count(*)::int FROM paid_orders),
              GREATEST(0, COALESCE((SELECT sum(total_centavos) FROM paid_orders), 0) - (SELECT total_refund FROM refunds))::bigint,
              GREATEST(0, COALESCE((SELECT sum(td.applied_centavos) FROM sales_tender td JOIN paid_orders po ON po.sale_id=td.sale_id WHERE td.branch_id=@branch AND td.state='Confirmed' AND td.kind='Cash'), 0) - (SELECT cash_refund FROM refunds))::bigint,
              GREATEST(0, COALESCE((SELECT sum(td.applied_centavos) FROM sales_tender td JOIN paid_orders po ON po.sale_id=td.sale_id WHERE td.branch_id=@branch AND td.state='Confirmed' AND td.kind<>'Cash'), 0) - (SELECT clearing_refund FROM refunds))::bigint
            """,
            r => (Orders: r.GetInt32(0), Gross: r.GetInt64(1), Cash: r.GetInt64(2), Electronic: r.GetInt64(3)),
            ("drawer", stall.DrawerId));

        var costStats = await s.One("""
            SELECT
              COALESCE(sum(CASE WHEN effect_kind='consume' THEN -value_delta_centavos WHEN effect_kind='return' THEN -value_delta_centavos ELSE 0 END), 0)::bigint,
              COALESCE(sum(CASE WHEN effect_kind IN ('waste','popup_waste','count') THEN -value_delta_centavos ELSE 0 END), 0)::bigint
            FROM erp_stock_movement
            WHERE branch_id=@branch AND location_id=@loc
            """,
            r => (Consumed: r.GetInt64(0), Waste: r.GetInt64(1)),
            ("loc", stall.LocationId));

        long netProfit = checked(salesStats.Gross - costStats.Consumed - costStats.Waste);
        return new PopupStallSummary(
            stall, balances, transfers,
            salesStats.Orders, salesStats.Gross, costStats.Consumed, costStats.Waste,
            netProfit, salesStats.Cash, salesStats.Electronic);
    }

    private static async Task RequireSalesRegisterGovernanceAsync(PlatformWork w, Sql s, bool requireCashPolicy, CancellationToken ct)
    {
        var salesEnabled = await s.One(
            "SELECT EXISTS(SELECT 1 FROM branch_features WHERE \"BranchId\"=@branch AND \"Feature\"='sales' AND \"Enabled\"=true)",
            r => r.GetBoolean(0));
        if (!salesEnabled) throw new UnauthorizedAccessException("Sales module must be enabled on this branch");
        if (!await IamPolicy.HasGrantAsync(w.Db, w.Scope.ActorId, w.Scope.BranchId, "sales", "register.manage", ct))
            throw new UnauthorizedAccessException("Register management authority (sales:register.manage) is required");
        if (requireCashPolicy && !await IamPolicy.HasGrantAsync(w.Db, w.Scope.ActorId, w.Scope.BranchId, "sales", "approve-cash-operation", ct))
            throw new UnauthorizedAccessException("Cash policy authority (sales:approve-cash-operation) is required");
    }

    public Task<ErpResult> CreatePopupStallAsync(PlatformWork w, CreatePopupStall c, CancellationToken ct)
    {
        Scope(w, "stock_setup");
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.StallId); Required(c.LocationId); Required(c.DrawerId); Required(c.TerminalId);
        var name = NormalizeStallName(c.Name);
        var venue = NormalizeStallVenue(c.Venue);
        var notes = NormalizeStallNotes(c.Notes);
        var fulfillment = NormalizeFulfillmentStyle(c.FulfillmentStyle);
        if (c.EndsOn < c.StartsOn) throw new ArgumentException("End date must be on or after start date");
        if (c.OpeningFloatCentavos < 0) throw new ArgumentOutOfRangeException(nameof(c.OpeningFloatCentavos));
        var variants = NormalizeMenuVariants(c.MenuVariantIds);
        c = c with { Name = name, Venue = venue, Notes = notes, FulfillmentStyle = fulfillment, MenuVariantIds = variants };

        return Execute(w, "proc_popup_stall_create", c.SourceId, c, async s =>
        {
            await RequireSalesRegisterGovernanceAsync(w, s, requireCashPolicy: true, ct);
            if (variants is not null)
            {
                var activeCount = await s.One(
                    "SELECT count(*)::int FROM sales_catalog WHERE branch_id=@branch AND variant_id=ANY(@ids) AND enabled",
                    r => r.GetInt32(0), ("ids", variants.ToArray()));
                if (activeCount != variants.Count) throw new InvalidOperationException("All selected stall menu items must be enabled branch catalog variants");
            }
            var locLabel = ("Pop-Up · " + name);
            if (locLabel.Length > 100) locLabel = locLabel[..100];
            var regLabel = locLabel;
            await s.Changed(
                "INSERT INTO erp_location(branch_id,location_id,name,active,version,location_kind) VALUES(@branch,@id,@name,true,0,'popup_stall')",
                ("id", c.LocationId), ("name", locLabel));
            await s.Changed(
                "INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled,label,operating_mode,stock_location_id,fulfillment_style) VALUES(@branch,@drawer,@terminal,true,@label,'PopUp',@loc,@fulfill)",
                ("drawer", c.DrawerId), ("terminal", c.TerminalId), ("label", regLabel), ("loc", c.LocationId), ("fulfill", fulfillment));

            var floatRev = Guid.NewGuid();
            await s.Changed(
                "INSERT INTO sales_opening_float_policy(branch_id,revision_id,prior_revision_id,drawer_id,amount_centavos,enabled,reason,actor,funding_mode,allow_additional_funding) VALUES(@branch,@rev,NULL,@drawer,@amt,true,@reason,@actor,'FixedFloat',false)",
                ("rev", floatRev), ("drawer", c.DrawerId), ("amt", c.OpeningFloatCentavos), ("reason", "Pop-up stall opening float"), ("actor", s.Actor));
            var closeRev = Guid.NewGuid();
            await s.Changed(
                "INSERT INTO sales_closing_disposition_policy(branch_id,revision_id,prior_revision_id,drawer_id,mode,enabled,reason,actor,retained_float_centavos) VALUES(@branch,@rev,NULL,@drawer,'FullTurnover',true,@reason,@actor,0)",
                ("rev", closeRev), ("drawer", c.DrawerId), ("reason", "Pop-up stall full turnover close"), ("actor", s.Actor));

            await s.Changed("""
                INSERT INTO sales_popup_stall(branch_id,stall_id,name,venue,starts_on,ends_on,status,location_id,drawer_id,terminal_id,menu_variant_ids,notes,created_by,created_at,version)
                VALUES(@branch,@id,@name,@venue,@starts,@ends,'Active',@loc,@drawer,@terminal,NULLIF(@variants,'')::jsonb,@notes,@actor,now(),0)
                """,
                ("id", c.StallId), ("name", name), ("venue", venue), ("starts", c.StartsOn), ("ends", c.EndsOn),
                ("loc", c.LocationId), ("drawer", c.DrawerId), ("terminal", c.TerminalId),
                ("variants", variants is null ? "" : JsonSerializer.Serialize(variants, Json)),
                ("notes", notes), ("actor", s.Actor));
            return Document();
        }, ct);
    }

    public Task<ErpResult> UpdatePopupStallAsync(PlatformWork w, UpdatePopupStall c, CancellationToken ct)
    {
        Scope(w, "stock_setup");
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.StallId); Version(c.ExpectedVersion);
        var name = NormalizeStallName(c.Name);
        var venue = NormalizeStallVenue(c.Venue);
        var notes = NormalizeStallNotes(c.Notes);
        var fulfillment = NormalizeFulfillmentStyle(c.FulfillmentStyle);
        if (c.EndsOn < c.StartsOn) throw new ArgumentException("End date must be on or after start date");
        var variants = NormalizeMenuVariants(c.MenuVariantIds);
        c = c with { Name = name, Venue = venue, Notes = notes, FulfillmentStyle = fulfillment, MenuVariantIds = variants };

        return Execute(w, "proc_popup_stall_update", c.SourceId, c, async s =>
        {
            await RequireSalesRegisterGovernanceAsync(w, s, requireCashPolicy: false, ct);
            var cur = await s.One(
                """
                SELECT st.status,st.location_id,st.drawer_id,st.version,r.fulfillment_style
                FROM sales_popup_stall st
                JOIN sales_register r ON r.branch_id=st.branch_id AND r.drawer_id=st.drawer_id
                WHERE st.branch_id=@branch AND st.stall_id=@id FOR UPDATE OF st, r
                """,
                r => (Status: r.GetString(0), Loc: r.GetGuid(1), Drawer: r.GetGuid(2), Version: r.GetInt64(3), FulfillmentStyle: r.GetString(4)),
                ("id", c.StallId));
            if (cur.Status == "Closed") throw new InvalidOperationException("Closed pop-up stall cannot be edited");
            if (cur.Version != c.ExpectedVersion) throw new InvalidOperationException("Pop-up stall version conflict");
            if (!string.Equals(cur.FulfillmentStyle, fulfillment, StringComparison.Ordinal))
            {
                var hasOpenShift = await s.One(
                    "SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id=@branch AND drawer_id=@drawer AND state<>'Closed')",
                    r => r.GetBoolean(0), ("drawer", cur.Drawer));
                if (hasOpenShift) throw new InvalidOperationException("Close all open pop-up shifts before changing fulfillment style");
            }
            if (variants is not null)
            {
                var activeCount = await s.One(
                    "SELECT count(*)::int FROM sales_catalog WHERE branch_id=@branch AND variant_id=ANY(@ids) AND enabled",
                    r => r.GetInt32(0), ("ids", variants.ToArray()));
                if (activeCount != variants.Count) throw new InvalidOperationException("All selected stall menu items must be enabled branch catalog variants");
            }
            var label = ("Pop-Up · " + name);
            if (label.Length > 100) label = label[..100];
            await s.Changed(
                "UPDATE sales_register SET label=@label,fulfillment_style=@fulfill WHERE branch_id=@branch AND drawer_id=@drawer",
                ("label", label), ("fulfill", fulfillment), ("drawer", cur.Drawer));
            await s.Changed(
                "UPDATE erp_location SET name=@name,version=version+1 WHERE branch_id=@branch AND location_id=@loc",
                ("name", label), ("loc", cur.Loc));
            await s.Changed("""
                UPDATE sales_popup_stall
                SET name=@name, venue=@venue, starts_on=@starts, ends_on=@ends,
                    menu_variant_ids=NULLIF(@variants,'')::jsonb, notes=@notes, version=version+1
                WHERE branch_id=@branch AND stall_id=@id AND version=@ver
                """,
                ("name", name), ("venue", venue), ("starts", c.StartsOn), ("ends", c.EndsOn),
                ("variants", variants is null ? "" : JsonSerializer.Serialize(variants, Json)),
                ("notes", notes), ("id", c.StallId), ("ver", c.ExpectedVersion));
            return Document();
        }, ct);
    }

    public Task<ErpResult> LoadPopupStallStockAsync(PlatformWork w, LoadPopupStallStock c, CancellationToken ct)
    {
        Scope(w, "stock_manage");
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.TransferId); Required(c.StallId); Required(c.SourceLocationId);
        var reason = FinanceReason(c.Reason);
        if (c.Lines is null || c.Lines.Count is < 1 or > 100) throw new ArgumentException("Provide 1–100 stock lines to load");
        var normalizedLines = c.Lines.Select(l =>
        {
            ArgumentNullException.ThrowIfNull(l);
            return new PopupStockLine(Required(l.ItemId), Quantity(l.Quantity));
        }).OrderBy(l => l.ItemId).ToArray();
        if (normalizedLines.Select(l => l.ItemId).Distinct().Count() != normalizedLines.Length)
            throw new ArgumentException("Duplicate items in stall load-out list");
        c = c with { Lines = normalizedLines, Reason = reason };

        return Execute(w, "proc_popup_stall_load", c.SourceId, c, async s =>
        {
            var stall = await s.One(
                "SELECT status,location_id,name FROM sales_popup_stall WHERE branch_id=@branch AND stall_id=@id FOR UPDATE",
                r => (Status: r.GetString(0), Loc: r.GetGuid(1), Name: r.GetString(2)),
                ("id", c.StallId));
            if (stall.Status != "Active") throw new InvalidOperationException("Pop-up stall must be active to load stock");
            if (stall.Loc == c.SourceLocationId) throw new ArgumentException("Source main location must differ from pop-up stall location");
            await s.One("SELECT location_id FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active FOR SHARE", r => r.GetGuid(0), ("id", c.SourceLocationId));
            await s.One("SELECT location_id FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active FOR SHARE", r => r.GetGuid(0), ("id", stall.Loc));
            await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE", r => r.GetGuid(0), ("day", c.BusinessDate));
            var inv = await Mapped(s, "inventory_receipt");
            await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active", r => r.GetGuid(0), ("id", inv.Debit));

            var planned = new List<(StockKey Src, Balance SrcOld, StockBalance SrcNext, StockKey Dst, Balance DstOld, StockBalance DstNext, long Cost)>();
            long totalCost = 0;
            bool srcFirst = c.SourceLocationId.CompareTo(stall.Loc) < 0;
            foreach (var line in normalizedLines)
            {
                var srcKey = new StockKey(c.SourceLocationId, line.ItemId);
                var dstKey = new StockKey(stall.Loc, line.ItemId);
                await ActiveKey(s, srcKey);
                await EnsureNotFrozenByCycleCount(s, srcKey, "transfer");
                await EnsureNotFrozenByCycleCount(s, dstKey, "transfer");
                await s.Run(
                    "INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@branch,@loc,@item,0,0,0,0,0) ON CONFLICT(branch_id,location_id,item_id) DO NOTHING",
                    ("loc", dstKey.LocationId), ("item", dstKey.ItemId));
                Balance srcBal, dstBal;
                if (srcFirst) { srcBal = await Load(s, srcKey); dstBal = await Load(s, dstKey); }
                else { dstBal = await Load(s, dstKey); srcBal = await Load(s, srcKey); }
                var removed = RemoveAvailable(srcBal, line.Quantity);
                var dstNext = StockRules.Receive(dstBal.Stock, line.Quantity, removed.CostCentavos);
                totalCost = checked(totalCost + removed.CostCentavos);
                planned.Add((srcKey, srcBal, removed.Balance, dstKey, dstBal, dstNext, removed.CostCentavos));
            }

            Guid? journalId = null;
            if (totalCost > 0)
            {
                var lines = new[] { new JournalLine(inv.Debit, totalCost, 0), new JournalLine(inv.Debit, 0, totalCost) };
                journalId = await Journal(s, c.TransferId, c.StallId, "stock_transfer", c.BusinessDate, lines, null, null, null, $"Pop-up load-out ({stall.Name}): {reason}");
            }

            var effects = new List<StockEffect>();
            foreach (var p in planned)
            {
                effects.Add(await Move(s, p.Src, p.SrcOld, p.SrcNext, c.TransferId, "popup_load_out", c.StallId, null, journalId, null, null, $"Pop-up load-out ({stall.Name}): {reason}"));
                effects.Add(await Move(s, p.Dst, p.DstOld, p.DstNext, c.TransferId, "popup_load_in", c.StallId, null, journalId, null, null, $"Pop-up load-out ({stall.Name}): {reason}"));
            }

            await s.Changed("""
                INSERT INTO sales_popup_stall_transfer(branch_id,transfer_id,stall_id,direction,source_location_id,destination_location_id,line_count,transfer_cost_centavos,waste_cost_centavos,transfer_journal_id,waste_journal_id,business_date,reason,actor,created_at)
                VALUES(@branch,@tid,@sid,'load',@src,@dst,@cnt,@tcost,0,@tjid,NULL,@day,@reason,@actor,now())
                """,
                ("tid", c.TransferId), ("sid", c.StallId), ("src", c.SourceLocationId), ("dst", stall.Loc),
                ("cnt", normalizedLines.Length), ("tcost", totalCost), ("tjid", journalId),
                ("day", c.BusinessDate), ("reason", reason), ("actor", s.Actor));

            return new ErpResult(effects, journalId, totalCost);
        }, ct);
    }

    public Task<ErpResult> ReturnPopupStallStockAsync(PlatformWork w, ReturnPopupStallStock c, CancellationToken ct)
    {
        Scope(w, "stock_manage");
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.TransferId); Required(c.StallId); Required(c.DestinationLocationId);
        var reason = FinanceReason(c.Reason);
        if (c.Lines is null || c.Lines.Count is < 1 or > 100) throw new ArgumentException("Provide 1–100 stock lines to reconcile");
        var normalizedLines = c.Lines.Select(l =>
        {
            ArgumentNullException.ThrowIfNull(l);
            var itemId = Required(l.ItemId);
            if (!StockRules.Representable(l.ReturnQuantity) || l.ReturnQuantity < 0) throw new ArgumentException("Invalid return quantity");
            if (!StockRules.Representable(l.WasteQuantity) || l.WasteQuantity < 0) throw new ArgumentException("Invalid waste quantity");
            if (l.ReturnQuantity == 0 && l.WasteQuantity == 0) throw new ArgumentException("Each line must specify return or waste quantity");
            return new PopupReturnLine(itemId, l.ReturnQuantity, l.WasteQuantity);
        }).OrderBy(l => l.ItemId).ToArray();
        if (normalizedLines.Select(l => l.ItemId).Distinct().Count() != normalizedLines.Length)
            throw new ArgumentException("Duplicate items in stall return list");
        c = c with { Lines = normalizedLines, Reason = reason };

        return Execute(w, "proc_popup_stall_return", c.SourceId, c, async s =>
        {
            var stall = await s.One(
                "SELECT status,location_id,drawer_id,name FROM sales_popup_stall WHERE branch_id=@branch AND stall_id=@id FOR UPDATE",
                r => (Status: r.GetString(0), Loc: r.GetGuid(1), Drawer: r.GetGuid(2), Name: r.GetString(3)),
                ("id", c.StallId));
            if (stall.Status != "Active") throw new InvalidOperationException("Pop-up stall must be active to return stock");
            if (stall.Loc == c.DestinationLocationId) throw new ArgumentException("Return destination must differ from pop-up stall location");
            var hasOpenShift = await s.One(
                "SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id=@branch AND drawer_id=@drawer AND state<>'Closed')",
                r => r.GetBoolean(0), ("drawer", stall.Drawer));
            if (hasOpenShift) throw new InvalidOperationException("Close all open pop-up stall shifts before returning leftover stock");

            await s.One("SELECT location_id FROM erp_location WHERE branch_id=@branch AND location_id=@id AND active FOR SHARE", r => r.GetGuid(0), ("id", c.DestinationLocationId));
            await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE", r => r.GetGuid(0), ("day", c.BusinessDate));

            var inv = await Mapped(s, "inventory_receipt");
            await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active", r => r.GetGuid(0), ("id", inv.Debit));

            bool anyWaste = normalizedLines.Any(x => x.WasteQuantity > 0);
            Mapping? lossMap = null;
            if (anyWaste)
            {
                if (!await IamPolicy.HasGrantAsync(w.Db, w.Scope.ActorId, w.Scope.BranchId, "erp", "approve_finance", ct))
                    throw new UnauthorizedAccessException("Finance approval authority (erp:approve_finance) is required to write off pop-up spoilage waste");
                var loss = await Mapped(s, "stock_waste");
                if (loss.Credit != inv.Debit || loss.Debit == loss.Credit)
                    throw new InvalidOperationException("Loss must clear approved inventory control account");
                await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active", r => r.GetGuid(0), ("id", loss.Debit));
                lossMap = loss;
            }

            var returnPlans = new List<(StockKey Src, Balance SrcOld, StockBalance SrcNext, StockKey Dst, Balance DstOld, StockBalance DstNext, long Cost)>();
            var wastePlans = new List<(StockKey Src, Balance SrcOld, StockBalance SrcNext, long Cost)>();
            long totalReturnCost = 0, totalWasteCost = 0;
            bool stallFirst = stall.Loc.CompareTo(c.DestinationLocationId) < 0;

            foreach (var line in normalizedLines)
            {
                var stallKey = new StockKey(stall.Loc, line.ItemId);
                var dstKey = new StockKey(c.DestinationLocationId, line.ItemId);
                await ActiveKey(s, stallKey);
                await EnsureNotFrozenByCycleCount(s, stallKey, "transfer");
                Balance curBal;
                Balance? dstBal = null;
                if (line.ReturnQuantity > 0)
                {
                    await EnsureNotFrozenByCycleCount(s, dstKey, "transfer");
                    await s.Run(
                        "INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@branch,@loc,@item,0,0,0,0,0) ON CONFLICT(branch_id,location_id,item_id) DO NOTHING",
                        ("loc", dstKey.LocationId), ("item", dstKey.ItemId));
                    if (stallFirst) { curBal = await Load(s, stallKey); dstBal = await Load(s, dstKey); }
                    else { dstBal = await Load(s, dstKey); curBal = await Load(s, stallKey); }
                }
                else
                {
                    curBal = await Load(s, stallKey);
                }

                if (line.ReturnQuantity > 0)
                {
                    var retRemoved = RemoveAvailable(curBal, line.ReturnQuantity);
                    var dstNext = StockRules.Receive(dstBal!.Stock, line.ReturnQuantity, retRemoved.CostCentavos);
                    totalReturnCost = checked(totalReturnCost + retRemoved.CostCentavos);
                    returnPlans.Add((stallKey, curBal, retRemoved.Balance, dstKey, dstBal, dstNext, retRemoved.CostCentavos));
                    curBal = new Balance(retRemoved.Balance, curBal.Allocated, checked(curBal.Version + 1));
                }

                if (line.WasteQuantity > 0)
                {
                    var wasteRemoved = RemoveAvailable(curBal, line.WasteQuantity);
                    totalWasteCost = checked(totalWasteCost + wasteRemoved.CostCentavos);
                    wastePlans.Add((stallKey, curBal, wasteRemoved.Balance, wasteRemoved.CostCentavos));
                }
            }

            Guid? transferJournalId = null;
            if (totalReturnCost > 0)
            {
                var lines = new[] { new JournalLine(inv.Debit, totalReturnCost, 0), new JournalLine(inv.Debit, 0, totalReturnCost) };
                transferJournalId = await Journal(s, c.TransferId, c.StallId, "stock_transfer", c.BusinessDate, lines, null, null, null, $"Pop-up return to main ({stall.Name}): {reason}");
            }

            Guid wasteSourceId = Guid.NewGuid();
            Guid? wasteJournalId = null;
            if (totalWasteCost > 0 && lossMap is not null)
            {
                wasteJournalId = await Journal(s, wasteSourceId, c.StallId, "stock_waste", c.BusinessDate, Pair(lossMap, totalWasteCost), null, null, null, $"Pop-up teardown waste ({stall.Name}): {reason}");
            }

            var effects = new List<StockEffect>();
            foreach (var p in returnPlans)
            {
                effects.Add(await Move(s, p.Src, p.SrcOld, p.SrcNext, c.TransferId, "popup_return_out", c.StallId, null, transferJournalId, null, null, $"Pop-up return ({stall.Name}): {reason}"));
                effects.Add(await Move(s, p.Dst, p.DstOld, p.DstNext, c.TransferId, "popup_return_in", c.StallId, null, transferJournalId, null, null, $"Pop-up return ({stall.Name}): {reason}"));
            }
            foreach (var wp in wastePlans)
            {
                effects.Add(await Move(s, wp.Src, wp.SrcOld, wp.SrcNext, wasteSourceId, "popup_waste", c.StallId, null, wasteJournalId, null, null, $"Pop-up waste ({stall.Name}): {reason}"));
            }

            await s.Changed("""
                INSERT INTO sales_popup_stall_transfer(branch_id,transfer_id,stall_id,direction,source_location_id,destination_location_id,line_count,transfer_cost_centavos,waste_cost_centavos,transfer_journal_id,waste_journal_id,business_date,reason,actor,created_at)
                VALUES(@branch,@tid,@sid,'return',@src,@dst,@cnt,@tcost,@wcost,@tjid,@wjid,@day,@reason,@actor,now())
                """,
                ("tid", c.TransferId), ("sid", c.StallId), ("src", stall.Loc), ("dst", c.DestinationLocationId),
                ("cnt", normalizedLines.Length), ("tcost", totalReturnCost), ("wcost", totalWasteCost),
                ("tjid", transferJournalId), ("wjid", wasteJournalId),
                ("day", c.BusinessDate), ("reason", reason), ("actor", s.Actor));

            return new ErpResult(effects, transferJournalId ?? wasteJournalId, checked(totalReturnCost + totalWasteCost));
        }, ct);
    }

    public Task<ErpResult> ClosePopupStallAsync(PlatformWork w, ClosePopupStall c, CancellationToken ct)
    {
        Scope(w, "stock_manage");
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId); Required(c.StallId); Version(c.ExpectedVersion);
        var reason = FinanceReason(c.Reason);
        c = c with { Reason = reason };

        return Execute(w, "proc_popup_stall_close", c.SourceId, c, async s =>
        {
            await RequireSalesRegisterGovernanceAsync(w, s, requireCashPolicy: false, ct);
            var cur = await s.One(
                "SELECT status,location_id,drawer_id,version FROM sales_popup_stall WHERE branch_id=@branch AND stall_id=@id FOR UPDATE",
                r => (Status: r.GetString(0), Loc: r.GetGuid(1), Drawer: r.GetGuid(2), Version: r.GetInt64(3)),
                ("id", c.StallId));
            if (cur.Status == "Closed") throw new InvalidOperationException("Pop-up stall is already closed");
            if (cur.Version != c.ExpectedVersion) throw new InvalidOperationException("Pop-up stall version conflict");

            var hasOpenShift = await s.One(
                "SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id=@branch AND drawer_id=@drawer AND state<>'Closed')",
                r => r.GetBoolean(0), ("drawer", cur.Drawer));
            if (hasOpenShift) throw new InvalidOperationException("Close all open pop-up shifts before closing the stall");

            var hasStock = await s.One(
                "SELECT EXISTS(SELECT 1 FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@loc AND (quantity<>0 OR reserved<>0 OR allocated<>0 OR value_centavos<>0))",
                r => r.GetBoolean(0), ("loc", cur.Loc));
            if (hasStock) throw new InvalidOperationException("Return remaining stall stock to main inventory or write off spoilage before closing the stall");

            await s.Changed("UPDATE sales_register SET enabled=false WHERE branch_id=@branch AND drawer_id=@drawer", ("drawer", cur.Drawer));
            await s.Changed("UPDATE erp_location SET active=false,version=version+1 WHERE branch_id=@branch AND location_id=@loc", ("loc", cur.Loc));
            await s.Changed(
                "UPDATE sales_popup_stall SET status='Closed',closed_at=now(),version=version+1 WHERE branch_id=@branch AND stall_id=@id AND version=@ver",
                ("id", c.StallId), ("ver", c.ExpectedVersion));
            return Document();
        }, ct);
    }
}
