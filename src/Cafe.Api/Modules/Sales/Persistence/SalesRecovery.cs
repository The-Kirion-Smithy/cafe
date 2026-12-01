using System.Text.Json;
using Cafe.Api.Modules.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// D16 qualification-only. W04 owns registration and the corresponding immutable schema.
// No cash completion method: the historical ERP adapter is not implemented.
public sealed record ReviewDispatchedCustody(Guid ReviewId,Guid SaleId,long DeliveryVersion,long SaleVersion,
    Guid OriginalAssigneeId,string Observation,string EvidenceReference,string Reason);
public sealed record ResolveRevokedDispatch(Guid ResolutionId,Guid SaleId,long DeliveryVersion,long SaleVersion,
    Guid OriginalAssigneeId,Guid ReviewId,string EvidenceDigest,Guid RecoveryApprovalId);
public sealed record ApproveRevokedDispatch(Guid ApprovalId,Guid ExecutorId,ResolveRevokedDispatch Command);
public sealed record DispatchCustodyReviewView(Guid ReviewId,Guid SaleId,long DeliveryVersion,string Observation,string EvidenceDigest);
public sealed record ResolveDispatchResult(Guid ResolutionId,Guid SaleId,long DeliveryVersion,long SaleVersion,string State);

public sealed record DrawerRecoveryIntentView(Guid OperationId,Guid ShiftId,long ShiftVersion,Guid DrawerId,Guid TerminalId,
    long CustodyEpoch,Guid OriginalActorId,DateOnly OriginalBusinessDate,string Kind,long AmountCentavos,string Direction,string IntentDigest);
public sealed record ReviewDrawerEffect(Guid ReviewId,Guid OperationId,Guid ShiftId,long ExpectedShiftVersion,
    string IntentDigest,string Observation,string? ObservedDirection,long? ObservedCentavos,
    DateTimeOffset? ObservedEffectAt,string EvidenceReference,string Reason);
public sealed record DrawerEffectReviewView(Guid ReviewId,Guid OperationId,string State,string Observation,string EvidenceDigest);

public sealed partial class SalesTransactions
{
    private sealed record DispatchReview(Guid Sale,long DeliveryVersion,long SaleVersion,Guid OriginalAssignee,
        Guid Observer,string Observation,string EvidenceDigest);
    private sealed record DispatchApproval(Guid Review,Guid Resolution,Guid Executor,Guid Approver,Guid Session,string CommandDigest);

    private static void RecoveryIdentity(SalesRequest request,Guid id)
        =>Must(Id(id)==request.SourceId,"Recovery request source must match its immutable identity");
    private static string RecoveryDigest(string value)
    {
        if(value is null||value.Length!=64||!value.All(Uri.IsHexDigit))throw new ArgumentException("Invalid recovery digest");
        return value.ToUpperInvariant();
    }
    private static async Task<bool> RecoveryGrant(PlatformWork w,Sql s,Guid actor,string action,CancellationToken ct)
        =>await w.Db.Members.AnyAsync(m=>m.BranchId==s.Branch&&m.ActorId==actor&&m.Enabled,ct)
          &&await w.Db.Features.AnyAsync(f=>f.BranchId==s.Branch&&f.Feature=="sales"&&f.Enabled,ct)
          &&await IamPolicy.HasGrantAsync(w.Db,actor,s.Branch,"sales",action,ct);
    private static async Task<bool> RecoveryDriverEligible(PlatformWork w,Sql s,Guid actor,CancellationToken ct)
    {
        foreach(var action in new[]{"delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"})
            if(!await RecoveryGrant(w,s,actor,action,ct))return false;
        return true;
    }
    private static async Task<(Order Order,DeliveryRow Delivery)> RevokedDispatch(PlatformWork w,Sql s,Guid sale,
        long deliveryVersion,long saleVersion,Guid originalAssignee,CancellationToken ct)
    {
        Id(originalAssignee);
        var o=await OrderBy(s,Id(sale));var d=await DeliveryBy(s,o.Id);MatchDelivery(o,d,deliveryVersion);
        Must(o.State=="Ready"&&o.Version==saleVersion&&d.State=="Dispatched"&&d.Assignee==originalAssignee,
            "Original dispatched custody/version required");
        if(s.Actor==originalAssignee)throw new UnauthorizedAccessException("Independent recovery actor required");
        // A session expiration alone does not constitute removal of driver eligibility.
        Must(!await RecoveryDriverEligible(w,s,originalAssignee,ct),"Original driver is still eligible");
        await Paid(s,o);await NoPending(s,o.Shift);
        var sh=await ShiftBy(s,o.Shift);Must(sh.State=="Open","Shift closed");
        return(o,d);
    }
    private static Task<DispatchReview> DispatchReviewBy(Sql s,Guid id)=>s.One("""
        SELECT sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_digest
        FROM sales_delivery_recovery_review WHERE branch_id=@b AND review_id=@id FOR SHARE
        """,x=>new DispatchReview(x.GetGuid(0),x.GetInt64(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetString(5),x.GetString(6)),("id",Id(id)));
    private static async Task<DispatchReview> VerifiedDispatchReview(Sql s,ResolveRevokedDispatch c)
    {
        Id(c.ResolutionId);Id(c.RecoveryApprovalId);
        var review=await DispatchReviewBy(s,c.ReviewId);
        Must(review.Sale==c.SaleId&&review.DeliveryVersion==c.DeliveryVersion&&review.SaleVersion==c.SaleVersion
            &&review.OriginalAssignee==c.OriginalAssigneeId&&review.EvidenceDigest==RecoveryDigest(c.EvidenceDigest)
            &&review.Observation=="ReturnedOriginalSuitable","Exact independently verified original suitable goods required");
        // Disputed custody requires an explicit policy disposition; do not select a convenient earlier positive review.
        Must(await s.One("""
            SELECT NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_review WHERE branch_id=@b AND sale_id=@sale AND delivery_version=@dv AND observation=@disputed)
            AND NOT EXISTS(SELECT 1 FROM sales_delivery_recovery_review e JOIN sales_delivery_recovery_review chosen ON chosen.branch_id=e.branch_id AND chosen.review_id=@chosen
                WHERE e.branch_id=@b AND e.sale_id=@sale AND e.delivery_version=@dv AND e.observation=@unknown AND e.created_at>=chosen.created_at)
            """,x=>x.GetBoolean(0),("sale",c.SaleId),("dv",c.DeliveryVersion),("chosen",c.ReviewId),("disputed","Disputed"),("unknown","Unknown")),"Conflicting or newer unknown custody evidence requires disposition");
        return review;
    }
    public Task<MutationOutcome> ReviewDispatchedCustodyAsync(BranchScope scope,SalesRequest r,ReviewDispatchedCustody c,CancellationToken ct=default)
        =>Run(scope,r,"delivery-custody-review",c.SaleId,c,async(w,s,t)=>{
            RecoveryIdentity(r,c.ReviewId);
            await RevokedDispatch(w,s,c.SaleId,c.DeliveryVersion,c.SaleVersion,c.OriginalAssigneeId,t);
            if(c.Observation is not ("Unknown" or "Disputed" or "ReturnedOriginalSuitable"))
                throw new ArgumentException("Unsupported custody observation");
            var normalized=c with{EvidenceReference=Bounded(c.EvidenceReference,160),Reason=Reason(c.Reason)};
            var evidenceProof=new{branch=s.Branch,observer=s.Actor,command=normalized};
            var digest=Digest(evidenceProof);
            w.BindRecoveryEvidence(JsonSerializer.Serialize(evidenceProof,Json));
            await s.Change("""
                INSERT INTO sales_delivery_recovery_review(branch_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,created_at)
                VALUES(@b,@id,@sale,@dv,@sv,@old,@observer,@observation,@evidence,@reason,@digest,now())
                """,("id",c.ReviewId),("sale",c.SaleId),("dv",c.DeliveryVersion),("sv",c.SaleVersion),("old",c.OriginalAssigneeId),("observer",s.Actor),
                ("observation",c.Observation),("evidence",normalized.EvidenceReference),("reason",normalized.Reason),("digest",digest));
            return new DispatchCustodyReviewView(c.ReviewId,c.SaleId,c.DeliveryVersion,c.Observation,digest);
        },ct);

    public Task<MutationOutcome> ApproveRevokedDispatchAsync(BranchScope scope,SalesRequest r,ApproveRevokedDispatch c,CancellationToken ct=default)
        =>Run(scope,r,"delivery-custody-approve",c.Command?.SaleId??Guid.Empty,c,async(w,s,t)=>{
            ArgumentNullException.ThrowIfNull(c.Command);
            RecoveryIdentity(r,c.ApprovalId);Id(c.ExecutorId);
            var cmd=c.Command;Must(cmd.RecoveryApprovalId==c.ApprovalId,"Approval identity mismatch");
            await RevokedDispatch(w,s,cmd.SaleId,cmd.DeliveryVersion,cmd.SaleVersion,cmd.OriginalAssigneeId,t);
            var review=await VerifiedDispatchReview(s,cmd);
            if(s.Actor==review.Observer||c.ExecutorId==s.Actor||c.ExecutorId==review.Observer||c.ExecutorId==cmd.OriginalAssigneeId
                ||!await RecoveryGrant(w,s,c.ExecutorId,"delivery-custody-resolve",t))
                throw new UnauthorizedAccessException("Distinct observer, approver and authorized executor required");
            var evidenceProof=new{branch=s.Branch,executor=c.ExecutorId,command=cmd};
            var digest=Digest(evidenceProof);
            w.BindRecoveryEvidence(JsonSerializer.Serialize(evidenceProof,Json));
            await s.Change("""
                INSERT INTO sales_delivery_recovery_approval(branch_id,approval_id,review_id,resolution_id,executor_id,approver_id,approver_session_id,command_digest,expires_at,created_at)
                VALUES(@b,@id,@review,@resolution,@executor,@approver,@session,@digest,now()+interval '10 minutes',now())
                """,("id",c.ApprovalId),("review",cmd.ReviewId),("resolution",cmd.ResolutionId),("executor",c.ExecutorId),
                ("approver",s.Actor),("session",s.Session),("digest",digest));
            return new ApprovalView(c.ApprovalId,"delivery-custody-resolve");
        },ct);

    public Task<MutationOutcome> ResolveRevokedDispatchAsync(BranchScope scope,SalesRequest r,ResolveRevokedDispatch c,CancellationToken ct=default)
        =>Run(scope,r,"delivery-custody-resolve",c.SaleId,c,async(w,s,t)=>{
            RecoveryIdentity(r,c.ResolutionId);
            var (o,d)=await RevokedDispatch(w,s,c.SaleId,c.DeliveryVersion,c.SaleVersion,c.OriginalAssigneeId,t);
            var review=await VerifiedDispatchReview(s,c);
            var approval=await s.One("""
                SELECT review_id,resolution_id,executor_id,approver_id,approver_session_id,command_digest
                FROM sales_delivery_recovery_approval WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NULL AND expires_at>now() FOR UPDATE
                """,x=>new DispatchApproval(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetGuid(3),x.GetGuid(4),x.GetString(5)),("id",c.RecoveryApprovalId));
            var evidenceProof=new{branch=s.Branch,executor=s.Actor,command=c};
            if(approval.Review!=c.ReviewId||approval.Resolution!=c.ResolutionId||approval.Executor!=s.Actor
                ||approval.Approver==s.Actor||review.Observer==s.Actor||review.Observer==approval.Approver||approval.Approver==c.OriginalAssigneeId
                ||approval.CommandDigest!=Digest(evidenceProof))
                throw new UnauthorizedAccessException("Recovery approval mismatch");
            var current=await access.RequireAsync(approval.Session,s.Branch,"sales","delivery-custody-approve",t);
            if(current?.ActorId!=approval.Approver)throw new UnauthorizedAccessException("Recovery approver access revoked");
            w.BindRecoveryEvidence(JsonSerializer.Serialize(evidenceProof,Json));
            await s.Change("UPDATE sales_delivery_recovery_approval SET consumed_at=now() WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NULL AND expires_at>now()",("id",c.RecoveryApprovalId));
            await s.Change("""
                INSERT INTO sales_delivery_recovery_resolution(branch_id,resolution_id,approval_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,executor_id,created_at)
                VALUES(@b,@id,@approval,@review,@sale,@dv,@sv,@old,@executor,now())
                """,("id",c.ResolutionId),("approval",c.RecoveryApprovalId),("review",c.ReviewId),("sale",c.SaleId),("dv",d.Version),("sv",o.Version),("old",c.OriginalAssigneeId),("executor",s.Actor));
            await s.Change("""
                UPDATE sales_delivery SET state='Failed',version=version+1,reason='Supervised original suitable goods returned'
                WHERE branch_id=@b AND sale_id=@sale AND state='Dispatched' AND version=@v AND assignee_id=@old
                """,("sale",o.Id),("v",d.Version),("old",c.OriginalAssigneeId));
            w.AppendAudit("sales.delivery-custody-resolved",o.Id.ToString("D"),JsonSerializer.Serialize(new{c.ResolutionId,c.ReviewId,c.RecoveryApprovalId,originalAssignee=c.OriginalAssigneeId,executor=s.Actor,priorVersion=d.Version},Json),r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.delivery-failed",JsonSerializer.Serialize(new{saleId=o.Id,state="Failed",resolutionId=c.ResolutionId},Json),t);
            return new ResolveDispatchResult(c.ResolutionId,o.Id,checked(d.Version+1),o.Version,"Failed");
        },ct);

    private static async Task<(DrawerRecoveryIntentView View,DrawerIntentEncoding.Encoded Preimage)> DrawerRecoveryIntent(Sql s,Guid shiftId,Guid operationId,long expectedVersion)
    {
        var sh=await ShiftBy(s,Id(shiftId));var d=await DrawerOperationBy(s,Id(operationId));PendingDrawer(sh,d);
        Must(sh.State=="Open"&&sh.Version==expectedVersion,"Current original pending drawer custody required");
        if(sh.Cashier==s.Actor)throw new UnauthorizedAccessException("Independent recovery observer required");
        Must(await s.One("SELECT finance_required FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id",x=>x.GetBoolean(0),("id",d.Id)),
            "Legacy drawer operation not eligible for exact-effect recovery");
        var preimage=DrawerIntentEncoding.Pending(d.Id,d.Shift,d.Epoch,d.Actor,d.Terminal,d.Kind,d.Amount,d.Reason,d.Approval);
        return (new DrawerRecoveryIntentView(d.Id,sh.Id,sh.Version,sh.Drawer,sh.Terminal,sh.Epoch,sh.Cashier,sh.Day,
            d.Kind,d.Amount,d.Kind=="CashIn"?"In":"Out",preimage.Digest),preimage);
    }
    public Task<DrawerRecoveryIntentView> ReadDrawerRecoveryIntentAsync(BranchScope scope,Guid shiftId,Guid operationId,long expectedVersion,CancellationToken ct=default)
    {
        if(scope.Feature!="sales"||scope.Action!="drawer-recovery-review")throw new UnauthorizedAccessException();
        return tx.ExecuteAsync(scope,async(w,t)=>(await DrawerRecoveryIntent(new Sql(w,t),shiftId,operationId,expectedVersion)).View,ct);
    }
    public Task<MutationOutcome> ReviewDrawerEffectAsync(BranchScope scope,SalesRequest r,ReviewDrawerEffect c,CancellationToken ct=default)
        =>Run(scope,r,"drawer-recovery-review",c.OperationId,c,async(w,s,t)=>{
            RecoveryIdentity(r,c.ReviewId);
            var (intent,preimage)=await DrawerRecoveryIntent(s,c.ShiftId,c.OperationId,c.ExpectedShiftVersion);
            Must(intent.IntentDigest==RecoveryDigest(c.IntentDigest),"Original intent digest mismatch");
            if(c.Observation is not ("Unknown" or "NoEffect" or "Applied" or "Discrepancy"))throw new ArgumentException("Unsupported observation");
            if(c.ObservedDirection is not (null or "In" or "Out")||c.ObservedCentavos is <0)throw new ArgumentException("Invalid observed effect");
            if(c.Observation=="Unknown")Must(c.ObservedCentavos is null&&c.ObservedDirection is null&&c.ObservedEffectAt is null,"Unknown observation cannot assert a physical effect");
            if(c.Observation=="NoEffect")Must(c.ObservedCentavos==0&&c.ObservedDirection is null&&c.ObservedEffectAt is null,"No-effect observation must assert zero net effect");
            if(c.Observation=="Applied")Must(c.ObservedCentavos==intent.AmountCentavos&&c.ObservedDirection==intent.Direction,"Exact original direction and amount required");
            if(c.ObservedEffectAt is DateTimeOffset observed)Must(observed<=DateTimeOffset.UtcNow,"Observation cannot assert a future effect");
            var normalized=c with{IntentDigest=intent.IntentDigest,EvidenceReference=Bounded(c.EvidenceReference,160),Reason=Reason(c.Reason),ObservedEffectAt=c.ObservedEffectAt?.ToUniversalTime()};
            var evidenceProof=new{branch=s.Branch,observer=s.Actor,intent,command=normalized};
            var digest=Digest(evidenceProof);
            w.BindRecoveryEvidence(JsonSerializer.Serialize(evidenceProof,Json),preimage.Preimage);
            // Optional evidence fields use typed SQL NULLs; no substituted observed time.
            await s.Change("""
                INSERT INTO sales_drawer_recovery_review(branch_id,review_id,operation_id,shift_id,shift_version,drawer_id,terminal_id,custody_epoch,original_actor_id,original_business_date,intent_digest,observer_id,observation,observed_direction,observed_centavos,observed_effect_at,evidence_reference,reason,evidence_digest,created_at)
                VALUES(@b,@id,@operation,@shift,@version,@drawer,@terminal,@epoch,@original,@day,@intent,@observer,@observation,NULLIF(@direction,''),NULLIF(@amount,-1),NULLIF(@effect_at,'')::timestamptz,@evidence,@reason,@digest,now())
                """,("id",c.ReviewId),("operation",intent.OperationId),("shift",intent.ShiftId),("version",intent.ShiftVersion),("drawer",intent.DrawerId),("terminal",intent.TerminalId),
                ("epoch",intent.CustodyEpoch),("original",intent.OriginalActorId),("day",intent.OriginalBusinessDate),("intent",intent.IntentDigest),("observer",s.Actor),
                ("observation",c.Observation),("direction",c.ObservedDirection??""),("amount",c.ObservedCentavos??-1L),("effect_at",normalized.ObservedEffectAt?.ToString("O")??""),
                ("evidence",normalized.EvidenceReference),("reason",normalized.Reason),("digest",digest));
            // Evidence only. Do not release custody or call existing IErpFinance.
            return new DrawerEffectReviewView(c.ReviewId,c.OperationId,"Pending",c.Observation,digest);
        },ct);
}
