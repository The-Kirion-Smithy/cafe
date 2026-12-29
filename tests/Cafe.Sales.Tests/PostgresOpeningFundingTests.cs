#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Configured_opening_float_requires_exact_policy_and_cashier_count_evidence()
    {
        await using var f=await Fixture.Create();
        var revision=Id();var policyRequest=new SalesRequest(revision,Id().ToString("N"));
        Assert.Equal(f.Drawer,Assert.Single(await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.OpeningRegistersAsync(w,t),f.Manager)).DrawerId);
        await f.Call("approve-cash-operation",(s,a)=>s.PublishOpeningFloatPolicyAsync(a,policyRequest,new(revision,revision,f.Drawer,null,10000,true,"Approved fixed float")),f.Manager);
        var policies=await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.OpeningFloatPoliciesAsync(w,t),f.Manager);
        Assert.Equal(10000,Assert.Single(policies).AmountCentavos);
        async Task Open(long opening,long count,Guid policy,string reference)
        {
            var r=Request();await f.Call("open",(s,a)=>s.OpenAsync(a,r,new(f.ShiftId,f.Drawer,f.Terminal,opening,new(policy,count,reference))));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Open());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Open(10000,9999,revision,"Counted at register"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Open(9999,10000,revision,"Counted at register"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Open(10000,10000,Id(),"Counted at register"));
        await Open(10000,10000,revision,"Counted at register");
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_opening_funding WHERE branch_id=@b AND shift_id=@id AND policy_revision_id=@rev AND counted_centavos=10000",("id",f.ShiftId),("rev",revision)));
        Assert.Equal(10000L,await f.Scalar<long>("SELECT opening_centavos FROM sales_shift WHERE branch_id=@b AND shift_id=@id",("id",f.ShiftId)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Additional_opening_funding_expires_after_ten_minutes_and_is_single_use()
    {
        await using var f=await Fixture.Create();
        var policyId=Id();
        await f.Call("approve-cash-operation",(s,a)=>s.PublishOpeningFloatPolicyAsync(a,new(policyId,"funding-policy"),
            new(policyId,policyId,f.Drawer,null,10000,true,"Fixed float with approved additions","FixedFloat",true)),f.Manager);

        var expiredId=Id();
        await f.Sql("""
            INSERT INTO sales_opening_additional_funding(branch_id,approval_id,drawer_id,cashier_id,approved_by,amount_centavos,reason,created_at)
            VALUES(@b,@id,@drawer,@cashier,@mgr,1000,'Old approval',clock_timestamp()-interval '11 minutes')
            """,("id",expiredId),("drawer",f.Drawer),("cashier",f.Cashier),("mgr",f.Manager));
        var approvals=await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.OpeningAdditionalFundingsAsync(w,t),f.Manager);
        Assert.True(Assert.Single(approvals).Expired);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("open",(s,a)=>s.OpenAsync(a,Request(),
            new(f.ShiftId,f.Drawer,f.Terminal,11000,new(policyId,11000,"Counted cash",null,expiredId)))));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_shift WHERE branch_id=@b AND shift_id=@id",("id",f.ShiftId)));

        var approvalId=Id();
        await f.Call("approve-cash-operation",(s,a)=>s.ApproveOpeningAdditionalFundingAsync(a,new(approvalId,"funding-approval"),
            new(approvalId,approvalId,f.Drawer,f.Cashier,1000,"Independent funding")),f.Manager);
        await f.Call("open",(s,a)=>s.OpenAsync(a,Request(),
            new(f.ShiftId,f.Drawer,f.Terminal,11000,new(policyId,11000,"Counted cash",null,approvalId))));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_opening_additional_funding_use WHERE branch_id=@b AND approval_id=@id",("id",approvalId)));
        Assert.Equal(11000L,await f.Scalar<long>("SELECT opening_centavos FROM sales_shift WHERE branch_id=@b AND shift_id=@id",("id",f.ShiftId)));
    }

    [Fact]
    public async Task Delegated_funding_cashier_discovery_requires_current_open_permission()
    {
        await using var f=await Fixture.Create();
        var cashier=Id(); var role=Id();
        await f.Sql("INSERT INTO named_users(\"Id\",\"Username\",\"DisplayName\",\"PasswordHash\",\"IsOwner\") VALUES(@actor,'funding-'||@actor::text,'Eligible Cashier','h',false)",("actor",cashier));
        await f.Sql("INSERT INTO branch_members(\"BranchId\",\"ActorId\",\"Enabled\") VALUES(@b,@actor,true)",("actor",cashier));
        await f.Sql("INSERT INTO branch_roles(\"BranchId\",\"RoleId\",\"Name\") VALUES(@b,@role,'Opening Cashier')",("role",role));
        await f.Sql("INSERT INTO role_assignments(\"BranchId\",\"ActorId\",\"RoleId\") VALUES(@b,@actor,@role)",("actor",cashier),("role",role));
        async Task<IReadOnlyList<EligibleOpeningCashierRow>> Discover() =>
            await f.ReadWork("sales","approve-cash-operation",(s,w,t)=>s.EligibleOpeningCashiersAsync(w,f.Drawer,t),f.Manager);
        Assert.Empty(await Discover());
        await f.Sql("INSERT INTO role_permissions(\"BranchId\",\"RoleId\",\"Feature\",\"Action\") VALUES(@b,@role,'sales','open')",("role",role));
        Assert.Equal(cashier,Assert.Single(await Discover()).CashierId);
        await f.Sql("DELETE FROM role_permissions WHERE \"BranchId\"=@b AND \"RoleId\"=@role AND \"Feature\"='sales' AND \"Action\"='open'",("role",role));
        Assert.Empty(await Discover());
    }
}
#endif
