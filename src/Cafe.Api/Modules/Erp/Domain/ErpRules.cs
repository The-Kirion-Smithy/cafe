using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Cafe.Api.Modules.Erp;

// Pure calculations only. The caller must persist all results, enforce idempotency,
// ownership, row locks, expected versions and source uniqueness in one transaction.
public enum StockStrategy { RecipeDriven = 1, PackagedTracked = 2, NonStockService = 3 }
public sealed record Demand(Guid ItemId, decimal Quantity);
public sealed record StockBalance(decimal OnHand, decimal Reserved, long ValueCentavos);
public sealed record Consumption(StockBalance Balance, long CostCentavos);
public static class StockRules
{
    public const decimal MaxQuantity = 999999999999999999.999999m;
    public static bool Representable(decimal quantity) =>
        quantity >= 0 && quantity <= MaxQuantity && decimal.Round(quantity, 6) == quantity;

    public static decimal Positive(decimal quantity)
    {
        if (quantity <= 0 || !Representable(quantity))
            throw new ArgumentOutOfRangeException(nameof(quantity));
        return quantity;
    }

    private static StockBalance Validate(StockBalance s)
    {
        if (!Representable(s.OnHand) || !Representable(s.Reserved) || s.Reserved > s.OnHand ||
            s.ValueCentavos < 0 || (s.OnHand == 0 && s.ValueCentavos != 0))
            throw new InvalidOperationException("Invalid stock balance");
        return s;
    }

    public static StockBalance Receive(StockBalance s, decimal quantity, long costCentavos)
    {
        Validate(s); Positive(quantity);
        if (costCentavos < 0) throw new ArgumentOutOfRangeException(nameof(costCentavos));
        return Validate(s with { OnHand = checked(s.OnHand + quantity),
            ValueCentavos = checked(s.ValueCentavos + costCentavos) });
    }

    public static decimal AverageCost(StockBalance s)
    {
        Validate(s);
        return s.OnHand == 0 ? 0 : s.ValueCentavos / s.OnHand;
    }

    // Current-stock preview only; identical exact allocation to actual consumption.
    public static long CurrentCost(StockBalance s,decimal quantity)
    {
        Validate(s);Positive(quantity);
        if(quantity>s.OnHand)throw new InvalidOperationException("Insufficient on-hand cost evidence");
        return AllocateCost(s.ValueCentavos,quantity,s.OnHand);
    }

    public static StockBalance Reserve(StockBalance s, decimal quantity)
    {
        Validate(s); Positive(quantity);
        if (quantity > s.OnHand - s.Reserved) throw new InvalidOperationException("Insufficient available stock");
        return Validate(s with { Reserved = checked(s.Reserved + quantity) });
    }

    public static StockBalance Release(StockBalance s, decimal quantity)
    {
        Validate(s); Positive(quantity);
        if (quantity > s.Reserved) throw new InvalidOperationException("Insufficient reservation");
        return Validate(s with { Reserved = s.Reserved - quantity });
    }

    // Caller verifies that this exact reservation belongs to the order and has not been consumed.
    public static Consumption ConsumeReserved(StockBalance s, decimal quantity)
    {
        Validate(s); Positive(quantity);
        if (quantity > s.Reserved) throw new InvalidOperationException("Insufficient reservation");
        long cost = AllocateCost(s.ValueCentavos, quantity, s.OnHand);
        return new(Validate(s with { OnHand = s.OnHand - quantity, Reserved = s.Reserved - quantity,
            ValueCentavos = checked(s.ValueCentavos - cost) }), cost);
    }

    // Exact rational calculation avoids decimal division double-rounding at centavo ties.
    // Validate operands before conversion; no rounding to a database scale.
    internal static BigInteger MicroUnits(decimal quantity)
    {
        decimal whole = decimal.Truncate(quantity);
        return new BigInteger(whole) * 1_000_000 + new BigInteger((quantity - whole) * 1_000_000m);
    }

    private static long AllocateCost(long value, decimal consuming, decimal onHand)
    {
        if (consuming == onHand) return value;
        BigInteger denominator = MicroUnits(onHand);
        BigInteger quotient = BigInteger.DivRem(new BigInteger(value) * MicroUnits(consuming),
            denominator, out BigInteger remainder);
        int midpoint = (remainder * 2).CompareTo(denominator);
        if (midpoint > 0 || (midpoint == 0 && !quotient.IsEven)) quotient++;
        return checked((long)quotient);
    }

    // Full historical movement return only. Caller validates reference, quantities, and single reversal.
    public static StockBalance ReturnConsumed(StockBalance s, decimal originalQuantity, long originalCostCentavos) =>
        Receive(s, originalQuantity, originalCostCentavos);

    public static IReadOnlyList<Demand> FreezeDemand(StockStrategy strategy, Guid packagedItem,
        decimal soldQuantity, decimal? publishedYield, IReadOnlyList<Demand>? publishedRecipe)
    {
        Positive(soldQuantity);
        if (strategy == StockStrategy.NonStockService)
        {
            if (publishedRecipe is not null || publishedYield is not null)
                throw new InvalidOperationException("Service cannot carry a recipe");
            return Array.Empty<Demand>();
        }
        if (strategy == StockStrategy.PackagedTracked)
        {
            if (packagedItem == Guid.Empty || publishedRecipe is not null || publishedYield is not null)
                throw new InvalidOperationException("Invalid packaged binding");
            return Array.AsReadOnly(new[] { new Demand(packagedItem, soldQuantity) });
        }
        if (strategy != StockStrategy.RecipeDriven || publishedYield is null || publishedRecipe is null ||
            publishedRecipe.Count == 0)
            throw new InvalidOperationException("Published recipe required");
        decimal yield = Positive(publishedYield.Value);
        // Aggregate exact base-unit numerators before dividing by yield. Never round each line.
        var lines = publishedRecipe.Select(line =>
        {
            if (line.ItemId == Guid.Empty) throw new InvalidOperationException("Missing ingredient");
            return (line.ItemId, Units: MicroUnits(Positive(line.Quantity)));
        }).GroupBy(x => x.ItemId).Select(g =>
        {
            var total = g.Aggregate(BigInteger.Zero, (sum, x) => sum + x.Units);
            var units = BigInteger.DivRem(total * MicroUnits(soldQuantity), MicroUnits(yield), out var remainder);
            if (remainder != 0 || units <= 0 || units > MicroUnits(MaxQuantity))
                throw new InvalidOperationException("Recipe demand is not exactly representable at scale six");
            return new Demand(g.Key, (decimal)units / 1_000_000m);
        }).OrderBy(x => x.ItemId).ToArray();
        return Array.AsReadOnly(lines);
    }
}

public sealed record JournalLine(Guid AccountId, long DebitCentavos, long CreditCentavos);
public static class JournalRules
{
    // Account authorization, uniqueness, source identity and period lock are persistence requirements.
    public static IReadOnlyList<JournalLine> Validate(IReadOnlyList<JournalLine> lines, bool periodOpen)
    {
        if (!periodOpen) throw new InvalidOperationException("Accounting period closed");
        if (lines.Count < 2) throw new InvalidOperationException("At least two journal lines required");
        long debit = 0, credit = 0;
        foreach (var line in lines)
        {
            if (line.AccountId == Guid.Empty || line.DebitCentavos < 0 || line.CreditCentavos < 0 ||
                (line.DebitCentavos == 0) == (line.CreditCentavos == 0))
                throw new InvalidOperationException("One positive journal side required");
            debit = checked(debit + line.DebitCentavos);
            credit = checked(credit + line.CreditCentavos);
        }
        if (debit != credit) throw new InvalidOperationException("Unbalanced journal");
        return Array.AsReadOnly(lines.ToArray());
    }

    public static IReadOnlyList<JournalLine> Reverse(IReadOnlyList<JournalLine> original, bool reversalPeriodOpen)
    {
        var frozen = Validate(original, true);
        return Validate(frozen.Select(x => new JournalLine(x.AccountId, x.CreditCentavos, x.DebitCentavos))
            .ToArray(), reversalPeriodOpen);
    }
}

public static class ProcurementRules
{
    // Receipts must also match PO line, supplier, branch and approved state under transaction lock.
    public static decimal RemainingAfterReceipt(decimal ordered, decimal alreadyReceived, decimal receiving)
    {
        StockRules.Positive(ordered); StockRules.Positive(receiving);
        if (!StockRules.Representable(alreadyReceived) || alreadyReceived > ordered ||
            receiving > ordered - alreadyReceived)
            throw new InvalidOperationException("Over-receipt or invalid receipt history");
        return ordered - alreadyReceived - receiving;
    }

    public static long OutstandingAfterAllocation(Guid documentBranch, Guid paymentBranch,
        Guid documentParty, Guid paymentParty, long outstandingCentavos, long allocatingCentavos)
    {
        if (documentBranch == Guid.Empty || documentParty == Guid.Empty || documentBranch != paymentBranch ||
            documentParty != paymentParty || outstandingCentavos < 0 || allocatingCentavos <= 0 ||
            allocatingCentavos > outstandingCentavos)
            throw new InvalidOperationException("Invalid settlement allocation");
        return outstandingCentavos - allocatingCentavos;
    }

    public static void ValidatePayout(long grossCentavos, long feeCentavos, long netCentavos)
    {
        if (grossCentavos <= 0 || feeCentavos < 0 || netCentavos < 0 ||
            feeCentavos > grossCentavos || netCentavos != grossCentavos - feeCentavos)
            throw new InvalidOperationException("Merchant payout mismatch");
    }
}
