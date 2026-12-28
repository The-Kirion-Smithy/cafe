using System;
using System.Numerics;

namespace Cafe.Api.Modules.Erp;

// Canonical stock quantities are grams, milliliters or each. No density conversion.
public enum IngredientBaseUnit { Gram = 1, Milliliter = 2, Each = 3 }
public enum IngredientUnit { Gram = 1, Kilogram = 2, Milliliter = 3, Liter = 4, Each = 5, Piece = 6 }

// An explicit, item-bound input, not a persisted package configuration or universal pack size.
public sealed record ItemPackageFactor(Guid ItemId, decimal QuantityPerPackage, IngredientUnit Unit);

public static class IngredientQuantityRules
{
    private const int MicroScale = 1_000_000;

    // The caller supplies the item's authoritative base unit. All input quantities and
    // outputs must satisfy the existing stock precision and range contract.
    public static decimal Normalize(decimal quantity, IngredientUnit unit, IngredientBaseUnit baseUnit)
    {
        var units = StockRules.MicroUnits(StockRules.Positive(quantity));
        int multiplier = (unit, baseUnit) switch
        {
            (IngredientUnit.Gram, IngredientBaseUnit.Gram) => 1,
            (IngredientUnit.Kilogram, IngredientBaseUnit.Gram) => 1000,
            (IngredientUnit.Milliliter, IngredientBaseUnit.Milliliter) => 1,
            (IngredientUnit.Liter, IngredientBaseUnit.Milliliter) => 1000,
            (IngredientUnit.Each or IngredientUnit.Piece, IngredientBaseUnit.Each) => 1,
            _ => throw new InvalidOperationException("Unsupported ingredient unit or unit family")
        };
        return FromMicroUnits(units * multiplier);
    }

    public static decimal NormalizePackage(Guid itemId, decimal packageQuantity,
        ItemPackageFactor factor, IngredientBaseUnit baseUnit)
    {
        ArgumentNullException.ThrowIfNull(factor);
        if (itemId == Guid.Empty || factor.ItemId != itemId)
            throw new InvalidOperationException("Package factor must belong to the ingredient");
        var packages = StockRules.MicroUnits(StockRules.Positive(packageQuantity));
        var perPackage = StockRules.MicroUnits(Normalize(factor.QuantityPerPackage, factor.Unit, baseUnit));
        // Multiply exact integer micro-units before dividing. Decimal multiplication
        // could silently round an intermediate product before validation.
        var result = BigInteger.DivRem(packages * perPackage, MicroScale, out var remainder);
        if (remainder != 0)
            throw new InvalidOperationException("Package quantity is not exactly representable at scale six");
        return FromMicroUnits(result);
    }

    private static decimal FromMicroUnits(BigInteger units)
    {
        if (units <= 0 || units > StockRules.MicroUnits(StockRules.MaxQuantity))
            throw new ArgumentOutOfRangeException(nameof(units), "Normalized quantity exceeds stock range");
        return StockRules.Positive((decimal)units / MicroScale);
    }
}
