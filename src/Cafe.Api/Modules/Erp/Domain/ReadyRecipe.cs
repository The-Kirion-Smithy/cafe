using System;
using System.Collections.Generic;
using System.Linq;

namespace Cafe.Api.Modules.Erp;

// Readiness policy for a server-owned published version. No mutable current-recipe lookup
// after confirmation. Inputs are already base units; unsupported conversions fail closed.
public sealed record RecipeVersion(Guid VersionId, StockStrategy Strategy, Guid PackagedItem,
    decimal MinimumSaleIncrement, decimal? Yield, IReadOnlyList<Demand>? BaseUnitLines);
public sealed class ReadyRecipe
{
    public Guid VersionId {get;}
    public StockStrategy Strategy {get;}
    public decimal MinimumSaleIncrement {get;}
    private readonly Guid packagedItem;
    private readonly decimal? yield;
    private readonly IReadOnlyList<Demand>? lines;
    private ReadyRecipe(RecipeVersion version)
    {
        VersionId=version.VersionId;Strategy=version.Strategy;MinimumSaleIncrement=version.MinimumSaleIncrement;
        packagedItem=version.PackagedItem;yield=version.Yield;
        lines=version.BaseUnitLines is null?null:Array.AsReadOnly(version.BaseUnitLines.ToArray());
    }
    public static ReadyRecipe Publish(RecipeVersion version)
    {
        if(version.VersionId==Guid.Empty) throw new ArgumentException("Recipe version required");
        StockRules.Positive(version.MinimumSaleIncrement);
        var ready=new ReadyRecipe(version);
        // A valid increment must be exact; integer multiples remain exact unless range exceeded.
        ready.Freeze(ready.MinimumSaleIncrement);
        return ready;
    }
    public IReadOnlyList<Demand> Freeze(decimal soldQuantity)
    {
        StockRules.Positive(soldQuantity);
        if(StockRules.MicroUnits(soldQuantity)%StockRules.MicroUnits(MinimumSaleIncrement)!=0)
            throw new InvalidOperationException("Sale quantity is not an authorized increment");
        return StockRules.FreezeDemand(Strategy,packagedItem,soldQuantity,yield,lines);
    }
}
