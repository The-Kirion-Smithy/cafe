using Cafe.Api.Modules.Erp;
using Xunit;

namespace Cafe.Erp.Tests;

public class ErpRulesTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-000000000003");

    [Fact]
    public void WeightedReceiptReserveConsumeAndReturnConserveValue()
    {
        var s = StockRules.Receive(new(0, 0, 0), 10, 1000);
        s = StockRules.Receive(s, 5, 1000);
        Assert.Equal(2000m / 15, StockRules.AverageCost(s));
        s = StockRules.Reserve(s, 3);
        Assert.Equal(2000, s.ValueCentavos);
        var movement = StockRules.ConsumeReserved(s, 3);
        Assert.Equal(400, movement.CostCentavos);
        Assert.Equal(new StockBalance(12, 0, 1600), movement.Balance);
        Assert.Equal(new StockBalance(15, 0, 2000),
            StockRules.ReturnConsumed(movement.Balance, 3, movement.CostCentavos));
    }

    [Fact]
    public void FinalDepletionTakesResidualCentavo()
    {
        var s = StockRules.Reserve(new(3, 0, 100), 3);
        var first = StockRules.ConsumeReserved(s, 1);
        var second = StockRules.ConsumeReserved(first.Balance, 1);
        var third = StockRules.ConsumeReserved(second.Balance, 1);
        Assert.Equal(100, first.CostCentavos + second.CostCentavos + third.CostCentavos);
        Assert.Equal(new StockBalance(0, 0, 0), third.Balance);
    }

    [Fact]
    public void ExactHalfEvenAtNonterminatingQuantityRatios()
    {
        var low = StockRules.ConsumeReserved(StockRules.Reserve(new(6, 0, 3), 1), 1);
        var high = StockRules.ConsumeReserved(StockRules.Reserve(new(6, 0, 9), 1), 1);
        Assert.Equal(0L, low.CostCentavos);
        Assert.Equal(2L, high.CostCentavos);
        Assert.Equal(3L, low.Balance.ValueCentavos);
        Assert.Equal(7L, high.Balance.ValueCentavos);
    }

    [Fact]
    public void ShortageAndUnreservedConsumptionRefused()
    {
        var s = StockRules.Reserve(new(4, 0, 400), 3);
        Assert.Throws<InvalidOperationException>(() => StockRules.Reserve(s, 2));
        Assert.Throws<InvalidOperationException>(() => StockRules.ConsumeReserved(s, 4));
        Assert.Throws<InvalidOperationException>(() => StockRules.Release(s, 4));
        Assert.Equal(new StockBalance(4, 0, 400), StockRules.Release(s, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => StockRules.Receive(s, -1, 1));
    }

    [Fact]
    public void MissingRecipeFailsClosedAndStrategiesAreDistinct()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StockRules.FreezeDemand(StockStrategy.RecipeDriven, A, 1, null, null));
        Assert.Throws<InvalidOperationException>(() =>
            StockRules.FreezeDemand(StockStrategy.RecipeDriven, A, 1, 1, Array.Empty<Demand>()));
        Assert.Equal(new Demand(A, 2), Assert.Single(
            StockRules.FreezeDemand(StockStrategy.PackagedTracked, A, 2, null, null)));
        Assert.Empty(StockRules.FreezeDemand(StockStrategy.NonStockService, Guid.Empty, 2, null, null));
        Assert.Throws<InvalidOperationException>(() =>
            StockRules.FreezeDemand(StockStrategy.NonStockService, A, 1, 1, new[] { new Demand(A, 1) }));
    }

    [Fact]
    public void FrozenRecipeGroupsIngredientDemandAndCopiesInput()
    {
        var recipe = new[] { new Demand(B, 1), new Demand(A, 2), new Demand(A, 1) };
        var frozen = StockRules.FreezeDemand(StockStrategy.RecipeDriven, Guid.Empty, 4, 2, recipe);
        recipe[0] = new Demand(B, 99);
        Assert.Equal(new[] { new Demand(A, 6), new Demand(B, 2) }, frozen.ToArray());
    }

    [Fact]
    public void Numeric24Scale6BoundaryAndAggregateOverflowRefused()
    {
        const decimal max=999999999999999999.999999m;
        Assert.Equal(max,StockRules.Positive(max));
        Assert.Equal(max,StockRules.Receive(new(0,0,0),max,1).OnHand);
        Assert.Throws<ArgumentOutOfRangeException>(()=>StockRules.Positive(1000000000000000000m));
        Assert.Throws<ArgumentOutOfRangeException>(()=>StockRules.Positive(0.0000001m));
        Assert.Throws<InvalidOperationException>(()=>StockRules.Receive(new(max,0,1),0.000001m,1));
        Assert.Throws<InvalidOperationException>(()=>StockRules.FreezeDemand(StockStrategy.RecipeDriven,Guid.Empty,1,1,new[]{new Demand(A,max),new Demand(A,0.000001m)}));
    }

    [Fact]
    public void RecipeGroupsBeforeExactDivisionAndRefusesFractionalMicroUnit()
    {
        var grouped=StockRules.FreezeDemand(StockStrategy.RecipeDriven,Guid.Empty,1,3,
            new[]{new Demand(A,1),new Demand(A,1),new Demand(A,1)});
        Assert.Equal(new Demand(A,1),Assert.Single(grouped));
        Assert.Throws<InvalidOperationException>(()=>StockRules.FreezeDemand(StockStrategy.RecipeDriven,Guid.Empty,1,3,new[]{new Demand(A,1)}));
        Assert.Equal(new Demand(A,StockRules.MaxQuantity),Assert.Single(StockRules.FreezeDemand(
            StockStrategy.RecipeDriven,Guid.Empty,1,1,new[]{new Demand(A,StockRules.MaxQuantity)})));
    }

    [Fact]
    public void PublicationReadinessRejectsInexactIncrementAndFreezesOriginalVersion()
    {
        var lines=new[]{new Demand(A,1),new Demand(A,1),new Demand(A,1)};
        var version=new RecipeVersion(B,StockStrategy.RecipeDriven,Guid.Empty,1,3,lines);
        var ready=ReadyRecipe.Publish(version);
        lines[0]=new Demand(A,99);
        Assert.Equal(B,ready.VersionId);
        Assert.Equal(new Demand(A,2),Assert.Single(ready.Freeze(2)));
        Assert.Throws<InvalidOperationException>(()=>ready.Freeze(1.5m));
        Assert.Throws<InvalidOperationException>(()=>ReadyRecipe.Publish(version with {VersionId=C,BaseUnitLines=new[]{new Demand(A,1)}}));
    }

    [Fact]
    public void JournalPostingAndReversalAreBalancedAndDetached()
    {
        var lines = new[] { new JournalLine(A, 1000, 0), new JournalLine(B, 0, 1000),
            new JournalLine(C, 400, 0), new JournalLine(A, 0, 400) };
        var posted = JournalRules.Validate(lines, true);
        lines[0] = new JournalLine(A, 5000, 0);
        var reversed = JournalRules.Reverse(posted, true);
        Assert.Equal(1000, reversed[0].CreditCentavos);
        Assert.Equal(1400, reversed.Sum(x => x.DebitCentavos));
        Assert.Equal(1400, reversed.Sum(x => x.CreditCentavos));
        Assert.Throws<InvalidOperationException>(() => JournalRules.Reverse(posted, false));
    }

    [Fact]
    public void InvalidAndClosedJournalRefused()
    {
        Assert.Throws<InvalidOperationException>(() => JournalRules.Validate(
            new[] { new JournalLine(A, 100, 0), new JournalLine(B, 0, 99) }, true));
        Assert.Throws<InvalidOperationException>(() => JournalRules.Validate(
            new[] { new JournalLine(A, 100, 100), new JournalLine(B, 100, 100) }, true));
        Assert.Throws<InvalidOperationException>(() => JournalRules.Validate(
            new[] { new JournalLine(A, 100, 0), new JournalLine(B, 0, 100) }, false));
    }

    [Fact]
    public void PartialReceiptAndOverReceipt()
    {
        Assert.Equal(3m, ProcurementRules.RemainingAfterReceipt(10, 4, 3));
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.RemainingAfterReceipt(10, 4, 7));
    }

    [Fact]
    public void AllocationRequiresSameBranchPartyAndOutstanding()
    {
        Assert.Equal(300, ProcurementRules.OutstandingAfterAllocation(A, A, B, B, 1000, 700));
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.OutstandingAfterAllocation(A, C, B, B, 1000, 700));
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.OutstandingAfterAllocation(A, A, B, C, 1000, 700));
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.OutstandingAfterAllocation(A, A, B, B, 1000, 1001));
    }

    [Fact]
    public void MerchantPayoutReconcilesGrossFeesAndNet()
    {
        ProcurementRules.ValidatePayout(1000, 25, 975);
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.ValidatePayout(1000, 25, 976));
        Assert.Throws<InvalidOperationException>(() => ProcurementRules.ValidatePayout(1000, -25, 1025));
    }
}
