using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;
public sealed record ModifierIngredient(Guid LocationId,Guid ItemId,decimal Quantity);
public sealed record ModifierOption(Guid OptionId,string Name,long PriceCentavos,IReadOnlyList<ModifierIngredient> Ingredients);
public sealed record ModifierGroup(Guid GroupId,string Name,int Minimum,int Maximum,IReadOnlyList<ModifierOption> Options);
public sealed record ModifierSelection(Guid GroupId,IReadOnlyList<Guid> OptionIds);
public sealed record PublishModifiers(Guid SourceId,Guid VariantId,Guid RevisionId,Guid? ExpectedRevisionId,IReadOnlyList<ModifierGroup> Groups);
public sealed record ModifierMenu(Guid VariantId,Guid? RevisionId,IReadOnlyList<ModifierGroup> Groups);
public sealed record ModifierOptionMenu(Guid OptionId,string Name,long PriceCentavos);
public sealed record ModifierGroupMenu(Guid GroupId,string Name,int Minimum,int Maximum,IReadOnlyList<ModifierOptionMenu> Options);
public sealed record ModifierChoices(Guid VariantId,Guid? RevisionId,IReadOnlyList<ModifierGroupMenu> Groups);
public sealed partial class SalesTransactions
{
    private static void ModifiersEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Modifiers require development/qualification profile");
#endif
    }
    private static async Task<ModifierMenu> ModifierConfiguration(Sql s,Guid variant)
    {
        var rows=await s.Read("SELECT revision_id,groups_json::text FROM sales_modifier_revision p WHERE p.branch_id=@b AND p.variant_id=@id AND NOT EXISTS(SELECT 1 FROM sales_modifier_revision n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>(Id:r.GetGuid(0),Groups:JsonSerializer.Deserialize<List<ModifierGroup>>(r.GetString(1),Json)??throw new InvalidOperationException("Missing modifier configuration")),("id",Id(variant)));
        Must(rows.Count<=1,"Ambiguous modifier configuration");
        return rows.Count==0?new(variant,null,Array.Empty<ModifierGroup>()):new(variant,rows[0].Id,rows[0].Groups);
    }
    public Task<MutationOutcome> PublishModifiersAsync(BranchScope scope,SalesRequest r,PublishModifiers c,CancellationToken ct=default)
    {
        ModifiersEnabled();
        // Configuration is catalog-owned; execution remains the original Sales cart transaction.
        if(scope.Feature!="erp"||scope.Action!="catalog_write")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("menu-modifiers",r.Key,Id(r.SourceId),Id(c.VariantId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==Id(c.RevisionId),"Source-bound modifier revision required");
            var s=new Sql(w,t);
            await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id FOR SHARE",x=>x.GetGuid(0),("id",c.VariantId));
            var prior=await ModifierConfiguration(s,c.VariantId);Must(prior.RevisionId==c.ExpectedRevisionId,"Modifier revision changed");
            if(c.Groups is null||c.Groups.Count>20||c.Groups.Any(x=>x is null)||c.Groups.Select(x=>x.GroupId).Distinct().Count()!=c.Groups.Count)throw new ArgumentException("Up to 20 distinct groups required");
            if(c.Groups.Sum(g=>g.Options?.Count??0)>100||c.Groups.Sum(g=>g.Options?.Sum(o=>o?.Ingredients?.Count??0)??0)>100)throw new ArgumentException("At most 100 options and ingredient requirements per variant");
            var normalized=new List<ModifierGroup>();
            foreach(var group in c.Groups)
            {
                Id(group.GroupId);
                if(group.Options is null||group.Options.Count is <1 or >20||group.Options.Any(x=>x is null)||group.Minimum<0||group.Maximum<1||group.Minimum>group.Maximum||group.Maximum>group.Options.Count||group.Options.Select(x=>x.OptionId).Distinct().Count()!=group.Options.Count)throw new ArgumentException("Valid distinct options and selection bounds required");
                var options=new List<ModifierOption>();
                foreach(var option in group.Options)
                {
                    Id(option.OptionId);if(option.PriceCentavos<0||option.Ingredients is null||option.Ingredients.Count>20||option.Ingredients.Any(x=>x is null)||option.Ingredients.Select(x=>(x.LocationId,x.ItemId)).Distinct().Count()!=option.Ingredients.Count)throw new ArgumentException("Valid price and distinct ingredients required");
                    var ingredients=new List<ModifierIngredient>();
                    foreach(var ingredient in option.Ingredients)
                    {
                        Quantity(ingredient.Quantity);
                        await RequireModifierStock(s,ingredient.LocationId,ingredient.ItemId);
                        ingredients.Add(ingredient with{Quantity=decimal.Parse(ingredient.Quantity.ToString("G29",System.Globalization.CultureInfo.InvariantCulture),System.Globalization.CultureInfo.InvariantCulture)});
                    }
                    options.Add(option with{Name=Bounded(option.Name,100),Ingredients=ingredients});
                }
                normalized.Add(group with{Name=Bounded(group.Name,100),Options=options});
            }
            await s.Change("INSERT INTO sales_modifier_revision(branch_id,variant_id,revision_id,prior_revision_id,groups_json,actor) VALUES(@b,@variant,@revision,@prior,CAST(@groups AS jsonb),@actor)",("variant",c.VariantId),("revision",c.RevisionId),("prior",c.ExpectedRevisionId),("groups",JsonSerializer.Serialize(normalized,Json)),("actor",s.Actor));
            w.AppendAudit("sales.menu-modifiers",c.VariantId.ToString("D"),"Immutable modifier revision",r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.menu-modifiers",JsonSerializer.Serialize(new{c.VariantId,c.RevisionId},Json),t);
            return JsonSerializer.Serialize(new{c.VariantId,c.RevisionId},Json);
        },ct);
    }
    private static Task<bool> RequireModifierStock(Sql s,Guid location,Guid item)=>s.One("SELECT true FROM erp_stock_balance b JOIN erp_item i USING(branch_id,item_id) JOIN erp_location l USING(branch_id,location_id) WHERE b.branch_id=@b AND b.location_id=@loc AND b.item_id=@item AND i.active AND l.active",r=>r.GetBoolean(0),("loc",Id(location)),("item",Id(item)));
    public async Task<ModifierMenu> ReadModifierConfigurationAsync(PlatformWork w,Guid variant,CancellationToken ct)
    {
        ModifiersEnabled();if(w.Scope.Feature!="erp"||w.Scope.Action!="catalog_read")throw new UnauthorizedAccessException();
        // Ingredient requirements are stock-sensitive and require the same extra authority as recipe costs.
        if(await access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"erp","stock_read",ct) is null)throw new UnauthorizedAccessException();
        return await ModifierConfiguration(new Sql(w,ct),variant);
    }
    public async Task<ModifierChoices> ReadModifierChoicesAsync(PlatformWork w,Guid variant,CancellationToken ct)
    {
        ModifiersEnabled();if(w.Scope.Feature!="sales"||w.Scope.Action!="menu.read")throw new UnauthorizedAccessException();
        var s=new Sql(w,ct);await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND enabled",r=>r.GetGuid(0),("id",Id(variant)));
        var menu=await ModifierConfiguration(s,variant);
        return new(variant,menu.RevisionId,menu.Groups.Select(g=>new ModifierGroupMenu(g.GroupId,g.Name,g.Minimum,g.Maximum,g.Options.Select(o=>new ModifierOptionMenu(o.OptionId,o.Name,o.PriceCentavos)).ToArray())).ToArray());
    }
    private sealed record FrozenModifier(Guid GroupId,string Group,Guid OptionId,string Option,long UnitCentavos,IReadOnlyList<ModifierIngredient> Ingredients);
    private sealed record FrozenModifiers(Guid? RevisionId,long UnitCentavos,string Suffix,IReadOnlyList<Component> Components,IReadOnlyList<FrozenModifier> Options);
    private static string SelectionKey(CartLine c)=>Digest(new{c.ModifierRevisionId,c.Modifiers});
    private static async Task<FrozenModifiers> FreezeModifiers(Sql s,CartLine line,int sold,Guid? overrideLocationId=null)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var menu=await ModifierConfiguration(s,line.VariantId);
        var selections=line.Modifiers??Array.Empty<ModifierSelection>();
        var optionalDefaultTap=line.ModifierRevisionId is null&&selections.Count==0&&menu.Groups.All(g=>g.Minimum==0);
        if(!optionalDefaultTap)
            Must(menu.RevisionId==line.ModifierRevisionId,"Modifier revision changed; refresh choices");
        if(selections.Count>20||selections.Any(x=>x is null||x.OptionIds is null)||selections.Select(x=>x.GroupId).Distinct().Count()!=selections.Count)throw new ArgumentException("Distinct modifier groups required");
        Must(selections.All(x=>menu.Groups.Any(g=>g.GroupId==x.GroupId)),"Unknown modifier group");
        var frozen=new List<FrozenModifier>();var components=new List<Component>();long unit=0;
        foreach(var group in menu.Groups)
        {
            var ids=selections.SingleOrDefault(x=>x.GroupId==group.GroupId)?.OptionIds??Array.Empty<Guid>();
            Must(ids.Count>=group.Minimum&&ids.Count<=group.Maximum&&ids.Distinct().Count()==ids.Count,"Modifier selection bounds violated");
            foreach(var optionId in ids.OrderBy(x=>x))
            {
                var option=group.Options.SingleOrDefault(x=>x.OptionId==optionId)??throw new InvalidOperationException("Unknown modifier option");
                unit=checked(unit+option.PriceCentavos);
                foreach(var ingredient in option.Ingredients){var loc=overrideLocationId??ingredient.LocationId;await RequireModifierStock(s,loc,ingredient.ItemId);components.Add(new(loc,ingredient.ItemId,Quantity(checked(ingredient.Quantity*sold))));}
                frozen.Add(new(group.GroupId,group.Name,option.OptionId,option.Name,option.PriceCentavos,option.Ingredients));
            }
        }
        return new(menu.RevisionId,unit,frozen.Count==0?"":" — "+string.Join(", ",frozen.Select(x=>x.Group+": "+x.Option)),components,frozen);
#else
        Must(line.ModifierRevisionId is null&&line.Modifiers is null,"Modifiers unavailable in this profile");
        await Task.CompletedTask;return new(null,0,"",Array.Empty<Component>(),Array.Empty<FrozenModifier>());
#endif
    }
}
