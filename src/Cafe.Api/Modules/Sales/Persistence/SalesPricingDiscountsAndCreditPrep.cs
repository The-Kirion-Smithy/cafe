using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record PublishPriceSchedule(
    Guid SourceId, Guid PriceId, Guid VariantId, string Scope, string Channel,
    long UnitCentavos, DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool Enabled, string Reason);
public sealed record PriceScheduleRow(
    Guid PriceId, Guid VariantId, string Scope, string Channel, long UnitCentavos,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, bool Enabled, string Reason);

public sealed record PublishDiscountGovernance(
    Guid SourceId, Guid RevisionId, Guid? ExpectedRevisionId, int MaxCombinedBps,
    long? MaxCombinedCentavos, long MinSellingPriceCentavos, bool AllowStackingDefault,
    long DiscretionaryApprovalThresholdCentavos, bool Enabled, string Reason);
public sealed record DiscountGovernanceRow(
    Guid RevisionId, int MaxCombinedBps, long? MaxCombinedCentavos, long MinSellingPriceCentavos,
    bool AllowStackingDefault, long DiscretionaryApprovalThresholdCentavos, bool Enabled, string Reason);

public sealed record PublishDiscountRule(
    Guid SourceId, Guid RuleId, string Code, string Name, string Kind,
    int PercentageBps, long FixedCentavos, int MinQuantity, Guid? VariantId, Guid? CustomerId,
    DateOnly? EffectiveFrom, DateOnly? EffectiveTo, int Priority, bool Stackable,
    string? CompatibilityGroup, bool RequiresApproval, long? MaxDiscountCentavos, bool Enabled, string Reason);
public sealed record DiscountRuleRow(
    Guid RuleId, string Code, string Name, string Kind, int PercentageBps, long FixedCentavos,
    int MinQuantity, Guid? VariantId, Guid? CustomerId, DateOnly? EffectiveFrom, DateOnly? EffectiveTo,
    int Priority, bool Stackable, string? CompatibilityGroup, bool RequiresApproval, long? MaxDiscountCentavos,
    bool Enabled, string Reason);

public sealed record ApproveDiscretionaryDiscount(
    Guid SourceId, Guid ApprovalId, Guid ShiftId, Guid RequestedBy, long MaxDiscountCentavos, string Reason);
public sealed record DiscountApprovalRow(
    Guid ApprovalId, Guid ShiftId, Guid RequestedBy, Guid ApprovedBy,
    long MaxDiscountCentavos, string Reason, Guid? ConsumedSaleId,
    DateTimeOffset CreatedAt, bool CurrentApproverEligible);

public sealed record ConfirmPricedCart(
    Custody Custody, Guid SaleId, IReadOnlyList<CartLine> Lines, string Channel = "Counter",
    Guid? CustomerId = null, IReadOnlyList<Guid>? DiscountRuleIds = null, Guid? DiscountApprovalId = null,
    DateOnly? PricingBusinessDate = null);

public sealed record AppliedDiscountSnapshot(Guid RuleId, string Code, string Kind, long AmountCentavos, int Priority);

public sealed record PublishCreditPrepPolicy(
    Guid SourceId, Guid RevisionId, Guid? ExpectedRevisionId, bool Enabled, long MaxOrderCreditCentavos, string Reason);
public sealed record CreditPrepPolicyRow(Guid RevisionId, bool Enabled, long MaxOrderCreditCentavos, string Reason);

public sealed record ProposeCreditPreparation(
    Guid SourceId, Guid ProposalId, Custody Custody, Guid SaleId, long SaleVersion,
    Guid CustomerId, Guid? PriorProposalId, string Reason);
public sealed record CreditPrepProposalRow(
    Guid ProposalId, Guid SaleId, long SaleVersion, Guid CustomerId, string CustomerName,
    long ProposedAmountCentavos, Guid RequestedBy, string Reason, DateTimeOffset CreatedAt);

public sealed record AuthorizeCreditPreparation(
    Guid SourceId, Guid EntitlementId, Guid SaleId, long SaleVersion, Guid CustomerId,
    Guid ArDocumentId, long ExpectedCreditPolicyVersion, string Reference, string Reason,
    Guid? ProposalId = null);
public sealed record CreditPrepEntitlementRow(
    Guid EntitlementId, Guid SaleId, Guid CustomerId, Guid PolicyRevisionId, Guid ArDocumentId,
    Guid ArJournalId, long AuthorizedAmountCentavos, Guid RequestedBy, Guid ApprovedBy, string Reason, DateTimeOffset CreatedAt);

public sealed partial class SalesTransactions
{
    public Task<MutationOutcome> PublishPriceScheduleAsync(BranchScope scope, SalesRequest r, PublishPriceSchedule c, CancellationToken ct = default)
    {
        ExpenseRequestsEnabled();
        if (scope.Feature != "erp" || scope.Action != "catalog_write") throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope, new("price-schedule", r.Key, Id(r.SourceId), Id(c.PriceId).ToString("D"), Digest(c)), async (w, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.PriceId && c.UnitCentavos > 0, "Source-bound positive price schedule required");
            Must(c.Scope is "CompanyBase" or "BranchOverride" or "ChannelOverride", "Valid price scope required");
            string channel = c.Scope == "ChannelOverride" ? c.Channel?.Trim() ?? "" : "ALL";
            if (c.Scope == "ChannelOverride") Must(channel is "Counter" or "DineIn" or "Takeout" or "Delivery", "Valid channel required for channel price override");
            Must(c.EffectiveFrom != DateOnly.MinValue && c.EffectiveFrom != DateOnly.MaxValue, "Valid effective start date required");
            if (c.EffectiveTo is DateOnly to) Must(to >= c.EffectiveFrom, "Effective end date cannot precede start date");
            var s = new Sql(w, t);
            await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id FOR SHARE", x => x.GetGuid(0), ("id", Id(c.VariantId)));
            await s.Change("""
                INSERT INTO sales_price_schedule(branch_id,price_id,variant_id,scope,channel,unit_centavos,effective_from,effective_to,enabled,reason,source_id,actor)
                VALUES(@b,@id,@var,@scope,@ch,@unit,@from,CAST(@to AS date),@enabled,@reason,@source,@actor)
                """,
                ("id", c.PriceId), ("var", c.VariantId), ("scope", c.Scope), ("ch", channel), ("unit", c.UnitCentavos),
                ("from", c.EffectiveFrom), ("to", c.EffectiveTo.HasValue ? c.EffectiveTo.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value),
                ("enabled", c.Enabled), ("reason", Bounded(c.Reason, 160)), ("source", c.SourceId), ("actor", s.Actor));
            w.AppendAudit("sales.price-schedule", c.PriceId.ToString("D"), $"Price schedule {c.Scope}/{channel}", r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new { c.PriceId, c.VariantId, c.Scope, channel, c.UnitCentavos }, Json);
        }, ct);
    }

    public Task<List<PriceScheduleRow>> PriceSchedulesAsync(PlatformWork w, Guid? variantId, int limit, int offset, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        var ok = (w.Scope.Feature == "erp" && w.Scope.Action == "catalog_read") || (w.Scope.Feature == "sales" && w.Scope.Action == "menu.read");
        if (!ok) throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT price_id,variant_id,scope,channel,unit_centavos,effective_from,effective_to,enabled,reason
            FROM sales_price_schedule WHERE branch_id=@b AND (@var IS NULL OR variant_id=@var)
            ORDER BY effective_from DESC,created_at DESC LIMIT @limit OFFSET @offset
            """, x => new PriceScheduleRow(x.GetGuid(0), x.GetGuid(1), x.GetString(2), x.GetString(3), x.GetInt64(4),
                DateOnly.FromDateTime(x.GetDateTime(5)), x.IsDBNull(6) ? null : DateOnly.FromDateTime(x.GetDateTime(6)), x.GetBoolean(7), x.GetString(8)),
            ("var", variantId), ("limit", limit), ("offset", offset));
    }

    private static async Task<long> ResolveScheduledUnitPrice(Sql s, Guid variantId, string channel, DateOnly day, long catalogDefault)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var rows = await s.Read("""
            SELECT unit_centavos FROM sales_price_schedule
            WHERE branch_id=@b AND variant_id=@var AND enabled
              AND effective_from<=@day AND (effective_to IS NULL OR effective_to>=@day)
              AND ((scope='ChannelOverride' AND channel=@ch) OR (scope IN ('BranchOverride','CompanyBase') AND channel='ALL'))
            ORDER BY CASE scope WHEN 'ChannelOverride' THEN 1 WHEN 'BranchOverride' THEN 2 ELSE 3 END ASC,
                     effective_from DESC, created_at DESC
            LIMIT 1
            """, x => x.GetInt64(0), ("var", variantId), ("day", day), ("ch", channel));
        return rows.Count == 1 ? rows[0] : catalogDefault;
#else
        await Task.CompletedTask;
        return catalogDefault;
#endif
    }

    public Task<MutationOutcome> PublishDiscountGovernanceAsync(BranchScope scope, SalesRequest r, PublishDiscountGovernance c, CancellationToken ct = default) =>
        RunExpense(scope, r, "approve-cash-operation", "discount-governance", c.RevisionId, c, async (w, s, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.RevisionId, "Source-bound discount governance required");
            Must(c.MaxCombinedBps is >= 0 and <= 10000 && c.MinSellingPriceCentavos >= 0 && c.DiscretionaryApprovalThresholdCentavos >= 0, "Valid discount bounds required");
            if (c.MaxCombinedCentavos is long mc) Must(mc >= 0, "Nonnegative combined cap required");
            var prior = await s.Read("SELECT revision_id FROM sales_discount_governance p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discount_governance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)", x => x.GetGuid(0));
            Must(prior.Count <= 1 && (prior.Count == 0 ? null : (Guid?)prior[0]) == c.ExpectedRevisionId, "Discount governance revision changed");
            await s.Change("""
                INSERT INTO sales_discount_governance(branch_id,revision_id,prior_revision_id,max_combined_bps,max_combined_centavos,min_selling_price_centavos,allow_stacking_default,discretionary_approval_threshold_centavos,enabled,reason,actor)
                VALUES(@b,@rev,@prior,@bps,CAST(@maxc AS bigint),@minp,@stack,@thresh,@enabled,@reason,@actor)
                """,
                ("rev", c.RevisionId), ("prior", c.ExpectedRevisionId), ("bps", c.MaxCombinedBps),
                ("maxc", c.MaxCombinedCentavos.HasValue ? c.MaxCombinedCentavos.Value : DBNull.Value),
                ("minp", c.MinSellingPriceCentavos), ("stack", c.AllowStackingDefault),
                ("thresh", c.DiscretionaryApprovalThresholdCentavos), ("enabled", c.Enabled),
                ("reason", Bounded(c.Reason, 160)), ("actor", s.Actor));
            return new { c.RevisionId, c.MaxCombinedBps, c.MinSellingPriceCentavos, c.AllowStackingDefault };
        }, ct);

    public Task<List<DiscountGovernanceRow>> DiscountGovernancesAsync(PlatformWork w, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation" or "menu.read")) throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT p.revision_id,p.max_combined_bps,p.max_combined_centavos,p.min_selling_price_centavos,p.allow_stacking_default,p.discretionary_approval_threshold_centavos,p.enabled,p.reason
            FROM sales_discount_governance p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discount_governance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            """, x => new DiscountGovernanceRow(x.GetGuid(0), x.GetInt32(1), x.IsDBNull(2) ? null : x.GetInt64(2), x.GetInt64(3), x.GetBoolean(4), x.GetInt64(5), x.GetBoolean(6), x.GetString(7)));
    }

    public Task<MutationOutcome> PublishDiscountRuleAsync(BranchScope scope, SalesRequest r, PublishDiscountRule c, CancellationToken ct = default) =>
        RunExpense(scope, r, "approve-cash-operation", "discount-rule", c.RuleId, c, async (w, s, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.RuleId, "Source-bound discount rule required");
            Must(c.Kind is "Scheduled" or "Product" or "Customer" or "Quantity" or "Discretionary" or "Statutory", "Valid discount kind required");
            Must(c.PercentageBps is >= 0 and <= 10000 && c.FixedCentavos >= 0 && (c.PercentageBps > 0 || c.FixedCentavos > 0), "Positive discount value required");
            Must(c.MinQuantity >= 1 && c.Priority >= 1, "Positive minimum quantity and priority required");
            if (c.MaxDiscountCentavos is long m) Must(m > 0, "Positive rule cap required");
            if (c.EffectiveFrom is DateOnly ef && c.EffectiveTo is DateOnly et) Must(et >= ef, "Invalid schedule range");
            var code = Bounded(c.Code, 40).ToUpperInvariant();
            var group = string.IsNullOrWhiteSpace(c.CompatibilityGroup) ? null : Bounded(c.CompatibilityGroup, 40).ToUpperInvariant();
            await s.Change("""
                INSERT INTO sales_discount_rule(
                  branch_id,rule_id,code,name,kind,percentage_bps,fixed_centavos,min_quantity,variant_id,customer_id,
                  effective_from,effective_to,priority,stackable,compatibility_group,requires_approval,max_discount_centavos,enabled,reason,source_id,actor)
                VALUES(@b,@id,@code,@name,@kind,@bps,@fixed,@minq,@var,@cust,CAST(@from AS date),CAST(@to AS date),@prio,@stack,NULLIF(@grp,''),@reqapp,CAST(@maxc AS bigint),@enabled,@reason,@source,@actor)
                """,
                ("id", c.RuleId), ("code", code), ("name", Bounded(c.Name, 120)), ("kind", c.Kind),
                ("bps", c.PercentageBps), ("fixed", c.FixedCentavos), ("minq", c.MinQuantity),
                ("var", c.VariantId), ("cust", c.CustomerId),
                ("from", c.EffectiveFrom.HasValue ? c.EffectiveFrom.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value),
                ("to", c.EffectiveTo.HasValue ? c.EffectiveTo.Value.ToDateTime(TimeOnly.MinValue) : DBNull.Value),
                ("prio", c.Priority), ("stack", c.Stackable), ("grp", group ?? ""), ("reqapp", c.RequiresApproval),
                ("maxc", c.MaxDiscountCentavos.HasValue ? c.MaxDiscountCentavos.Value : DBNull.Value),
                ("enabled", c.Enabled), ("reason", Bounded(c.Reason, 160)), ("source", c.SourceId), ("actor", s.Actor));
            return new { c.RuleId, code, c.Kind, c.Priority };
        }, ct);

    public Task<List<DiscountRuleRow>> DiscountRulesAsync(PlatformWork w, int limit, int offset, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation" or "menu.read")) throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT rule_id,code,name,kind,percentage_bps,fixed_centavos,min_quantity,variant_id,customer_id,
              effective_from,effective_to,priority,stackable,compatibility_group,requires_approval,max_discount_centavos,enabled,reason
            FROM sales_discount_rule WHERE branch_id=@b ORDER BY priority ASC,created_at DESC LIMIT @limit OFFSET @offset
            """, x => new DiscountRuleRow(x.GetGuid(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetInt32(4), x.GetInt64(5),
                x.GetInt32(6), x.IsDBNull(7) ? null : x.GetGuid(7), x.IsDBNull(8) ? null : x.GetGuid(8),
                x.IsDBNull(9) ? null : DateOnly.FromDateTime(x.GetDateTime(9)), x.IsDBNull(10) ? null : DateOnly.FromDateTime(x.GetDateTime(10)),
                x.GetInt32(11), x.GetBoolean(12), x.IsDBNull(13) ? null : x.GetString(13), x.GetBoolean(14),
                x.IsDBNull(15) ? null : x.GetInt64(15), x.GetBoolean(16), x.GetString(17)), ("limit", limit), ("offset", offset));
    }

    public Task<MutationOutcome> ApproveDiscretionaryDiscountAsync(BranchScope scope, SalesRequest r, ApproveDiscretionaryDiscount c, CancellationToken ct = default) =>
        RunExpense(scope, r, "approve-cash-operation", "discount-approval", c.ApprovalId, c, async (w, s, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.ApprovalId && c.MaxDiscountCentavos > 0, "Source-bound positive discount approval required");
            Must(Id(c.RequestedBy) != s.Actor, "Independent manager approval required for discount");
            var sh = await ShiftBy(s, Id(c.ShiftId));
            Must(sh.State == "Open" && sh.Cashier == c.RequestedBy, "Open requester shift required");
            await s.Change("INSERT INTO sales_discount_approval(branch_id,approval_id,shift_id,requested_by,approved_by,max_discount_centavos,reason) VALUES(@b,@id,@shift,@req,@actor,@max,@reason)",
                ("id", c.ApprovalId), ("shift", sh.Id), ("req", c.RequestedBy), ("actor", s.Actor), ("max", c.MaxDiscountCentavos), ("reason", Bounded(c.Reason, 160)));
            return new { c.ApprovalId, c.ShiftId, c.MaxDiscountCentavos };
        }, ct);

    public async Task<List<DiscountApprovalRow>> DiscountApprovalsAsync(PlatformWork w, Guid? terminalId, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation"))
            throw new UnauthorizedAccessException();
        if (w.Scope.Action == "shift.read" && terminalId is null) throw new UnauthorizedAccessException();
        var rows = await new Sql(w, ct).Read("""
            SELECT a.approval_id,a.shift_id,a.requested_by,a.approved_by,a.max_discount_centavos,a.reason,
                   u.sale_id,a.created_at
            FROM sales_discount_approval a
            JOIN sales_shift sh ON sh.branch_id=a.branch_id AND sh.shift_id=a.shift_id
            LEFT JOIN sales_discount_approval_use u ON u.branch_id=a.branch_id AND u.approval_id=a.approval_id
            WHERE a.branch_id=@b AND
              (@manager OR (a.requested_by=@actor AND sh.cashier_id=@actor AND sh.terminal_id=@terminal))
            ORDER BY a.created_at DESC,a.approval_id LIMIT 100
            """, x => (Id: x.GetGuid(0), Shift: x.GetGuid(1), Requester: x.GetGuid(2),
                Approver: x.GetGuid(3), Max: x.GetInt64(4), Reason: x.GetString(5),
                UsedSale: x.IsDBNull(6) ? (Guid?)null : x.GetGuid(6),
                Created: new DateTimeOffset(x.GetDateTime(7), TimeSpan.Zero)),
            ("manager", w.Scope.Action == "approve-cash-operation"), ("actor", w.Scope.ActorId), ("terminal", terminalId));
        var result = new List<DiscountApprovalRow>(rows.Count);
        foreach (var row in rows)
        {
            var eligible = await new Sql(w, ct).One("SELECT EXISTS(SELECT 1 FROM branch_members WHERE \"BranchId\"=@b AND \"ActorId\"=@actor AND \"Enabled\")",
                x => x.GetBoolean(0), ("actor", row.Approver))
                && await IamPolicy.HasGrantAsync(w.Db, row.Approver, w.Scope.BranchId, "sales", "approve-cash-operation", ct);
            result.Add(new(row.Id, row.Shift, row.Requester, row.Approver, row.Max, row.Reason,
                row.UsedSale, row.Created, eligible));
        }
        return result;
    }

    public Task<MutationOutcome> ConfirmPricedCartAsync(BranchScope scope, SalesRequest r, ConfirmPricedCart c, CancellationToken ct = default) =>
        Run(scope, r, "confirm-cart", c.SaleId, c, (w, s, t) => FreezePricedCart(w, s, r, c, t), ct);

    private async Task<object> FreezePricedCart(PlatformWork w, Sql s, SalesRequest r, ConfirmPricedCart c, CancellationToken t)
    {
        ExpenseRequestsEnabled();
        string channel = c.Channel?.Trim() ?? "Counter";
        Must(channel is "Counter" or "DineIn" or "Takeout" or "Delivery", "Valid order channel required");
        var sh = await Own(s, c.Custody); await NoPending(s, sh.Id);
        var regCtx = await RegisterContextFor(s, sh.Drawer);
        var pricingDay = c.PricingBusinessDate ?? sh.Day;
        if (c.Lines is null || c.Lines.Count is < 1 or > 100 || c.Lines.Any(x => x is null || x.Quantity is < 1 or > 10000))
            throw new ArgumentException("Cart requires 1–100 valid lines with quantity 1–10000");

        var lines = new List<BillLine>();
        Guid firstLoc = Guid.Empty, firstItem = Guid.Empty;
        foreach (var group in c.Lines.GroupBy(x => Id(x.VariantId)).OrderBy(x => x.Key))
        {
            var first = group.First(); Id(first.Revision);
            Must(group.All(x => x.Quantity > 0 && x.Revision == first.Revision && SelectionKey(x) == SelectionKey(first)), "Invalid quantities or conflicting revisions");
            Must(regCtx.AllowedVariants is null || regCtx.AllowedVariants.Contains(first.VariantId), "Product is not enabled on this pop-up stall menu");
            int sold = group.Sum(x => x.Quantity); Must(sold <= 10000, "Quantity limit exceeded");
            var item = await s.One("SELECT revision_id,description,unit_centavos,location_id,item_id,units_per_item,recipe_version_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND enabled FOR SHARE",
                x => new Catalog(x.GetGuid(0), x.GetString(1), x.GetInt64(2), x.GetGuid(3), x.GetGuid(4), x.GetDecimal(5), x.IsDBNull(6) ? null : x.GetGuid(6)), ("id", first.VariantId));
            Must(item.Revision == first.Revision && item.Unit > 0, "Invalid/stale catalog revision");
            var effectiveLoc = regCtx.StockLocationId ?? item.Location;
            if (firstLoc == Guid.Empty) { firstLoc = effectiveLoc; firstItem = item.Item; }
            Component[] components;
            if (await IsNonStockService(s, first.VariantId)) components = Array.Empty<Component>();
            else if (item.RecipeVersion is Guid recipeId)
            {
                var recipe = await s.One("SELECT min_sale_increment,yield_qty,lines_json FROM erp_recipe_version WHERE branch_id=@b AND version_id=@id",
                    x => new Recipe(x.GetDecimal(0), x.GetDecimal(1), JsonSerializer.Deserialize<List<Ingredient>>(x.GetString(2), Json) ?? throw new InvalidOperationException("Missing recipe lines")), ("id", recipeId));
                var ready = ReadyRecipe.Publish(new RecipeVersion(recipeId, StockStrategy.RecipeDriven, Guid.Empty, recipe.Increment, recipe.Yield, recipe.Ingredients.Select(x => new Demand(x.ItemId, x.Quantity)).ToArray()));
                components = ready.Freeze(sold).Select(x => new Component(effectiveLoc, x.ItemId, Quantity(x.Quantity))).ToArray();
                foreach (var component in components)
                    Must(await s.One("SELECT EXISTS(SELECT 1 FROM erp_location l JOIN erp_item i ON i.branch_id=l.branch_id WHERE l.branch_id=@b AND l.location_id=@loc AND i.item_id=@item AND l.active AND i.active)", x => x.GetBoolean(0), ("loc", component.LocationId), ("item", component.ItemId)), "Inactive recipe component");
            }
            else components = new[] { new Component(effectiveLoc, item.Item, Quantity(checked(item.PerItem * sold))) };

            var scheduledUnit = await ResolveScheduledUnitPrice(s, first.VariantId, channel, pricingDay, item.Unit);
            var label = await FreezeMenuLabel(s, first.VariantId); var description = label is null ? item.Description : label.ProductName + " — " + label.Size;
            var station = await FreezeKitchenStation(s, first.VariantId);
            var modifiers = await FreezeModifiers(s, first, sold, regCtx.StockLocationId);
            var unit = checked(scheduledUnit + modifiers.UnitCentavos);
            lines.Add(new BillLine(first.VariantId, first.Revision, description + modifiers.Suffix, sold, unit, checked(unit * sold), item.RecipeVersion, components.Concat(modifiers.Components).ToArray())
            { MenuLabel = label, KitchenStation = station, ModifierRevisionId = modifiers.RevisionId, Modifiers = modifiers.RevisionId is null ? null : modifiers.Options });
        }

        long grossSubtotal = checked(lines.Sum(x => x.TotalCentavos));
        int totalQty = lines.Sum(x => x.Quantity);
        var variantSet = lines.Select(x => x.VariantId).ToHashSet();

        // Evaluate requested discounts under governance (R04-D15 & R04-D16)
        var appliedSnapshots = new List<AppliedDiscountSnapshot>();
        long totalDiscount = 0;
        var reqRuleIds = (c.DiscountRuleIds ?? Array.Empty<Guid>()).Select(Id).Distinct().ToArray();
        if (reqRuleIds.Length != (c.DiscountRuleIds?.Count ?? 0)) throw new ArgumentException("Duplicate discount rule");

        if (reqRuleIds.Length > 0)
        {
            var govRows = await s.Read("""
                SELECT revision_id,max_combined_bps,max_combined_centavos,min_selling_price_centavos,allow_stacking_default,discretionary_approval_threshold_centavos,enabled
                FROM sales_discount_governance p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discount_governance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
                """, x => (Rev: x.GetGuid(0), MaxBps: x.GetInt32(1), MaxCent: x.IsDBNull(2) ? (long?)null : x.GetInt64(2), MinPrice: x.GetInt64(3), AllowStack: x.GetBoolean(4), DiscThresh: x.GetInt64(5), Enabled: x.GetBoolean(6)));
            // Conservative defaults if governance not published: no stacking, 100% cap, 1 centavo min price, 0 threshold (always approve discretionary)
            var gov = govRows.Count == 1 && govRows[0].Enabled
                ? govRows[0]
                : (Rev: Guid.Empty, MaxBps: 10000, MaxCent: (long?)null, MinPrice: 1L, AllowStack: false, DiscThresh: 0L, Enabled: true);

            var rules = new List<DiscountRuleRow>(reqRuleIds.Length);
            foreach (var rid in reqRuleIds)
            {
                var rule = await s.One("""
                    SELECT rule_id,code,name,kind,percentage_bps,fixed_centavos,min_quantity,variant_id,customer_id,
                      effective_from,effective_to,priority,stackable,compatibility_group,requires_approval,max_discount_centavos,enabled,reason
                    FROM sales_discount_rule WHERE branch_id=@b AND rule_id=@id
                    """, x => new DiscountRuleRow(x.GetGuid(0), x.GetString(1), x.GetString(2), x.GetString(3), x.GetInt32(4), x.GetInt64(5),
                        x.GetInt32(6), x.IsDBNull(7) ? null : x.GetGuid(7), x.IsDBNull(8) ? null : x.GetGuid(8),
                        x.IsDBNull(9) ? null : DateOnly.FromDateTime(x.GetDateTime(9)), x.IsDBNull(10) ? null : DateOnly.FromDateTime(x.GetDateTime(10)),
                        x.GetInt32(11), x.GetBoolean(12), x.IsDBNull(13) ? null : x.GetString(13), x.GetBoolean(14),
                        x.IsDBNull(15) ? null : x.GetInt64(15), x.GetBoolean(16), x.GetString(17)), ("id", rid));
                Must(rule.Enabled, $"Discount rule {rule.Code} is disabled");
                if (rule.EffectiveFrom is DateOnly ef) Must(pricingDay >= ef, $"Discount rule {rule.Code} not yet effective");
                if (rule.EffectiveTo is DateOnly et) Must(pricingDay <= et, $"Discount rule {rule.Code} expired");
                Must(totalQty >= rule.MinQuantity, $"Discount rule {rule.Code} minimum quantity not met");
                if (rule.VariantId is Guid vid) Must(variantSet.Contains(vid), $"Discount rule {rule.Code} does not apply to selected products");
                if (rule.CustomerId is Guid cid) Must(c.CustomerId == cid, $"Discount rule {rule.Code} requires matching customer");
                rules.Add(rule);
            }

            // Compatibility & stacking check (non-statutory rules)
            var nonStatutory = rules.Where(x => x.Kind != "Statutory").ToList();
            if (nonStatutory.Count > 1)
            {
                Must(gov.AllowStack || nonStatutory.All(x => x.Stackable), "Discount stacking prohibited by compatibility policy");
                var groups = nonStatutory.Where(x => x.CompatibilityGroup is not null).Select(x => x.CompatibilityGroup!).ToList();
                Must(groups.Distinct().Count() == groups.Count, "Mutually exclusive discount compatibility group conflict");
            }

            long runningNet = grossSubtotal;
            long approvalRequiredDiscount = 0;
            bool needsApproval = false;
            foreach (var rule in rules.OrderBy(x => x.Priority).ThenBy(x => x.RuleId))
            {
                long basis = rule.VariantId is Guid vid ? lines.Where(l => l.VariantId == vid).Sum(l => l.TotalCentavos) : runningNet;
                long pctAmt = rule.PercentageBps > 0 ? (long)Math.Floor(((decimal)basis * rule.PercentageBps + 5000m) / 10000m) : 0;
                long disc = checked(pctAmt + rule.FixedCentavos);
                if (rule.MaxDiscountCentavos is long rcap && disc > rcap) disc = rcap;
                if (disc > runningNet) disc = runningNet;
                if (rule.RequiresApproval || (rule.Kind == "Discretionary" && disc > gov.DiscThresh))
                {
                    needsApproval = true;
                    approvalRequiredDiscount = checked(approvalRequiredDiscount + disc);
                }
                totalDiscount = checked(totalDiscount + disc);
                runningNet = checked(runningNet - disc);
                appliedSnapshots.Add(new(rule.RuleId, rule.Code, rule.Kind, disc, rule.Priority));
            }

            // Enforce combined cap (on non-statutory discounts) and minimum selling price
            long nonStatutoryDiscount = appliedSnapshots.Where(x => x.Kind != "Statutory").Sum(x => x.AmountCentavos);
            long maxByBps = (long)Math.Floor(((decimal)grossSubtotal * gov.MaxBps + 5000m) / 10000m);
            Must(nonStatutoryDiscount <= maxByBps, "Combined discount exceeds configured maximum percentage");
            if (gov.MaxCent is long maxCap) Must(nonStatutoryDiscount <= maxCap, "Combined discount exceeds configured maximum amount");
            Must(runningNet >= Math.Max(1L, gov.MinPrice), "Discounted price violates configured minimum selling price");

            if (needsApproval)
            {
                Must(c.DiscountApprovalId is Guid appId && appId != Guid.Empty, "Independent manager approval required for discount");
                var approval = await s.One("""
                    SELECT a.max_discount_centavos,a.approved_by FROM sales_discount_approval a
                    LEFT JOIN sales_discount_approval_use u ON u.branch_id=a.branch_id AND u.approval_id=a.approval_id
                    WHERE a.branch_id=@b AND a.approval_id=@aid AND a.shift_id=@shift AND a.requested_by=@actor AND a.approved_by<>@actor AND u.approval_id IS NULL
                    """, x => (Max: x.GetInt64(0), Approver: x.GetGuid(1)), ("aid", c.DiscountApprovalId!.Value), ("shift", sh.Id), ("actor", s.Actor));
                Must(await s.One("SELECT EXISTS(SELECT 1 FROM branch_members WHERE \"BranchId\"=@b AND \"ActorId\"=@actor AND \"Enabled\")", x => x.GetBoolean(0), ("actor", approval.Approver))
                    && await IamPolicy.HasGrantAsync(w.Db, approval.Approver, s.Branch, "sales", "approve-cash-operation", t),
                    "Discount approver no longer eligible");
                Must(approvalRequiredDiscount <= approval.Max, "Discount exceeds independently approved limit");
            }
        }

        long netTotal = checked(grossSubtotal - totalDiscount);
        var demands = new List<StockDemand>();
        foreach (var group in lines.SelectMany(x => x.Components).GroupBy(x => new StockKey(x.LocationId, x.ItemId)).OrderBy(x => x.Key.LocationId).ThenBy(x => x.Key.ItemId))
        {
            var quantity = Quantity(group.Sum(x => x.Quantity));
            var v = await s.One("SELECT version FROM erp_stock_balance WHERE branch_id=@b AND location_id=@loc AND item_id=@item FOR UPDATE", x => x.GetInt64(0), ("loc", group.Key.LocationId), ("item", group.Key.ItemId));
            demands.Add(new StockDemand(group.Key, quantity, v));
        }

        var line0 = lines[0]; var component0 = line0.Components.FirstOrDefault() ?? new Component(firstLoc, firstItem, 0m);
        var bill = new Bill(line0.VariantId, line0.Revision, lines.Count == 1 ? line0.Description : "Cart (" + lines.Count + " variants)",
            lines.Sum(x => x.Quantity), lines.Count == 1 ? line0.UnitCentavos : 0, netTotal, component0.LocationId, component0.ItemId, component0.Quantity, lines, null);
        await s.Change("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot,confirmed_at) VALUES(@b,@id,@shift,'Confirmed',1,CAST(@bill AS jsonb),now())",
            ("id", c.SaleId), ("shift", sh.Id), ("bill", JsonSerializer.Serialize(bill, Json)));
        await s.Change("INSERT INTO sales_order_pricing(branch_id,sale_id,channel,gross_subtotal_centavos,discount_total_centavos,net_total_centavos,applied_rules_json,discount_approval_id) VALUES(@b,@sale,@ch,@gross,@disc,@net,CAST(@rules AS jsonb),@app)",
            ("sale", c.SaleId), ("ch", channel), ("gross", grossSubtotal), ("disc", totalDiscount), ("net", netTotal),
            ("rules", JsonSerializer.Serialize(appliedSnapshots, Json)), ("app", c.DiscountApprovalId));
        if (c.DiscountApprovalId is Guid usedApp)
            await s.Change("INSERT INTO sales_discount_approval_use(branch_id,approval_id,sale_id) VALUES(@b,@aid,@sale)", ("aid", usedApp), ("sale", c.SaleId));
        if (demands.Count > 0) await erp.ReserveAsync(w, new ReserveStock(r.SourceId, c.SaleId, c.SaleId, demands), t);
        return new SaleView(c.SaleId, 1, "Confirmed", bill.Total);
    }

    // R03-D18: Branch-configurable approved customer credit entitlement authorizing preparation + proper AR recognition.
    // Strict confirmed full payment remains default. Never inserts a fake payment tender row!
    public Task<MutationOutcome> PublishCreditPrepPolicyAsync(BranchScope scope, SalesRequest r, PublishCreditPrepPolicy c, CancellationToken ct = default) =>
        RunExpense(scope, r, "approve-cash-operation", "credit-prep-policy", c.RevisionId, c, async (w, s, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.RevisionId && c.MaxOrderCreditCentavos > 0, "Source-bound positive credit prep policy required");
            var prior = await s.Read("SELECT revision_id FROM sales_credit_prep_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)", x => x.GetGuid(0));
            Must(prior.Count <= 1 && (prior.Count == 0 ? null : (Guid?)prior[0]) == c.ExpectedRevisionId, "Credit prep policy revision changed");
            await s.Change("INSERT INTO sales_credit_prep_policy(branch_id,revision_id,prior_revision_id,enabled,max_order_credit_centavos,reason,actor) VALUES(@b,@rev,@prior,@enabled,@max,@reason,@actor)",
                ("rev", c.RevisionId), ("prior", c.ExpectedRevisionId), ("enabled", c.Enabled), ("max", c.MaxOrderCreditCentavos), ("reason", Bounded(c.Reason, 160)), ("actor", s.Actor));
            return new { c.RevisionId, c.Enabled, c.MaxOrderCreditCentavos };
        }, ct);

    public Task<List<CreditPrepPolicyRow>> CreditPrepPoliciesAsync(PlatformWork w, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation")) throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("SELECT p.revision_id,p.enabled,p.max_order_credit_centavos,p.reason FROM sales_credit_prep_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x => new CreditPrepPolicyRow(x.GetGuid(0), x.GetBoolean(1), x.GetInt64(2), x.GetString(3)));
    }

    public Task<MutationOutcome> ProposeCreditPreparationAsync(BranchScope scope, SalesRequest r, ProposeCreditPreparation c, CancellationToken ct = default) =>
        Run(scope, r, "confirm-cart", c.ProposalId, c, async (w, s, t) =>
        {
            ExpenseRequestsEnabled();
            Must(c.SourceId == r.SourceId && c.SourceId == c.ProposalId, "Source-bound credit preparation proposal required");
            Id(c.SaleId); Id(c.CustomerId);
            var sh = await Own(s, c.Custody);
            await NoPending(s, sh.Id);
            var o = await OrderBy(s, c.SaleId);
            Must(o.Shift == sh.Id && o.State == "Confirmed" && o.Version == c.SaleVersion,
                "Original confirmed order and version required");
            var remaining = checked(o.Bill.Total - await PaidAmount(s, o.Id));
            Must(remaining > 0, "Credit proposal requires unpaid order balance");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_credit_prep_entitlement WHERE branch_id=@b AND sale_id=@sale)",
                x => x.GetBoolean(0), ("sale", o.Id)), "Order already has credit preparation entitlement");
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@b AND party_id=@customer AND customer AND active FOR SHARE",
                x => x.GetGuid(0), ("customer", c.CustomerId));
            var latest = await s.Read("""
                SELECT p.proposal_id FROM sales_credit_prep_proposal p
                WHERE p.branch_id=@b AND p.sale_id=@sale
                  AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_proposal n WHERE n.branch_id=p.branch_id AND n.prior_proposal_id=p.proposal_id)
                """, x => x.GetGuid(0), ("sale", o.Id));
            Must(latest.Count <= 1 && (latest.Count == 0 ? c.PriorProposalId is null : c.PriorProposalId == latest[0]),
                "Current credit proposal revision required");
            await s.Change("""
                INSERT INTO sales_credit_prep_proposal
                  (branch_id,proposal_id,sale_id,sale_version,customer_id,proposed_amount_centavos,requested_by,prior_proposal_id,reason,source_id)
                VALUES(@b,@proposal,@sale,@version,@customer,@amount,@actor,@prior,@reason,@source)
                """, ("proposal", c.ProposalId), ("sale", o.Id), ("version", o.Version),
                ("customer", c.CustomerId), ("amount", remaining), ("actor", s.Actor),
                ("prior", c.PriorProposalId), ("reason", Bounded(c.Reason, 500)), ("source", c.SourceId));
            return new { c.ProposalId, c.SaleId, c.SaleVersion, c.CustomerId, proposedAmountCentavos = remaining };
        }, ct);

    public Task<List<CreditPrepProposalRow>> CreditPrepProposalsAsync(PlatformWork w, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation"))
            throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT p.proposal_id,p.sale_id,p.sale_version,p.customer_id,c.name,p.proposed_amount_centavos,
                   p.requested_by,p.reason,p.created_at
            FROM sales_credit_prep_proposal p
            JOIN sales_order o ON o.branch_id=p.branch_id AND o.sale_id=p.sale_id
            JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
            JOIN erp_party c ON c.branch_id=p.branch_id AND c.party_id=p.customer_id
            WHERE p.branch_id=@b AND sh.state='Open' AND o.state='Confirmed' AND o.version=p.sale_version
              AND (sh.cashier_id=@actor OR (@manager AND sh.cashier_id<>@actor))
              AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_proposal n WHERE n.branch_id=p.branch_id AND n.prior_proposal_id=p.proposal_id)
              AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_entitlement e WHERE e.branch_id=p.branch_id AND e.sale_id=p.sale_id)
            ORDER BY p.created_at DESC,p.proposal_id LIMIT 100
            """, x => new CreditPrepProposalRow(x.GetGuid(0), x.GetGuid(1), x.GetInt64(2), x.GetGuid(3),
                x.GetString(4), x.GetInt64(5), x.GetGuid(6), x.GetString(7),
                new DateTimeOffset(x.GetDateTime(8), TimeSpan.Zero)),
            ("actor", w.Scope.ActorId), ("manager", w.Scope.Action == "approve-cash-operation"));
    }

    public Task<MutationOutcome> AuthorizeCreditPreparationAsync(BranchScope scope, SalesRequest r, AuthorizeCreditPreparation c, CancellationToken ct = default) =>
        RunExpense(scope, r, "approve-cash-operation", "credit-prep-authorize", c.EntitlementId, c, async (w, s, t) =>
        {
            Must(c.SourceId == r.SourceId && c.SourceId == c.EntitlementId, "Source-bound credit preparation entitlement required");
            Id(c.SaleId); Id(c.CustomerId); Id(c.ArDocumentId);
            var reason = Reason(c.Reason);
            var reference = Bounded(c.Reference, 128).ToUpperInvariant();

            var o = await OrderBy(s, c.SaleId);
            var sh = await ShiftBy(s, o.Shift);
            Must(sh.State == "Open" && o.State == "Confirmed" && o.Version == c.SaleVersion && sh.Cashier != s.Actor, "Independent manager authorization on confirmed open-shift order required");
            await NoPending(s, sh.Id); await NoEvidencePending(s, o.Id);
            long remaining = checked(o.Bill.Total - await PaidAmount(s, o.Id));
            Must(remaining > 0, "Order already fully paid; credit entitlement unnecessary");
            var proposal = await s.One("""
                SELECT p.customer_id,p.sale_version,p.proposed_amount_centavos,p.requested_by
                FROM sales_credit_prep_proposal p
                WHERE p.branch_id=@b AND p.proposal_id=@proposal AND p.sale_id=@sale
                  AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_proposal n WHERE n.branch_id=p.branch_id AND n.prior_proposal_id=p.proposal_id)
                FOR SHARE OF p
                """, x => (Customer: x.GetGuid(0), Version: x.GetInt64(1), Amount: x.GetInt64(2), Requester: x.GetGuid(3)),
                ("proposal", Id(c.ProposalId ?? Guid.Empty)), ("sale", o.Id));
            Must(proposal.Customer == c.CustomerId && proposal.Version == o.Version && proposal.Amount == remaining && proposal.Requester == sh.Cashier,
                "Credit preparation proposal no longer matches original cashier, customer, amount or order version");

            var pol = await s.One("SELECT revision_id,enabled,max_order_credit_centavos FROM sales_credit_prep_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_credit_prep_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
                x => (Rev: x.GetGuid(0), Enabled: x.GetBoolean(1), MaxOrder: x.GetInt64(2)));
            Must(pol.Enabled, "Branch credit preparation policy is disabled; confirmed full payment required");
            Must(remaining <= pol.MaxOrder, "Order credit exceeds branch maximum per-order credit limit");

            // Validate customer & branch ERP credit policy + limit
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@b AND party_id=@cust AND customer AND active FOR SHARE", x => x.GetGuid(0), ("cust", c.CustomerId));
            var erpPol = await s.One("SELECT max_customer_outstanding_centavos,version FROM erp_credit_policy WHERE branch_id=@b AND enabled AND length(trim(policy_reference))>0",
                x => (Limit: x.GetInt64(0), Version: x.GetInt64(1)));
            Must(erpPol.Version == c.ExpectedCreditPolicyVersion, "ERP credit policy version changed");
            var outstanding = await s.One("SELECT COALESCE(sum(outstanding_centavos),0) FROM erp_open_document WHERE branch_id=@b AND party_id=@cust AND kind='AR'",
                x => x.GetDecimal(0), ("cust", c.CustomerId));
            Must(outstanding + remaining <= erpPol.Limit, "Approved customer credit limit exceeded");

#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            Guid? usedOverdueEx = null;
            var custTerms = await s.Read("""
                SELECT credit_limit_centavos, payment_terms_days, grace_period_days, block_on_overdue
                FROM erp_party_credit_terms t
                WHERE t.branch_id=@b AND t.party_id=@cust AND t.role='Customer' AND t.enabled
                  AND NOT EXISTS(SELECT 1 FROM erp_party_credit_terms n WHERE n.branch_id=t.branch_id AND n.party_id=t.party_id AND n.role=t.role AND n.prior_revision_id=t.revision_id)

                """, x => (Limit: x.GetInt64(0), TermsDays: x.GetInt32(1), GraceDays: x.GetInt32(2), BlockOverdue: x.GetBoolean(3)), ("cust", c.CustomerId));
            if (custTerms.Count == 1)
            {
                var ctRow = custTerms[0];
                bool overCustLimit = ctRow.Limit > 0 && outstanding + remaining > ctRow.Limit;
                var pastGrace = ctRow.BlockOverdue
                    ? await s.One("""
                        SELECT count(*)
                        FROM erp_open_document d
                        LEFT JOIN erp_document_due_date dd ON dd.branch_id=d.branch_id AND dd.document_id=d.document_id
                          AND NOT EXISTS(SELECT 1 FROM erp_document_due_date n WHERE n.branch_id=dd.branch_id AND n.prior_revision_id=dd.revision_id)
                        WHERE d.branch_id=@b AND d.party_id=@cust AND d.kind='AR' AND d.outstanding_centavos>0
                          AND @day > (COALESCE(dd.due_date, (d.business_date + (@terms * interval '1 day'))::date) + (@grace * interval '1 day'))::date
                        """, x => x.GetInt64(0), ("cust", c.CustomerId), ("day", sh.Day), ("terms", ctRow.TermsDays), ("grace", ctRow.GraceDays))
                    : 0L;
                if (overCustLimit || pastGrace > 0)
                {
                    var exRows = await s.Read("""
                        SELECT e.exception_id, e.max_amount_centavos
                        FROM erp_overdue_exception_approval e
                        WHERE e.branch_id=@b AND e.party_id=@cust AND e.document_id=@doc AND e.requested_by=@req AND e.approved_by<>@req
                          AND NOT EXISTS(SELECT 1 FROM erp_overdue_exception_use u WHERE u.branch_id=e.branch_id AND u.exception_id=e.exception_id)

                        """, x => (Id: x.GetGuid(0), MaxAmt: x.GetInt64(1)), ("cust", c.CustomerId), ("doc", c.ArDocumentId), ("req", sh.Cashier));
                    Must(exRows.Count == 1 && exRows[0].MaxAmt >= remaining,
                        pastGrace > 0 ? "Customer has overdue AR obligations past grace period; independent manager exception required" : "Customer-specific credit limit exceeded; independent manager exception required");
                    usedOverdueEx = exRows[0].Id;
                }
            }
#endif

            // Originate real AR journal + erp_open_document(AR) atomically (DR AR, CR TenderControl) — never a fake payment tender!
            var arMap = await PostingAccounts(s, "ar_invoice");
            var periodId = await s.One("SELECT period_id FROM erp_period WHERE branch_id=@b AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE",
                x => x.GetGuid(0), ("day", sh.Day));
            var journalId = Guid.NewGuid();
            await s.Change("INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at,reason) VALUES(@b,@j,@per,@source,@doc,'ar_invoice',@day,@actor,now(),@reason)",
                ("j", journalId), ("per", periodId), ("source", c.SourceId), ("doc", c.ArDocumentId), ("day", sh.Day), ("actor", s.Actor), ("reason", $"Credit prep AR: {reason}"));
            await s.Change("INSERT INTO erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos) VALUES(@b,@j,1,@acc,@amt,0)",
                ("j", journalId), ("acc", arMap.Debit), ("amt", remaining));
            await s.Change("INSERT INTO erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos) VALUES(@b,@j,2,@acc,0,@amt)",
                ("j", journalId), ("acc", arMap.Credit), ("amt", remaining));
            await s.Change("INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES(@b,@doc,@cust,'AR',@amt,@amt,0,@source,@j,@day,now())",
                ("doc", c.ArDocumentId), ("cust", c.CustomerId), ("amt", remaining), ("source", c.SourceId), ("j", journalId), ("day", sh.Day));
            await s.Change("INSERT INTO sales_credit_prep_entitlement(branch_id,entitlement_id,sale_id,customer_id,policy_revision_id,ar_document_id,ar_journal_id,authorized_amount_centavos,requested_by,approved_by,reason,source_id,proposal_id) VALUES(@b,@id,@sale,@cust,@pol,@doc,@j,@amt,@req,@actor,@reason,@source,@proposal)",
                ("id", c.EntitlementId), ("sale", o.Id), ("cust", c.CustomerId), ("pol", pol.Rev), ("doc", c.ArDocumentId), ("j", journalId), ("amt", remaining), ("req", sh.Cashier), ("actor", s.Actor), ("reason", reason), ("source", c.SourceId), ("proposal", c.ProposalId));
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            if (usedOverdueEx is Guid exId)
                await s.Change("INSERT INTO erp_overdue_exception_use(branch_id,exception_id,document_id,actor) VALUES(@b,@ex,@doc,@actor)",
                    ("ex", exId), ("doc", c.ArDocumentId), ("actor", s.Actor));
#endif

            await Bump(s, o, "Confirmed");
            await Ticket(w, s, o, t);
            return new { c.EntitlementId, o.Id, saleVersion = checked(o.Version + 1), c.ArDocumentId, arJournalId = journalId, authorizedAmountCentavos = remaining, reference };
        }, ct);

    public Task<List<CreditPrepEntitlementRow>> CreditPrepEntitlementsAsync(PlatformWork w, Guid? saleId, CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if (w.Scope.Feature != "sales" || w.Scope.Action is not ("shift.read" or "approve-cash-operation")) throw new UnauthorizedAccessException();
        return new Sql(w, ct).Read("""
            SELECT entitlement_id,sale_id,customer_id,policy_revision_id,ar_document_id,ar_journal_id,authorized_amount_centavos,requested_by,approved_by,reason,created_at
            FROM sales_credit_prep_entitlement WHERE branch_id=@b AND (@sale IS NULL OR sale_id=@sale) ORDER BY created_at DESC
            """, x => new CreditPrepEntitlementRow(x.GetGuid(0), x.GetGuid(1), x.GetGuid(2), x.GetGuid(3), x.GetGuid(4), x.GetGuid(5), x.GetInt64(6), x.GetGuid(7), x.GetGuid(8), x.GetString(9), new DateTimeOffset(x.GetDateTime(10), TimeSpan.Zero)),
            ("sale", saleId));
    }

    private static async Task<bool> HasCreditPrepEntitlement(Sql s, Order o, long paid)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        long remaining = checked(o.Bill.Total - paid);
        if (remaining <= 0) return false;
        return await s.One("""
            SELECT EXISTS(
              SELECT 1 FROM sales_credit_prep_entitlement e
              JOIN erp_open_document d ON d.branch_id=e.branch_id AND d.document_id=e.ar_document_id AND d.kind='AR'
              WHERE e.branch_id=@b AND e.sale_id=@id AND e.authorized_amount_centavos=@rem
            )
            """, x => x.GetBoolean(0), ("id", o.Id), ("rem", remaining));
#else
        await Task.CompletedTask;
        return false;
#endif
    }
}
