using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales.Domain;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// Only the narrow, prospective, already-applied physical drawer obligation.
// W04 owns schema, privilege, current named scope/device checks and registration;
// W02 owns real mapping/plan validation and balanced journal. No physical payout.
public sealed record HistoricalDrawerRecoveryCommand(Guid OperationId,Guid ReviewId,Guid ResolutionId,
    Guid ApprovalId,Guid ExecutorId,long ExpectedShiftVersion,string PlanDigest,string CommandDigest);
public sealed record HistoricalDrawerApprovalView(Guid ApprovalId,Guid OperationId,Guid ResolutionId,string PlanDigest,string CommandDigest);
public sealed record HistoricalDrawerResolutionView(Guid OperationId,Guid ResolutionId,Guid ApprovalId,Guid ReviewId,
    Guid MovementId,Guid JournalId,Guid ShiftId,Guid ExecutorId,long ResultingShiftVersion);

public sealed partial class SalesTransactions
{
    private static Task<bool> HistoricalCaptureInstalled(Sql s)
        =>s.One("SELECT to_regclass('public.platform_historical_fence') IS NOT NULL",x=>x.GetBoolean(0));

    private IErpHistoricalDrawerFinance HistoricalAdapter()
        =>historical??throw new InvalidOperationException("Guarded historical drawer finance is not installed");

    private async Task<HistoricalDrawerPlan> HistoricalPlan(PlatformWork w,Sql s,HistoricalPreviewRequest request,CancellationToken ct)
    {
        Id(request.OperationId);Id(request.ReviewId);Id(request.ResolutionId);Id(request.IntendedExecutor);
        Must(request.ExpectedShiftVersion>=2&&request.ExpectedShiftVersion<long.MaxValue,"Invalid recovery version");
        if(!await HistoricalCaptureInstalled(s))throw new UnauthorizedAccessException("Guarded historical drawer schema unavailable");
        var plan=await HistoricalAdapter().PreviewAsync(w,request,ct);
        var f=plan.Fields;
        Must(f.Branch==s.Branch&&f.Operation==request.OperationId&&f.Review==request.ReviewId&&f.Resolution==request.ResolutionId
            &&f.IntendedExecutor==request.IntendedExecutor&&f.ExpectedShiftVersion==request.ExpectedShiftVersion,"Recovery plan identity mismatch");
        HistoricalDrawerRecoveryRules.RequireExactDigest(HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Plan(f)),plan.PlanDigest);
        return plan;
    }

    public Task<HistoricalDrawerPlan> PreviewHistoricalDrawerAsync(BranchScope scope,HistoricalPreviewRequest request,CancellationToken ct=default)
    {
        if(scope.Feature!="sales"||scope.Action is not ("drawer-recovery-approve" or "drawer-recovery-resolve"))throw new UnauthorizedAccessException();
        return tx.ExecuteAsync(scope,(w,t)=>HistoricalPlan(w,new Sql(w,t),request,t),ct);
    }

    private async Task<HistoricalDrawerPlan> RequireHistoricalCommand(PlatformWork w,Sql s,HistoricalDrawerRecoveryCommand c,CancellationToken ct)
    {
        Id(c.ApprovalId);
        var plan=await HistoricalPlan(w,s,new(c.OperationId,c.ReviewId,c.ResolutionId,c.ExecutorId,c.ExpectedShiftVersion),ct);
        HistoricalDrawerRecoveryRules.RequireExactDigest(plan.PlanDigest,c.PlanDigest);
        var digest=HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(new(s.Branch,c.ResolutionId,c.OperationId,c.ReviewId,c.ApprovalId,c.ExecutorId,c.PlanDigest)));
        HistoricalDrawerRecoveryRules.RequireExactDigest(digest,c.CommandDigest);
        return plan;
    }

    public Task<MutationOutcome> ApproveHistoricalDrawerAsync(BranchScope scope,SalesRequest r,HistoricalDrawerRecoveryCommand c,CancellationToken ct=default)
        =>Run(scope,r,"drawer-recovery-approve",c.OperationId,c,async(w,s,t)=>{
            RecoveryIdentity(r,c.ApprovalId);
            if(s.Actor==c.ExecutorId)throw new UnauthorizedAccessException("Independent recovery approver required");
            var plan=await RequireHistoricalCommand(w,s,c,t);
            // The guarded function independently locks and revalidates the latest
            // Applied review, authority, original evidence, period and canonical plan.
            await s.One("""
                SELECT created_at,expires_at FROM public.historical_issue(@b,@approval,@op,@review,@resolution,@executor,@actor,@session,@version,@period,@period_version,@plan,@command)
                """,_=>true,("approval",c.ApprovalId),("op",c.OperationId),("review",c.ReviewId),("resolution",c.ResolutionId),("executor",c.ExecutorId),("actor",s.Actor),("session",s.Session),("version",c.ExpectedShiftVersion),("period",plan.Fields.Period),("period_version",plan.Fields.PeriodVersion),("plan",c.PlanDigest),("command",c.CommandDigest));
            return new HistoricalDrawerApprovalView(c.ApprovalId,c.OperationId,c.ResolutionId,c.PlanDigest,c.CommandDigest);
        },ct);

    public Task<MutationOutcome> ResolveHistoricalDrawerAsync(BranchScope scope,SalesRequest r,HistoricalDrawerRecoveryCommand c,CancellationToken ct=default)
        =>Run(scope,r,"drawer-recovery-resolve",c.OperationId,c,async(w,s,t)=>{
            RecoveryIdentity(r,c.ResolutionId);
            if(s.Actor!=c.ExecutorId)throw new UnauthorizedAccessException("Exact named recovery executor required");
            var plan=await RequireHistoricalCommand(w,s,c,t);
            var validation=new HistoricalDrawerValidation(c.OperationId,c.ReviewId,c.ResolutionId,c.ApprovalId,c.ExpectedShiftVersion,c.PlanDigest,c.CommandDigest);
            var adapter=HistoricalAdapter();
            await adapter.ValidateAsync(w,validation,t);
            // Only Sales consumes approval. Stage writes the original custody movement
            // and advances Pending -> Applied/R+1, not another external cash effect.
            await s.One("""
                SELECT consumed_at,consumed_xid FROM public.historical_consume(@b,@approval,@op,@review,@resolution,@executor,@session,@version,@plan,@command)
                """,_=>true,("approval",c.ApprovalId),("op",c.OperationId),("review",c.ReviewId),("resolution",c.ResolutionId),("executor",s.Actor),("session",s.Session),("version",c.ExpectedShiftVersion),("plan",c.PlanDigest),("command",c.CommandDigest));
            var stage=await s.One("""
                SELECT movement_id,resulting_shift_version FROM public.historical_stage(@b,@approval,@op,@executor,@session,@version)
                """,x=>(Movement:x.GetGuid(0),Version:x.GetInt64(1)),("approval",c.ApprovalId),("op",c.OperationId),("executor",s.Actor),("session",s.Session),("version",c.ExpectedShiftVersion));
            Must(stage.Movement==c.OperationId&&stage.Version==checked(c.ExpectedShiftVersion+1),"Exact original movement and shift advance required");
            var posted=await adapter.PostAsync(w,new(validation,stage.Movement,stage.Version),t);
            Must(posted.OperationId==c.OperationId&&posted.MovementId==stage.Movement&&posted.ResultingShiftVersion==stage.Version,"Historical posting receipt mismatch");
            Id(posted.JournalId);
            await s.One("SELECT public.historical_seal(@b,@approval,@op,@resolution,@executor,@session,@movement,@journal,@version)",_=>true,
                ("approval",c.ApprovalId),("op",c.OperationId),("resolution",c.ResolutionId),("executor",s.Actor),("session",s.Session),("movement",stage.Movement),("journal",posted.JournalId),("version",stage.Version));
            var result=new HistoricalDrawerResolutionView(c.OperationId,c.ResolutionId,c.ApprovalId,c.ReviewId,stage.Movement,posted.JournalId,plan.Fields.Shift,s.Actor,stage.Version);
            await w.AppendEventAsync("sales.drawer-recovery-resolved",JsonSerializer.Serialize(result,Json),t);
            // Run adds the exact business audit; platform binds one receipt plus
            // generic audit in this same outer transaction. No ordinary finance fallback.
            return result;
        },ct);
}
