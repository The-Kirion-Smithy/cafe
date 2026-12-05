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
}
#endif
