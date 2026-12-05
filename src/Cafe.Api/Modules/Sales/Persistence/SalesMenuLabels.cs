using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;
public sealed record PublishMenuLabel(Guid SourceId,Guid VariantId,Guid RevisionId,Guid? ExpectedRevisionId,string ProductName,string Category,string Size,string? Sku,string? Barcode);
public sealed record MenuLabel(Guid VariantId,Guid RevisionId,string ProductName,string Category,string Size,string? Sku,string? Barcode);
public sealed partial class SalesTransactions
{
    private static void MenuLabelsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Menu labels require development/qualification profile");
#endif
    }
    private const string CurrentMenuLabel="NOT EXISTS(SELECT 1 FROM sales_menu_label n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)";
    private const string MenuLabelFields="p.variant_id,p.revision_id,p.product_name,p.category,p.size,p.sku,p.barcode";
    private static MenuLabel MenuLabelFrom(System.Data.Common.DbDataReader r)=>new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetString(4),r.IsDBNull(5)?null:r.GetString(5),r.IsDBNull(6)?null:r.GetString(6));
    private static async Task<MenuLabel?> CurrentLabel(Sql s,Guid variant)=>
        (await s.Read("SELECT "+MenuLabelFields+" FROM sales_menu_label p WHERE p.branch_id=@b AND p.variant_id=@id AND "+CurrentMenuLabel,MenuLabelFrom,("id",Id(variant)))).SingleOrDefault();
    private static string? MenuCode(string? code)
    {
        if(string.IsNullOrWhiteSpace(code))return null;
        var value=code.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(!Regex.IsMatch(value,"\\A[A-Z0-9._:/-]{1,64}\\z",RegexOptions.CultureInvariant))throw new ArgumentException("SKU/barcode requires 1–64 ASCII letters, digits or . _ : / -");
        return value;
    }
    public Task<MutationOutcome> PublishMenuLabelAsync(BranchScope scope,SalesRequest r,PublishMenuLabel c,CancellationToken ct=default)
    {
        MenuLabelsEnabled();if(scope.Feature!="erp"||scope.Action!="catalog_write")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("menu-label",r.Key,Id(r.SourceId),Id(c.VariantId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==Id(c.RevisionId),"Source-bound label revision required");var s=new Sql(w,t);
            await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id FOR SHARE",x=>x.GetGuid(0),("id",c.VariantId));
            var prior=await CurrentLabel(s,c.VariantId);Must(prior?.RevisionId==c.ExpectedRevisionId,"Menu label revision changed");
            var product=Bounded(c.ProductName,160);var category=Bounded(c.Category,160);var size=Bounded(c.Size,80);var sku=MenuCode(c.Sku);var barcode=MenuCode(c.Barcode);
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_menu_label p WHERE p.branch_id=@b AND p.variant_id<>@variant AND "+CurrentMenuLabel+" AND ((CAST(@sku AS text) IS NOT NULL AND p.sku=CAST(@sku AS text)) OR (CAST(@barcode AS text) IS NOT NULL AND p.barcode=CAST(@barcode AS text))))",x=>x.GetBoolean(0),("variant",c.VariantId),("sku",sku),("barcode",barcode)),"Current SKU or barcode already assigned");
            await s.Change("INSERT INTO sales_menu_label(branch_id,variant_id,revision_id,prior_revision_id,product_name,category,size,sku,barcode,actor) VALUES(@b,@variant,@revision,@prior,@product,@category,@size,CAST(@sku AS text),CAST(@barcode AS text),@actor)",("variant",c.VariantId),("revision",c.RevisionId),("prior",c.ExpectedRevisionId),("product",product),("category",category),("size",size),("sku",sku),("barcode",barcode),("actor",s.Actor));
            w.AppendAudit("sales.menu-label",c.VariantId.ToString("D"),"Immutable product/category/size/SKU/barcode revision",r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.menu-label",JsonSerializer.Serialize(new{c.VariantId,c.RevisionId},Json),t);
            return JsonSerializer.Serialize(new{c.VariantId,c.RevisionId},Json);
        },ct);
    }
    public Task<MenuLabel?> ReadMenuLabelAsync(PlatformWork w,Guid variant,CancellationToken ct)
    {
        MenuLabelsEnabled();if(w.Scope.Feature!="erp"||w.Scope.Action!="catalog_read")throw new UnauthorizedAccessException();
        return CurrentLabel(new Sql(w,ct),variant);
    }
    public Task<List<MenuLabel>> MenuLabelsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        MenuLabelsEnabled();if(w.Scope.Feature!="sales"||w.Scope.Action!="menu.read")throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("SELECT "+MenuLabelFields+" FROM sales_menu_label p JOIN sales_catalog c USING(branch_id,variant_id) WHERE p.branch_id=@b AND c.enabled AND "+CurrentMenuLabel+" ORDER BY p.variant_id LIMIT @limit OFFSET @offset",MenuLabelFrom,("limit",limit),("offset",offset));
    }
    private static async Task<MenuLabel?> FreezeMenuLabel(Sql s,Guid variant)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        return await CurrentLabel(s,variant);
#else
        await Task.CompletedTask;return null;
#endif
    }
}
