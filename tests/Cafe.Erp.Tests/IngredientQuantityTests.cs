using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public class IngredientQuantityTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Fact]
    public void MetricAndPieceAliasesNormalizeExactly()
    {
        Assert.Equal(1000m, IngredientQuantityRules.Normalize(1, IngredientUnit.Kilogram, IngredientBaseUnit.Gram));
        Assert.Equal(1000m, IngredientQuantityRules.Normalize(1, IngredientUnit.Liter, IngredientBaseUnit.Milliliter));
        Assert.Equal(18m, IngredientQuantityRules.Normalize(18, IngredientUnit.Gram, IngredientBaseUnit.Gram));
        Assert.Equal(25m, IngredientQuantityRules.Normalize(25, IngredientUnit.Milliliter, IngredientBaseUnit.Milliliter));
        Assert.Equal(2m, IngredientQuantityRules.Normalize(2, IngredientUnit.Piece, IngredientBaseUnit.Each));
        Assert.Equal(2m, IngredientQuantityRules.Normalize(2, IngredientUnit.Each, IngredientBaseUnit.Each));
        Assert.Equal(0.001m, IngredientQuantityRules.Normalize(0.000001m, IngredientUnit.Kilogram, IngredientBaseUnit.Gram));
    }

    [Fact]
    public void ExplicitItemPackageFactorsNormalizeCartonsAndPacks()
    {
        Assert.Equal(12000m, IngredientQuantityRules.NormalizePackage(A, 12,
            new(A, 1, IngredientUnit.Liter), IngredientBaseUnit.Milliliter));
        Assert.Equal(100m, IngredientQuantityRules.NormalizePackage(B, 2,
            new(B, 50, IngredientUnit.Piece), IngredientBaseUnit.Each));
        Assert.Equal(1500m, IngredientQuantityRules.NormalizePackage(A, 1.5m,
            new(A, 1, IngredientUnit.Kilogram), IngredientBaseUnit.Gram));
    }

    [Fact]
    public void CrossFamilyUnknownUnitAndInvalidPackageIdentityFailClosed()
    {
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.Normalize(1, IngredientUnit.Liter, IngredientBaseUnit.Gram));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.Normalize(1, IngredientUnit.Kilogram, IngredientBaseUnit.Each));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.Normalize(1, IngredientUnit.Piece, IngredientBaseUnit.Milliliter));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.Normalize(1, (IngredientUnit)99, IngredientBaseUnit.Gram));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.Normalize(1, IngredientUnit.Gram, (IngredientBaseUnit)99));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.NormalizePackage(A, 2,
            new(B, 50, IngredientUnit.Each), IngredientBaseUnit.Each));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.NormalizePackage(Guid.Empty, 2,
            new(Guid.Empty, 50, IngredientUnit.Each), IngredientBaseUnit.Each));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.NormalizePackage(A, 2,
            new(A, 1, IngredientUnit.Liter), IngredientBaseUnit.Gram));
        Assert.Throws<ArgumentNullException>(() => IngredientQuantityRules.NormalizePackage(A, 2, null!, IngredientBaseUnit.Gram));
    }

    [Fact]
    public void QuantityAndFactorPrecisionAndPositivityAreEnforced()
    {
        foreach (var invalid in new[] { 0m, -1m, 0.0000001m, StockRules.MaxQuantity + 0.000001m })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.Normalize(invalid, IngredientUnit.Gram, IngredientBaseUnit.Gram));
            Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.NormalizePackage(A, invalid,
                new(A, 1, IngredientUnit.Gram), IngredientBaseUnit.Gram));
            Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.NormalizePackage(A, 1,
                new(A, invalid, IngredientUnit.Gram), IngredientBaseUnit.Gram));
        }
        Assert.Equal(0.000001m, IngredientQuantityRules.NormalizePackage(A, 0.5m,
            new(A, 0.000002m, IngredientUnit.Gram), IngredientBaseUnit.Gram));
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.NormalizePackage(A, 0.5m,
            new(A, 0.000001m, IngredientUnit.Gram), IngredientBaseUnit.Gram));
        // Large exact inputs must not lose a sub-micro remainder to decimal multiplication.
        Assert.Throws<InvalidOperationException>(() => IngredientQuantityRules.NormalizePackage(A, 999999999999.000001m,
            new(A, 100000.000001m, IngredientUnit.Gram), IngredientBaseUnit.Gram));
    }

    [Fact]
    public void NormalizedRangeBoundaryAndOverflowAreEnforced()
    {
        Assert.Equal(StockRules.MaxQuantity, IngredientQuantityRules.Normalize(StockRules.MaxQuantity,
            IngredientUnit.Gram, IngredientBaseUnit.Gram));
        Assert.Equal(StockRules.MaxQuantity, IngredientQuantityRules.NormalizePackage(A, 1,
            new(A, StockRules.MaxQuantity, IngredientUnit.Gram), IngredientBaseUnit.Gram));
        Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.Normalize(1000000000000000m,
            IngredientUnit.Kilogram, IngredientBaseUnit.Gram));
        Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.Normalize(StockRules.MaxQuantity,
            IngredientUnit.Liter, IngredientBaseUnit.Milliliter));
        Assert.Throws<ArgumentOutOfRangeException>(() => IngredientQuantityRules.NormalizePackage(A, 2,
            new(A, StockRules.MaxQuantity, IngredientUnit.Gram), IngredientBaseUnit.Gram));
    }

    [Fact]
    public void NormalizedReceiptAndConsumptionConserveStockAndValue()
    {
        var received = IngredientQuantityRules.Normalize(1, IngredientUnit.Kilogram, IngredientBaseUnit.Gram);
        var demand = IngredientQuantityRules.Normalize(18, IngredientUnit.Gram, IngredientBaseUnit.Gram);
        var stock = StockRules.Receive(new(0, 0, 0), received, 10000);
        var consumed = StockRules.ConsumeReserved(StockRules.Reserve(stock, demand), demand);
        Assert.Equal(180L, consumed.CostCentavos);
        Assert.Equal(new StockBalance(982, 0, 9820), consumed.Balance);
        Assert.Equal(stock, StockRules.ReturnConsumed(consumed.Balance, demand, consumed.CostCentavos));

        var mixed = StockRules.Receive(stock, IngredientQuantityRules.Normalize(0.5m,
            IngredientUnit.Kilogram, IngredientBaseUnit.Gram), 10000);
        Assert.Equal(20000m / 1500m, StockRules.AverageCost(mixed));
        var movement = StockRules.ConsumeReserved(StockRules.Reserve(mixed, demand), demand);
        Assert.Equal(240L, movement.CostCentavos);
        Assert.Equal(new StockBalance(1482, 0, 19760), movement.Balance);
    }

    [Fact]
    public void RecipeFreezesNormalizedBaseUnitsWithoutReinterpretingPackageFactor()
    {
        var original = new ItemPackageFactor(A, 1, IngredientUnit.Kilogram);
        var lines = new[] { new Demand(A, IngredientQuantityRules.NormalizePackage(A, 0.018m,
            original, IngredientBaseUnit.Gram)) };
        var ready = ReadyRecipe.Publish(new(B, StockStrategy.RecipeDriven, Guid.Empty, 1, 1, lines));
        lines[0] = new Demand(A, IngredientQuantityRules.NormalizePackage(A, 0.018m,
            original with { QuantityPerPackage = 2 }, IngredientBaseUnit.Gram));
        Assert.Equal(36m, lines[0].Quantity);
        Assert.Equal(new Demand(A, 18), Assert.Single(ready.Freeze(1)));
        Assert.Equal(new Demand(A, 36), Assert.Single(ready.Freeze(2)));
    }
}
