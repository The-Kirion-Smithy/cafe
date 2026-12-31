using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record OpeningFunding(Guid PolicyRevisionId,long CountedCentavos,string EvidenceReference,Guid? PriorShiftTransferId=null,Guid? AdditionalFundingApprovalId=null);
public sealed record PublishOpeningFloatPolicy(Guid SourceId,Guid RevisionId,Guid DrawerId,Guid? ExpectedRevisionId,long AmountCentavos,bool Enabled,string Reason,string FundingMode="FixedFloat",bool AllowAdditionalFunding=false);
public sealed record OpeningFloatPolicyRow(Guid DrawerId,Guid RevisionId,long AmountCentavos,bool Enabled,string Reason,string FundingMode="FixedFloat",bool AllowAdditionalFunding=false);
public sealed record OpeningRegisterRow(Guid DrawerId,Guid TerminalId,string? Label,bool Enabled);
public sealed record EligibleOpeningCashierRow(Guid CashierId,string DisplayName);
public sealed record ApproveOpeningAdditionalFunding(Guid SourceId,Guid ApprovalId,Guid DrawerId,Guid CashierId,long AmountCentavos,string Reason);
public sealed record OpeningAdditionalFundingRow(Guid ApprovalId,Guid DrawerId,Guid CashierId,Guid ApprovedBy,long AmountCentavos,string Reason,Guid? ConsumedByShiftId,DateTimeOffset ExpiresAt,bool Expired);
public sealed record ShiftCashTransferRow(Guid TransferId,Guid FromShiftId,long FromCountVersion,Guid DrawerId,long AmountCentavos,Guid HandedOverBy,Guid VerifiedBy,string EvidenceReference,Guid? AcceptedByShiftId);

public sealed partial class SalesTransactions
{
    private sealed record OpeningPolicy(Guid RevisionId,long AmountCentavos,bool Enabled,string FundingMode,bool AllowAdditionalFunding);

    public Task<MutationOutcome> PublishOpeningFloatPolicyAsync(BranchScope scope,SalesRequest r,PublishOpeningFloatPolicy c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","opening-float-policy",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId&&c.AmountCentavos>=0,"Source-bound nonnegative opening float required");
            Must(c.FundingMode is "FixedFloat" or "PriorShiftTransfer" or "Hybrid","Valid opening funding mode required");
            await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled FOR SHARE",x=>x.GetGuid(0),("drawer",Id(c.DrawerId)));
            var prior=await s.Read("SELECT revision_id FROM sales_opening_float_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("drawer",c.DrawerId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Opening float policy revision changed");
            await s.Change("INSERT INTO sales_opening_float_policy(branch_id,revision_id,prior_revision_id,drawer_id,amount_centavos,enabled,reason,actor,funding_mode,allow_additional_funding) VALUES(@b,@rev,@prior,@drawer,@amount,@enabled,@reason,@actor,@mode,@allow_add)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("drawer",c.DrawerId),("amount",c.AmountCentavos),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor),("mode",c.FundingMode),("allow_add",c.AllowAdditionalFunding));
            return new{c.RevisionId,c.DrawerId,c.FundingMode,c.AllowAdditionalFunding};
        },ct);

    public Task<List<OpeningFloatPolicyRow>> OpeningFloatPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.drawer_id,p.revision_id,p.amount_centavos,p.enabled,p.reason,p.funding_mode,p.allow_additional_funding FROM sales_opening_float_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.drawer_id",
            x=>new OpeningFloatPolicyRow(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetBoolean(3),x.GetString(4),x.GetString(5),x.GetBoolean(6)));
    }

    public Task<List<OpeningRegisterRow>> OpeningRegistersAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT drawer_id,terminal_id,label,enabled FROM sales_register WHERE branch_id=@b ORDER BY label NULLS LAST,drawer_id",
            x=>new OpeningRegisterRow(x.GetGuid(0),x.GetGuid(1),x.IsDBNull(2)?null:x.GetString(2),x.GetBoolean(3)));
    }

    public async Task<List<EligibleOpeningCashierRow>> EligibleOpeningCashiersAsync(PlatformWork w,Guid drawerId,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        var s=new Sql(w,ct);
        await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled",x=>x.GetGuid(0),("drawer",Id(drawerId)));
        var candidates=await s.Read("""
            SELECT m."ActorId",u."DisplayName" FROM branch_members m
            JOIN named_users u ON u."Id"=m."ActorId"
            WHERE m."BranchId"=@b AND m."Enabled" AND m."ActorId"<>@actor
              AND NOT EXISTS(SELECT 1 FROM sales_shift sh WHERE sh.branch_id=m."BranchId" AND sh.cashier_id=m."ActorId" AND sh.state<>'Closed')
            ORDER BY u."DisplayName",m."ActorId" LIMIT 200
            """,x=>new EligibleOpeningCashierRow(x.GetGuid(0),x.GetString(1)),("actor",s.Actor));
        var eligible=new List<EligibleOpeningCashierRow>();
        foreach(var cashier in candidates)
            if(await IamPolicy.HasGrantAsync(w.Db,cashier.CashierId,s.Branch,"sales","open",ct))eligible.Add(cashier);
        return eligible;
    }

    public Task<MutationOutcome> ApproveOpeningAdditionalFundingAsync(BranchScope scope,SalesRequest r,ApproveOpeningAdditionalFunding c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","opening-additional-funding",c.ApprovalId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.ApprovalId&&c.AmountCentavos>0,"Source-bound positive additional opening funding required");
            Must(Id(c.CashierId)!=s.Actor,"Independent authorization required for additional opening funding");
            await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled FOR SHARE",x=>x.GetGuid(0),("drawer",Id(c.DrawerId)));
            await s.One("SELECT \"ActorId\" FROM branch_members WHERE \"BranchId\"=@b AND \"ActorId\"=@cashier AND \"Enabled\"",x=>x.GetGuid(0),("cashier",c.CashierId));
            Must(await IamPolicy.HasGrantAsync(w.Db,c.CashierId,s.Branch,"sales","open",t),"Cashier no longer eligible to open a shift");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id=@b AND cashier_id=@cashier AND state<>'Closed')",x=>x.GetBoolean(0),("cashier",c.CashierId)),"Cashier already has active custody");
            await s.Change("INSERT INTO sales_opening_additional_funding(branch_id,approval_id,drawer_id,cashier_id,approved_by,amount_centavos,reason) VALUES(@b,@id,@drawer,@cashier,@actor,@amount,@reason)",
                ("id",c.ApprovalId),("drawer",c.DrawerId),("cashier",c.CashierId),("actor",s.Actor),("amount",c.AmountCentavos),("reason",Bounded(c.Reason,160)));
            return new{c.ApprovalId,c.DrawerId,c.CashierId,c.AmountCentavos};
        },ct);

    public Task<List<OpeningAdditionalFundingRow>> OpeningAdditionalFundingsAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT a.approval_id,a.drawer_id,a.cashier_id,a.approved_by,a.amount_centavos,a.reason,u.shift_id,
              a.created_at + interval '10 minutes',a.created_at + interval '10 minutes' <= clock_timestamp()
            FROM sales_opening_additional_funding a
            LEFT JOIN sales_opening_additional_funding_use u ON u.branch_id=a.branch_id AND u.approval_id=a.approval_id
            WHERE a.branch_id=@b AND (@mgr OR a.cashier_id=@actor)
            ORDER BY a.created_at DESC,a.approval_id
            """,x=>new OpeningAdditionalFundingRow(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetGuid(3),x.GetInt64(4),x.GetString(5),x.IsDBNull(6)?null:x.GetGuid(6),new DateTimeOffset(x.GetDateTime(7),TimeSpan.Zero),x.GetBoolean(8)),
            ("mgr",w.Scope.Action=="approve-cash-operation"),("actor",w.Scope.ActorId));
    }

    public Task<List<ShiftCashTransferRow>> ShiftCashTransfersAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT t.transfer_id,t.from_shift_id,t.from_count_version,t.drawer_id,t.amount_centavos,t.handed_over_by,t.verified_by,t.evidence_reference,a.shift_id
            FROM sales_shift_cash_transfer t
            LEFT JOIN sales_shift_cash_transfer_acceptance a ON a.branch_id=t.branch_id AND a.transfer_id=t.transfer_id
            WHERE t.branch_id=@b ORDER BY t.created_at DESC,t.transfer_id
            """,x=>new ShiftCashTransferRow(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetGuid(3),x.GetInt64(4),x.GetGuid(5),x.GetGuid(6),x.GetString(7),x.IsDBNull(8)?null:x.GetGuid(8)));
    }

    private static async Task<OpeningPolicy?> RequireOpeningFunding(PlatformWork w,Sql s,OpenDrawer c)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var policies=await s.Read("SELECT p.revision_id,p.amount_centavos,p.enabled,p.funding_mode,p.allow_additional_funding FROM sales_opening_float_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_opening_float_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x=>new OpeningPolicy(x.GetGuid(0),x.GetInt64(1),x.GetBoolean(2),x.GetString(3),x.GetBoolean(4)),("drawer",c.DrawerId));
        Must(policies.Count<=1,"Ambiguous opening float policy");
        if(policies.Count==0){Must(c.Funding is null,"Opening funding policy is absent");return null;}
        var policy=policies[0];
        Must(policy.Enabled,"Opening funding policy disabled");
        Must(c.Funding is not null&&c.Funding.PolicyRevisionId==policy.RevisionId,"Current opening funding policy revision required");
        Bounded(c.Funding!.EvidenceReference,160);

        long transferAmount=0;
        if(c.Funding.PriorShiftTransferId is Guid transferId)
        {
            Must(policy.FundingMode is "PriorShiftTransfer" or "Hybrid","Fixed float policy does not accept prior-shift transfer");
            transferAmount=await s.One("""
                SELECT t.amount_centavos FROM sales_shift_cash_transfer t
                JOIN sales_shift prev ON prev.branch_id=t.branch_id AND prev.shift_id=t.from_shift_id AND prev.state='Closed'
                LEFT JOIN sales_shift_cash_transfer_acceptance a ON a.branch_id=t.branch_id AND a.transfer_id=t.transfer_id
                WHERE t.branch_id=@b AND t.transfer_id=@tid AND t.drawer_id=@drawer AND a.transfer_id IS NULL
                """,x=>x.GetInt64(0),("tid",Id(transferId)),("drawer",c.DrawerId));
        }
        else if(policy.FundingMode=="PriorShiftTransfer")
        {
            throw new InvalidOperationException("Prior-shift transfer policy requires verified closed prior-shift transfer");
        }

        long additionalAmount=0;
        if(c.Funding.AdditionalFundingApprovalId is Guid addId)
        {
            Must(policy.AllowAdditionalFunding,"Additional opening funding is not permitted by drawer policy");
            var additional=await s.One("""
                SELECT a.amount_centavos,a.approved_by FROM sales_opening_additional_funding a
                LEFT JOIN sales_opening_additional_funding_use u ON u.branch_id=a.branch_id AND u.approval_id=a.approval_id
                WHERE a.branch_id=@b AND a.approval_id=@aid AND a.drawer_id=@drawer AND a.cashier_id=@actor AND a.approved_by<>@actor AND u.approval_id IS NULL
                  AND a.created_at + interval '10 minutes' > clock_timestamp()
                """,x=>(Amount:x.GetInt64(0),Approver:x.GetGuid(1)),("aid",Id(addId)),("drawer",c.DrawerId),("actor",s.Actor));
            Must(await IamPolicy.HasGrantAsync(w.Db,additional.Approver,s.Branch,"sales","approve-cash-operation",s.Token),"Funding approver no longer eligible");
            additionalAmount=additional.Amount;
        }

        long baseAmount=policy.FundingMode switch
        {
            "FixedFloat"=>policy.AmountCentavos,
            "PriorShiftTransfer"=>transferAmount,
            _=>c.Funding.PriorShiftTransferId.HasValue?transferAmount:policy.AmountCentavos
        };
        long expectedTotal=checked(baseAmount+additionalAmount);
        Must(c.Funding.CountedCentavos==expectedTotal&&c.OpeningCentavos==expectedTotal,
            "Current opening funding sources and actual opening count must agree");
        return policy;
#else
        await Task.CompletedTask;
        return null;
#endif
    }

    private static async Task RecordOpeningFunding(Sql s,OpenDrawer c,OpeningPolicy? policy)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        if(policy is not null)
        {
            await s.Change("INSERT INTO sales_opening_funding(branch_id,shift_id,policy_revision_id,drawer_id,counted_centavos,evidence_reference,actor,transfer_id,additional_funding_id) VALUES(@b,@shift,@policy,@drawer,@count,@evidence,@actor,@transfer,@add)",
                ("shift",c.ShiftId),("policy",policy.RevisionId),("drawer",c.DrawerId),("count",c.Funding!.CountedCentavos),("evidence",Bounded(c.Funding.EvidenceReference,160)),("actor",s.Actor),("transfer",c.Funding.PriorShiftTransferId),("add",c.Funding.AdditionalFundingApprovalId));
            if(c.Funding.PriorShiftTransferId is Guid transferId)
                await s.Change("INSERT INTO sales_shift_cash_transfer_acceptance(branch_id,transfer_id,shift_id,accepted_by) VALUES(@b,@tid,@shift,@actor)",("tid",transferId),("shift",c.ShiftId),("actor",s.Actor));
            if(c.Funding.AdditionalFundingApprovalId is Guid addId)
                await s.Change("INSERT INTO sales_opening_additional_funding_use(branch_id,approval_id,shift_id) VALUES(@b,@aid,@shift)",("aid",addId),("shift",c.ShiftId));
        }
#else
        await Task.CompletedTask;
#endif
    }
}
