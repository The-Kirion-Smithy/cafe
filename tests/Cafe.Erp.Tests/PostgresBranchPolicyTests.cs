#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Branch_policies_inherit_defaults_validate_values_and_preserve_immutable_history()
    {
        await using var f=await Fixture.Create();
        var initial=await f.Tx("erp",(w,t)=>f.Service.BranchPoliciesAsync(w,t),"stock_read");
        Assert.Equal(5,initial.Count);
        Assert.All(initial,p=>Assert.True(p.Inherited));
        Assert.Equal("15",initial.Single(p=>p.PolicyKey=="kitchen_prep_warning_minutes").EffectiveValueJson);
        // Unsupported key and out-of-range values refused.
        var badKey=Id();
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,new(badKey,badKey,"unknown_key",null,"true","Bad"),t),"stock_setup"));
        var badVal=Id();
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,new(badVal,badVal,"kitchen_prep_warning_minutes",null,"999","Too high"),t),"stock_setup"));
        // Publish override rev1, exact replay idempotent, stale rev refused, rev2 updates cleanly.
        var r1=Id();var cmd1=new SaveBranchPolicy(r1,r1,"kitchen_prep_warning_minutes",null,"20","Busy weekend prep");
        await f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,cmd1,t),"stock_setup");
        await f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,cmd1,t),"stock_setup");
        var stale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,new(stale,stale,"kitchen_prep_warning_minutes",null,"25","Stale"),t),"stock_setup"));
        var r2=Id();
        await f.Tx("erp",(w,t)=>f.Service.SaveBranchPolicyAsync(w,new(r2,r2,"kitchen_prep_warning_minutes",r1,"25","Peak hour adjustment"),t),"stock_setup");
        var effective=await f.Tx("erp",(w,t)=>f.Service.BranchPoliciesAsync(w,t),"stock_read");
        var prep=effective.Single(p=>p.PolicyKey=="kitchen_prep_warning_minutes");
        Assert.False(prep.Inherited);Assert.Equal("25",prep.EffectiveValueJson);Assert.Equal(r2,prep.RevisionId);
        var hist=await f.Tx("erp",(w,t)=>f.Service.BranchPolicyHistoryAsync(w,"kitchen_prep_warning_minutes",50,0,t),"stock_read");
        Assert.Equal(2,hist.Count);
        Assert.Contains(hist,x=>x.RevisionId==r1&&x.ValueJson=="20");
        Assert.Contains(hist,x=>x.RevisionId==r2&&x.PriorRevisionId==r1&&x.ValueJson=="25");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.BranchPoliciesAsync(w,t),"journal_read"));
    }
}
#endif
