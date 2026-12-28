using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record PublishPurchasingUnit(Guid SourceId,Guid RevisionId,Guid ItemId,Guid? SupplierId,string Name,decimal BaseQuantity);
public sealed record RetirePurchasingUnit(Guid SourceId,Guid RevisionId);
public sealed record PurchasingUnitRow(Guid RevisionId,Guid ItemId,Guid? SupplierId,string Name,string BaseUnit,decimal BaseQuantity,bool Retired);
public sealed record PurchasingUnitUse(Guid SourceId,Guid DocumentId,string Kind,Guid ItemId,Guid RevisionId,decimal EnteredQuantity,decimal BaseQuantity);

public sealed partial class PostgresErpTransactions
{
    private static void PurchasingUnitsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Purchasing units require separately qualified development profile");
#endif
    }
    public Task<List<PurchasingUnitRow>> PurchasingUnitsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        PurchasingUnitsEnabled();Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT u.revision_id,u.item_id,u.supplier_id,u.name,u.base_unit,u.base_quantity,r.revision_id IS NOT NULL FROM erp_purchasing_unit u LEFT JOIN erp_purchasing_unit_retirement r USING(branch_id,revision_id) WHERE u.branch_id=@branch ORDER BY u.name,u.revision_id LIMIT @limit OFFSET @offset",
            r=>new PurchasingUnitRow(r.GetGuid(0),r.GetGuid(1),NullableGuid(r,2),r.GetString(3),r.GetString(4),r.GetDecimal(5),r.GetBoolean(6)),Page(limit,offset));
    }
    public Task<List<PurchasingUnitUse>> PurchasingUnitUsesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        PurchasingUnitsEnabled();Scope(w,"procurement_read");
        return new Sql(w,ct).Read("SELECT source_id,document_id,kind,item_id,revision_id,entered_quantity,base_quantity FROM erp_purchasing_unit_use WHERE branch_id=@branch ORDER BY kind,document_id,item_id LIMIT @limit OFFSET @offset",
            r=>new PurchasingUnitUse(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetGuid(3),r.GetGuid(4),r.GetDecimal(5),r.GetDecimal(6)),Page(limit,offset));
    }
    public Task<ErpResult> PublishPurchasingUnitAsync(PlatformWork w,PublishPurchasingUnit c,CancellationToken ct)
    {
        PurchasingUnitsEnabled();Scope(w,"stock_setup");Required(c.ItemId);Required(c.RevisionId);
        if(c.SourceId!=c.RevisionId)throw new ArgumentException("Source-bound immutable unit revision required");
        c=c with{Name=Label(c.Name),BaseQuantity=Quantity(c.BaseQuantity)};
        return Execute(w,"proc_purchasing_unit_publish",c.SourceId,c,async s=>{
            var unit=await s.One("SELECT base_unit FROM erp_item WHERE branch_id=@branch AND item_id=@id AND active FOR SHARE",r=>r.GetString(0),("id",c.ItemId));
            if(c.SupplierId is Guid supplier)await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@id AND active AND supplier FOR SHARE",r=>r.GetGuid(0),("id",Required(supplier)));
            await s.Changed("INSERT INTO erp_purchasing_unit(branch_id,revision_id,item_id,supplier_id,name,base_unit,base_quantity,source_id,actor) VALUES(@branch,@revision,@item,@supplier,@name,@unit,@factor,@source,@actor)",
                ("revision",c.RevisionId),("item",c.ItemId),("supplier",c.SupplierId),("name",c.Name),("unit",unit),("factor",c.BaseQuantity),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }
    public Task<ErpResult> RetirePurchasingUnitAsync(PlatformWork w,RetirePurchasingUnit c,CancellationToken ct)
    {
        PurchasingUnitsEnabled();Scope(w,"stock_setup");Required(c.RevisionId);
        return Execute(w,"proc_purchasing_unit_retire",c.SourceId,c,async s=>{
            await s.One("SELECT revision_id FROM erp_purchasing_unit WHERE branch_id=@branch AND revision_id=@id",r=>r.GetGuid(0),("id",c.RevisionId));
            await s.Changed("INSERT INTO erp_purchasing_unit_retirement(branch_id,revision_id,source_id,actor) VALUES(@branch,@id,@source,@actor)",("id",c.RevisionId),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }
    private static async Task<decimal> PurchasingQuantity(Sql s,Guid item,Guid supplier,decimal entered,string? unit,Guid? revision,Guid source,Guid document,string kind,Guid? order=null)
    {
        if(revision is null)return await EnteredQuantity(s,item,entered,unit);
        PurchasingUnitsEnabled();Required(revision.Value);
        if(unit is not null)throw new ArgumentException("Choose either a standard unit or an item-bound purchasing revision");
        var factor=await s.One("SELECT base_quantity,base_unit,supplier_id FROM erp_purchasing_unit WHERE branch_id=@branch AND revision_id=@id AND item_id=@item",r=>(Quantity:r.GetDecimal(0),Unit:r.GetString(1),Supplier:NullableGuid(r,2)),("id",revision),("item",item));
        if(factor.Supplier.HasValue&&factor.Supplier!=supplier)throw new InvalidOperationException("Purchasing unit belongs to another supplier");
        var retired=await s.One("SELECT EXISTS(SELECT 1 FROM erp_purchasing_unit_retirement WHERE branch_id=@branch AND revision_id=@id)",r=>r.GetBoolean(0),("id",revision));
        // Existing orders retain their immutable conversion after retirement; new requests cannot adopt it.
        if(retired&&(order is null||!await s.One("SELECT EXISTS(SELECT 1 FROM erp_purchasing_unit_use WHERE branch_id=@branch AND document_id=@order AND kind='order' AND item_id=@item AND revision_id=@revision)",r=>r.GetBoolean(0),("order",order),("item",item),("revision",revision))))
            throw new InvalidOperationException("Purchasing unit is retired");
        var current=await s.One("SELECT base_unit FROM erp_item WHERE branch_id=@branch AND item_id=@item AND active",r=>r.GetString(0),("item",item));
        if(current!=factor.Unit)throw new InvalidOperationException("Purchasing unit base authority changed");
        var basis=current switch{"g"=>IngredientBaseUnit.Gram,"ml"=>IngredientBaseUnit.Milliliter,"each"=>IngredientBaseUnit.Each,_=>throw new InvalidOperationException("Unknown stock unit")};
        var enteredUnit=current switch{"g"=>IngredientUnit.Gram,"ml"=>IngredientUnit.Milliliter,_=>IngredientUnit.Each};
        var normalized=IngredientQuantityRules.NormalizePackage(item,entered,new(item,factor.Quantity,enteredUnit),basis);
        await s.Changed("INSERT INTO erp_purchasing_unit_use(branch_id,source_id,document_id,kind,item_id,revision_id,entered_quantity,base_quantity) VALUES(@branch,@source,@document,@kind,@item,@revision,@entered,@base)",
            ("source",source),("document",document),("kind",kind),("item",item),("revision",revision),("entered",entered),("base",normalized));
        return normalized;
    }
}
