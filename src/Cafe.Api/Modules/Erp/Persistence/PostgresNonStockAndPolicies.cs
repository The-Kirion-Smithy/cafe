using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Erp;

public sealed record PublishVariantStrategy(Guid SourceId,Guid RevisionId,Guid VariantId,Guid? ExpectedRevisionId,string Strategy,string Reason);
public sealed record VariantStrategyRow(Guid VariantId,Guid RevisionId,string Strategy,string Reason,Guid ActorId,DateTimeOffset CreatedAt);
public sealed record SaveBranchPolicy(Guid SourceId,Guid RevisionId,string PolicyKey,Guid? ExpectedRevisionId,string ValueJson,string Reason);
public sealed record SaveCompanyPolicyDefault(Guid SourceId,Guid RevisionId,string PolicyKey,Guid? ExpectedRevisionId,string ValueJson,bool Locked,string Reason);
public sealed record BranchPolicyEffectiveRow(string PolicyKey,string Label,string EffectiveValueJson,string DefaultValueJson,bool Inherited,Guid? RevisionId,string? Reason,DateTimeOffset? UpdatedAt,bool CentrallyLocked=false,Guid? CompanyRevisionId=null);
public sealed record BranchPolicyHistoryRow(Guid RevisionId,string PolicyKey,Guid? PriorRevisionId,string ValueJson,string Reason,Guid ActorId,DateTimeOffset CreatedAt);

public sealed partial class PostgresErpTransactions
{
    private static void NonStockAndPoliciesEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Non-stock strategy and branch policy configuration require development/qualification profile");
#endif
    }
    private sealed record PolicySpec(string Key,string Label,string DefaultJson,Func<JsonElement,string> Validate);
    private static readonly PolicySpec[] AllowedPolicies=
    [
        new("receipt_footer_note","Non-fiscal receipt footer note","\"Thank you for visiting!\"",el=>{
            if(el.ValueKind!=JsonValueKind.String)throw new ArgumentException("String required");
            var s=el.GetString()!.Trim();if(s.Length>200)throw new ArgumentException("Max 200 characters");
            return JsonSerializer.Serialize(s,Json);
        }),
        new("kitchen_prep_warning_minutes","Kitchen preparation warning threshold (minutes)","15",el=>{
            if(el.ValueKind!=JsonValueKind.Number||!el.TryGetInt32(out var n)||n is <1 or >120)throw new ArgumentException("Integer 1-120 required");
            return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }),
        new("booking_default_deposit_percent","Suggested booking deposit percentage (0-100)","0",el=>{
            if(el.ValueKind!=JsonValueKind.Number||!el.TryGetInt32(out var n)||n is <0 or >100)throw new ArgumentException("Integer 0-100 required");
            return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }),
        new("lot_expiry_warning_days","Inventory lot expiry warning horizon (days)","7",el=>{
            if(el.ValueKind!=JsonValueKind.Number||!el.TryGetInt32(out var n)||n is <1 or >365)throw new ArgumentException("Integer 1-365 required");
            return n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }),
        new("require_table_for_dine_in_draft","Require table label on Dine-In parked drafts","false",el=>{
            if(el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new ArgumentException("Boolean required");
            return el.GetBoolean()?"true":"false";
        })
    ];

    public Task<ErpResult> PublishVariantStrategyAsync(PlatformWork w,PublishVariantStrategy c,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();Scope(w,"catalog_write");Required(c.RevisionId);Required(c.VariantId);
        if(c.SourceId!=c.RevisionId)throw new ArgumentException("Source-bound strategy revision required");
        if(c.Strategy is not ("packaged_tracked" or "recipe_driven" or "non_stock_service"))throw new ArgumentException("Supported stock strategy required");
        c=c with{Reason=Label(c.Reason)};
        return Execute(w,"proc_variant_strategy",c.SourceId,c,async s=>{
            var hasRecipe=await s.One("SELECT recipe_version_id IS NOT NULL FROM sales_catalog WHERE branch_id=@branch AND variant_id=@id FOR SHARE",r=>r.GetBoolean(0),("id",c.VariantId));
            if(c.Strategy=="recipe_driven"&&!hasRecipe)throw new InvalidOperationException("Recipe-driven strategy requires an existing published recipe binding");
            var prior=await s.Read("SELECT revision_id FROM sales_variant_stock_strategy p WHERE p.branch_id=@branch AND p.variant_id=@id AND NOT EXISTS(SELECT 1 FROM sales_variant_stock_strategy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("id",c.VariantId));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Variant stock strategy revision changed");
            await s.Changed("INSERT INTO sales_variant_stock_strategy(branch_id,revision_id,variant_id,prior_revision_id,strategy,reason,source_id,actor) VALUES(@branch,@rev,@variant,@prior,@strategy,@reason,@source,@actor)",
                ("rev",c.RevisionId),("variant",c.VariantId),("prior",c.ExpectedRevisionId),("strategy",c.Strategy),("reason",c.Reason),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public Task<List<VariantStrategyRow>> VariantStrategiesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();
        var ok=(w.Scope.Feature=="erp"&&w.Scope.Action=="catalog_read")||(w.Scope.Feature=="sales"&&w.Scope.Action=="menu.read");
        if(!ok)throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT p.variant_id,p.revision_id,p.strategy,p.reason,p.actor,p.created_at
            FROM sales_variant_stock_strategy p
            WHERE p.branch_id=@branch AND NOT EXISTS(SELECT 1 FROM sales_variant_stock_strategy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            ORDER BY p.variant_id LIMIT @limit OFFSET @offset
            """,r=>new VariantStrategyRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetGuid(4),new DateTimeOffset(r.GetDateTime(5),TimeSpan.Zero)),Page(limit,offset));
    }

    public Task<ErpResult> SaveCompanyPolicyDefaultAsync(PlatformWork w,SaveCompanyPolicyDefault c,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();Scope(w,"approve_finance");Required(c.RevisionId);
        if(c.SourceId!=c.RevisionId)throw new ArgumentException("Source-bound company policy default required");
        var spec=AllowedPolicies.FirstOrDefault(x=>x.Key==c.PolicyKey?.Trim())??throw new ArgumentException("Unsupported policy key");
        string normalized;
        try{using var doc=JsonDocument.Parse(c.ValueJson);normalized=spec.Validate(doc.RootElement);}
        catch(JsonException){throw new ArgumentException("Valid JSON value required");}
        c=c with{PolicyKey=spec.Key,ValueJson=normalized,Reason=Label(c.Reason)};
        return Execute(w,"proc_company_policy_default",c.SourceId,c,async s=>{
            var prior=await s.Read("SELECT revision_id FROM erp_company_policy_default p WHERE p.policy_key=@key AND NOT EXISTS(SELECT 1 FROM erp_company_policy_default n WHERE n.policy_key=p.policy_key AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("key",c.PolicyKey));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Company policy default revision changed");
            await s.Changed("INSERT INTO erp_company_policy_default(revision_id,policy_key,prior_revision_id,value_json,locked,reason,source_id,actor) VALUES(@rev,@key,@prior,CAST(@val AS jsonb),@locked,@reason,@source,@actor)",
                ("rev",c.RevisionId),("key",c.PolicyKey),("prior",c.ExpectedRevisionId),("val",c.ValueJson),("locked",c.Locked),("reason",c.Reason),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public Task<ErpResult> SaveBranchPolicyAsync(PlatformWork w,SaveBranchPolicy c,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();Scope(w,"stock_setup");Required(c.RevisionId);
        if(c.SourceId!=c.RevisionId)throw new ArgumentException("Source-bound policy revision required");
        var spec=AllowedPolicies.FirstOrDefault(x=>x.Key==c.PolicyKey?.Trim())??throw new ArgumentException("Unsupported policy key");
        string normalized;
        try{using var doc=JsonDocument.Parse(c.ValueJson);normalized=spec.Validate(doc.RootElement);}
        catch(JsonException){throw new ArgumentException("Valid JSON value required");}
        c=c with{PolicyKey=spec.Key,ValueJson=normalized,Reason=Label(c.Reason)};
        return Execute(w,"proc_branch_policy",c.SourceId,c,async s=>{
            var companyLock=await s.Read("SELECT locked FROM erp_company_policy_default p WHERE p.policy_key=@key AND NOT EXISTS(SELECT 1 FROM erp_company_policy_default n WHERE n.policy_key=p.policy_key AND n.prior_revision_id=p.revision_id)",r=>r.GetBoolean(0),("key",c.PolicyKey));
            if(companyLock.Count==1&&companyLock[0])throw new InvalidOperationException("Policy is centrally locked by company governance");
            var prior=await s.Read("SELECT revision_id FROM erp_branch_policy p WHERE p.branch_id=@branch AND p.policy_key=@key AND NOT EXISTS(SELECT 1 FROM erp_branch_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetGuid(0),("key",c.PolicyKey));
            if(prior.Count>1||(prior.Count==0?null:(Guid?)prior[0])!=c.ExpectedRevisionId)throw new InvalidOperationException("Branch policy revision changed");
            await s.Changed("INSERT INTO erp_branch_policy(branch_id,revision_id,policy_key,prior_revision_id,value_json,reason,source_id,actor) VALUES(@branch,@rev,@key,@prior,CAST(@val AS jsonb),@reason,@source,@actor)",
                ("rev",c.RevisionId),("key",c.PolicyKey),("prior",c.ExpectedRevisionId),("val",c.ValueJson),("reason",c.Reason),("source",c.SourceId),("actor",s.Actor));
            return Document();
        },ct);
    }

    public async Task<List<BranchPolicyEffectiveRow>> BranchPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();
        var allowed=(w.Scope.Feature=="erp"&&w.Scope.Action is "stock_read" or "procurement_read")
            ||(w.Scope.Feature=="sales"&&w.Scope.Action is "shift.read" or "kitchen.read");
        if(!allowed)throw new UnauthorizedAccessException();
        var s=new Sql(w,ct);
        var current=await s.Read("""
            SELECT p.policy_key,p.revision_id,p.value_json::text,p.reason,p.created_at
            FROM erp_branch_policy p
            WHERE p.branch_id=@branch AND NOT EXISTS(SELECT 1 FROM erp_branch_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            """,r=>(Key:r.GetString(0),Rev:r.GetGuid(1),Val:r.GetString(2),Reason:r.GetString(3),At:new DateTimeOffset(r.GetDateTime(4),TimeSpan.Zero)));
        var company=await s.Read("""
            SELECT p.policy_key,p.revision_id,p.value_json::text,p.locked,p.reason,p.created_at
            FROM erp_company_policy_default p
            WHERE NOT EXISTS(SELECT 1 FROM erp_company_policy_default n WHERE n.policy_key=p.policy_key AND n.prior_revision_id=p.revision_id)
            """,r=>(Key:r.GetString(0),Rev:r.GetGuid(1),Val:r.GetString(2),Locked:r.GetBoolean(3),Reason:r.GetString(4),At:new DateTimeOffset(r.GetDateTime(5),TimeSpan.Zero)));
        var byKey=current.ToDictionary(x=>x.Key);
        var byCompany=company.ToDictionary(x=>x.Key);
        return AllowedPolicies.Select(spec=>{
            var hasComp=byCompany.TryGetValue(spec.Key,out var comp);
            var defaultJson=hasComp?comp.Val:spec.DefaultJson;
            if(hasComp&&comp.Locked)
                return new BranchPolicyEffectiveRow(spec.Key,spec.Label,comp.Val,defaultJson,true,null,comp.Reason,comp.At,true,comp.Rev);
            if(byKey.TryGetValue(spec.Key,out var row))
                return new BranchPolicyEffectiveRow(spec.Key,spec.Label,row.Val,defaultJson,false,row.Rev,row.Reason,row.At,false,hasComp?comp.Rev:null);
            return new BranchPolicyEffectiveRow(spec.Key,spec.Label,defaultJson,defaultJson,true,null,hasComp?comp.Reason:null,hasComp?comp.At:null,false,hasComp?comp.Rev:null);
        }).ToList();
    }

    public Task<List<BranchPolicyHistoryRow>> BranchPolicyHistoryAsync(PlatformWork w,string? policyKey,int limit,int offset,CancellationToken ct)
    {
        NonStockAndPoliciesEnabled();Scope(w,"stock_read");
        var key=string.IsNullOrWhiteSpace(policyKey)?null:policyKey.Trim();
        var args=Page(limit,offset).Append(("key",(object?)key)).ToArray();
        return new Sql(w,ct).Read("SELECT revision_id,policy_key,prior_revision_id,value_json::text,reason,actor,created_at FROM erp_branch_policy WHERE branch_id=@branch AND (CAST(@key AS text) IS NULL OR policy_key=CAST(@key AS text)) ORDER BY created_at DESC,revision_id LIMIT @limit OFFSET @offset",
            r=>new BranchPolicyHistoryRow(r.GetGuid(0),r.GetString(1),NullableGuid(r,2),r.GetString(3),r.GetString(4),r.GetGuid(5),new DateTimeOffset(r.GetDateTime(6),TimeSpan.Zero)),args);
    }
}
