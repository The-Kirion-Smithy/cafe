using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record OpeningFunding(Guid PolicyRevisionId,long CountedCentavos,string EvidenceReference);
public sealed record PublishOpeningFloatPolicy(Guid SourceId,Guid RevisionId,Guid DrawerId,Guid? ExpectedRevisionId,long AmountCentavos,bool Enabled,string Reason);
public sealed record OpeningFloatPolicyRow(Guid DrawerId,Guid RevisionId,long AmountCentavos,bool Enabled,string Reason);
public sealed record OpeningRegisterRow(Guid DrawerId,Guid TerminalId,string? Label,bool Enabled);

public sealed partial class SalesTransactions
{
    private sealed record OpeningPolicy(Guid RevisionId,long AmountCentavos,bool Enabled);

    public Task<MutationOutcome> PublishOpeningFloatPolicyAsync(BranchScope scope,SalesRequest r,PublishOpeningFloatPolicy c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","opening-float-policy",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId&&c.AmountCentavos>=0,"Source-bound nonnegative opening float required");
            await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled FOR SHARE",x=>x.GetGuid(0),("drawer",Id(c.DrawerId)));
            var prior=await s.Read("SELECT revision_id FROM sales_opening_float_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("drawer",c.DrawerId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Opening float policy revision changed");
            await s.Change("INSERT INTO sales_opening_float_policy(branch_id,revision_id,prior_revision_id,drawer_id,amount_centavos,enabled,reason,actor) VALUES(@b,@rev,@prior,@drawer,@amount,@enabled,@reason,@actor)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("drawer",c.DrawerId),("amount",c.AmountCentavos),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor));
            return new{c.RevisionId,c.DrawerId};
        },ct);

    public Task<List<OpeningFloatPolicyRow>> OpeningFloatPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.drawer_id,p.revision_id,p.amount_centavos,p.enabled,p.reason FROM sales_opening_float_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.drawer_id",
            x=>new OpeningFloatPolicyRow(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetBoolean(3),x.GetString(4)));
    }

    public Task<List<OpeningRegisterRow>> OpeningRegistersAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT drawer_id,terminal_id,label,enabled FROM sales_register WHERE branch_id=@b ORDER BY label NULLS LAST,drawer_id",
            x=>new OpeningRegisterRow(x.GetGuid(0),x.GetGuid(1),x.IsDBNull(2)?null:x.GetString(2),x.GetBoolean(3)));
    }

    private static async Task<OpeningPolicy?> RequireOpeningFunding(Sql s,OpenDrawer c)
    {
#if CAFE_QUALIFICATION_BUSINESS
        var policies=await s.Read("SELECT p.revision_id,p.amount_centavos,p.enabled FROM sales_opening_float_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) FOR SHARE OF p",
            x=>new OpeningPolicy(x.GetGuid(0),x.GetInt64(1),x.GetBoolean(2)),("drawer",c.DrawerId));
        Must(policies.Count<=1,"Ambiguous opening float policy");
        if(policies.Count==0){Must(c.Funding is null,"Opening funding policy is absent");return null;}
        var policy=policies[0];
        Must(policy.Enabled,"Opening funding policy disabled");
        Must(c.Funding is not null&&c.Funding.PolicyRevisionId==policy.RevisionId&&c.Funding.CountedCentavos==policy.AmountCentavos&&c.OpeningCentavos==policy.AmountCentavos,
            "Current fixed float and actual opening count must agree");
        Bounded(c.Funding!.EvidenceReference,160);
        return policy;
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    private static Task RecordOpeningFunding(Sql s,OpenDrawer c,OpeningPolicy? policy)
    {
#if CAFE_QUALIFICATION_BUSINESS
        if(policy is not null)
            return s.Change("INSERT INTO sales_opening_funding(branch_id,shift_id,policy_revision_id,drawer_id,counted_centavos,evidence_reference,actor) VALUES(@b,@shift,@policy,@drawer,@count,@evidence,@actor)",
                ("shift",c.ShiftId),("policy",policy.RevisionId),("drawer",c.DrawerId),("count",c.Funding!.CountedCentavos),("evidence",Bounded(c.Funding.EvidenceReference,160)),("actor",s.Actor));
#endif
        return Task.CompletedTask;
    }
}
