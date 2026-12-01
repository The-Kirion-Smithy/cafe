using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// D29 disposable integration against W04 05c2481a guarded PostgreSQL ABI.
// No standalone transaction, receipt, approval consumption, journal DML, or
// live mapping fallback. W04 alone opts this implementation into its isolated
// historical host composition. Ordinary IErpFinance remains unchanged.
public sealed partial class PostgresErpTransactions : IErpHistoricalDrawerFinance
{
    private sealed record PersistedHistoricalMapping(HistoricalMappingFields Mapping,
        HistoricalAttestationFields Attestation, string PendingPreimage, string ApprovalPreimage,
        string Digest, int CanonicalVersion);

    private static void HistoricalScope(PlatformWork work, params string[] actions)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (work.Scope.Feature != "sales" || Array.IndexOf(actions, work.Scope.Action) < 0)
            throw new UnauthorizedAccessException("Exact historical Sales scope required");
        Required(work.Scope.BranchId);
        Required(work.Scope.ActorId);
        Required(work.Scope.SessionId);
    }

    private static void HistoricalVersion(long value, long minimum)
    {
        if (value < minimum || value == long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    private static HistoricalDrawerKind HistoricalKind(string value) => value switch
    {
        "CashIn" => HistoricalDrawerKind.CashIn,
        "CashOut" => HistoricalDrawerKind.CashOut,
        "Drop" => HistoricalDrawerKind.Drop,
        "Expense" => HistoricalDrawerKind.Expense,
        _ => throw new InvalidOperationException("Unsupported historical drawer kind")
    };

    private static HistoricalDrawerDirection HistoricalDirection(string value) => value switch
    {
        "In" => HistoricalDrawerDirection.In,
        "Out" => HistoricalDrawerDirection.Out,
        _ => throw new InvalidOperationException("Unsupported historical direction")
    };

    private static void ExactHistorical(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static PersistedHistoricalMapping DecodeHistoricalMapping(DbDataReader r)
    {
        var a = new HistoricalAttestationFields(
            r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetString(4),
            r.GetString(6), r.GetGuid(8), r.GetGuid(9), r.GetGuid(10), r.GetGuid(11),
            r.GetGuid(12), r.GetGuid(13), r.GetGuid(14), r.GetInt64(15),
            r.GetInt64(16), r.GetInt64(17), r.GetFieldValue<DateOnly>(18),
            HistoricalKind(r.GetString(19)), r.GetInt64(20), r.GetString(21),
            r.GetGuid(23), r.GetGuid(24), r.GetGuid(25),
            r.GetFieldValue<DateTimeOffset>(30));
        ExactHistorical(r.GetString(22) == HistoricalDrawerCanonical.PostingType(a.Kind) &&
            r.GetString(27) == "ContemporaneousSnapshot", "Invalid historical posting or proof kind");
        var mapping = new HistoricalMappingFields(a.Branch, a.MappingEvidence, a.Operation,
            a.OriginalApproval, a.OriginalApprovalDigest, a.Kind, a.Day, a.MappingEvidence.ToString("D"),
            a.Debit, a.Credit, a.Control, HistoricalMappingProofKind.ContemporaneousSnapshot,
            r.GetString(28), r.GetString(29), a.OriginalActor, r.GetString(26),
            r.IsDBNull(31) ? null : r.GetGuid(31), a.AttestedAt);
        return new(mapping, a, r.GetString(7), r.GetString(5), r.GetString(32), r.GetInt32(33));
    }

    private static async Task<PersistedHistoricalMapping> ReadHistoricalMapping(
        PlatformWork work, Sql s, Guid operation)
    {
        var proof = await s.One("""
            SELECT branch_id,mapping_evidence_id,operation_id,original_approval_id,
              original_approval_digest,original_approval_preimage,pending_intent_digest,pending_intent_preimage,
              shift_id,drawer_id,terminal_id,original_actor_id,initiating_session_id,original_approver_id,
              original_approver_session_id,custody_epoch,v0,v1,original_business_date,kind,
              amount_centavos,reason,posting_type,debit_account_id,credit_account_id,drawer_control_id,
              issuer_code,proof_kind,proof_reference,proof_content_sha256,attested_at,verified_by,
              mapping_digest,canonical_version
            FROM public.historical_read_mapping(@branch,@actor,@session,@action,@op)
            """, DecodeHistoricalMapping, ("actor",s.Actor), ("session",work.Scope.SessionId),
            ("action",work.Scope.Action), ("op",operation));
        ExactHistorical(proof.Attestation.Branch == s.Branch && proof.Attestation.Operation == operation &&
            proof.CanonicalVersion == HistoricalDrawerCanonical.Version, "Historical mapping identity/version mismatch");
        HistoricalDrawerAccounting.RequireOriginalPreimages(proof.Attestation, proof.PendingPreimage, proof.ApprovalPreimage);
        ExactHistorical(HistoricalDrawerProofRules.RequireProspectiveMapping(proof.Mapping,proof.Attestation) ==
            proof.Digest, "Persisted historical mapping digest mismatch");
        return proof;
    }

    public async Task<HistoricalMappingReceipt> CaptureMappingAsync(PlatformWork work,
        HistoricalCaptureRequest request, CancellationToken ct)
    {
        HistoricalScope(work,"drawer-operation-intent");
        ArgumentNullException.ThrowIfNull(request);
        Required(request.OperationId); Required(request.OriginalApprovalId);
        HistoricalVersion(request.OriginalContextVersion,1);
        ArgumentNullException.ThrowIfNull(request.PendingIntentPreimage);
        ArgumentNullException.ThrowIfNull(request.OriginalApprovalPreimage);
        var s = new Sql(work,ct);
        var result = await s.One("""
            SELECT mapping_evidence_id,mapping_digest,canonical_version
            FROM public.historical_capture(@branch,@actor,@session,@op,@approval,@version,
                @approval_digest,@intent_digest,@intent_preimage,@approval_preimage)
            """, r=>new HistoricalMappingReceipt(r.GetGuid(0),r.GetString(1),r.GetInt32(2)),
            ("actor",s.Actor),("session",work.Scope.SessionId),("op",request.OperationId),
            ("approval",request.OriginalApprovalId),("version",request.OriginalContextVersion),
            ("approval_digest",request.OriginalApprovalDigest),("intent_digest",request.PendingIntentDigest),
            ("intent_preimage",request.PendingIntentPreimage),("approval_preimage",request.OriginalApprovalPreimage));
        var proof = await ReadHistoricalMapping(work,s,request.OperationId);
        var a = proof.Attestation;
        ExactHistorical(result.MappingEvidenceId == a.MappingEvidence && result.MappingDigest == proof.Digest &&
            result.CanonicalVersion == proof.CanonicalVersion && a.OriginalActor == s.Actor &&
            a.InitiatingSession == work.Scope.SessionId && a.OriginalApproval == request.OriginalApprovalId &&
            a.V0 == request.OriginalContextVersion && a.OriginalApprovalDigest == request.OriginalApprovalDigest &&
            a.PendingIntentDigest == request.PendingIntentDigest &&
            proof.PendingPreimage == request.PendingIntentPreimage && proof.ApprovalPreimage == request.OriginalApprovalPreimage,
            "Capture receipt does not match exact original evidence");
        return result;
    }

    public async Task<HistoricalDrawerPlan> PreviewAsync(PlatformWork work,
        HistoricalPreviewRequest request, CancellationToken ct)
    {
        HistoricalScope(work,"drawer-recovery-review","drawer-recovery-approve","drawer-recovery-resolve");
        ArgumentNullException.ThrowIfNull(request);
        Required(request.OperationId); Required(request.ReviewId); Required(request.ResolutionId);
        Required(request.IntendedExecutor); HistoricalVersion(request.ExpectedShiftVersion,2);
        var s = new Sql(work,ct);
        var plan = await s.One("""
            SELECT mapping_evidence_id,mapping_digest,original_approval_id,original_approval_digest,
              pending_intent_digest,shift_id,drawer_id,terminal_id,original_actor_id,custody_epoch,
              original_business_date,kind,reason,amount_centavos,direction,review_digest,
              period_id,period_version,debit_account_id,credit_account_id,drawer_control_id,plan_digest
            FROM public.historical_preview(@branch,@actor,@session,@action,@op,@review,@resolution,@executor,@version)
            """, r=>new HistoricalDrawerPlan(new HistoricalPlanFields(
                s.Branch,request.ResolutionId,request.OperationId,r.GetGuid(2),r.GetString(3),r.GetString(4),
                r.GetGuid(5),r.GetGuid(6),r.GetGuid(7),r.GetGuid(8),r.GetInt64(9),
                request.ExpectedShiftVersion,request.ReviewId,r.GetString(15),r.GetGuid(0),r.GetString(1),
                r.GetFieldValue<DateOnly>(10),HistoricalKind(r.GetString(11)),r.GetString(12),r.GetInt64(13),
                HistoricalDirection(r.GetString(14)),r.GetGuid(16),r.GetInt64(17),r.GetGuid(18),
                r.GetGuid(19),r.GetGuid(20),request.IntendedExecutor),r.GetString(21)),
            ("actor",s.Actor),("session",work.Scope.SessionId),("action",work.Scope.Action),
            ("op",request.OperationId),("review",request.ReviewId),("resolution",request.ResolutionId),
            ("executor",request.IntendedExecutor),("version",request.ExpectedShiftVersion));
        var proof = await ReadHistoricalMapping(work,s,request.OperationId);
        ExactHistorical(HistoricalDrawerProofRules.RequirePlanConsistency(plan.Fields,proof.Mapping,proof.Attestation) ==
            plan.PlanDigest, "Persisted historical plan digest mismatch");
        return plan;
    }

    private static HistoricalCommandFields HistoricalCommand(PlatformWork work, HistoricalDrawerValidation request)
    {
        ArgumentNullException.ThrowIfNull(request);
        HistoricalVersion(request.ExpectedShiftVersion,2);
        return new(work.Scope.BranchId,request.ResolutionId,request.OperationId,request.ReviewId,
            request.ApprovalId,work.Scope.ActorId,request.PlanDigest);
    }

    public async Task ValidateAsync(PlatformWork work, HistoricalDrawerValidation request, CancellationToken ct)
    {
        HistoricalScope(work,"drawer-recovery-resolve");
        var command = HistoricalCommand(work,request);
        ExactHistorical(HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command)) ==
            request.CommandDigest,"Historical command digest mismatch");
        var plan = await PreviewAsync(work,new(request.OperationId,request.ReviewId,request.ResolutionId,
            work.Scope.ActorId,request.ExpectedShiftVersion),ct);
        ExactHistorical(HistoricalDrawerProofRules.RequireCommandConsistency(command,plan.Fields,plan.PlanDigest) ==
            request.CommandDigest,"Historical approval command differs from locked plan");
        var s = new Sql(work,ct);
        // Validation never consumes. The database decision time is authoritative;
        // W01 performs the sole conditional consume under the same outer transaction.
        _ = await s.One("""
            SELECT public.historical_validate(@branch,@approval,@op,@review,@resolution,@actor,@session,
                @version,@plan,@command)
            """, r=>r.GetFieldValue<DateTimeOffset>(0),
            ("approval",request.ApprovalId),("op",request.OperationId),("review",request.ReviewId),
            ("resolution",request.ResolutionId),("actor",s.Actor),("session",work.Scope.SessionId),
            ("version",request.ExpectedShiftVersion),("plan",request.PlanDigest),("command",request.CommandDigest));
    }

    async Task<HistoricalPostingReceipt> IErpHistoricalDrawerFinance.PostAsync(PlatformWork work,
        HistoricalDrawerPosting request, CancellationToken ct)
    {
        HistoricalScope(work,"drawer-recovery-resolve");
        ArgumentNullException.ThrowIfNull(request);
        var v = request.Validation;
        var command = HistoricalCommand(work,v);
        ExactHistorical(HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(command)) ==
            v.CommandDigest && request.MovementId == v.OperationId &&
            request.ResultingShiftVersion == checked(v.ExpectedShiftVersion+1), "Historical posting envelope mismatch");
        var s = new Sql(work,ct);
        // The operation is already Applied within this xid, so preview (Pending-only)
        // is not repeated. Recheck original typed evidence; SQL post verifies the
        // exact consumed approval/session/xid, staged movement, period and accounts.
        var proof = await ReadHistoricalMapping(work,s,v.OperationId);
        ExactHistorical(proof.Attestation.OriginalActor != s.Actor &&
            proof.Attestation.OriginalApproval != v.ApprovalId &&
            v.ExpectedShiftVersion >= proof.Attestation.V1,"Historical posting lineage mismatch");
        var result = await s.One("""
            SELECT operation_id,movement_id,journal_id,resulting_shift_version
            FROM public.historical_post(@branch,@approval,@op,@actor,@session,@movement,@resulting,
                @review,@resolution,@version,@plan,@command)
            """, r=>new HistoricalPostingReceipt(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetInt64(3)),
            ("approval",v.ApprovalId),("op",v.OperationId),("actor",s.Actor),("session",work.Scope.SessionId),
            ("movement",request.MovementId),("resulting",request.ResultingShiftVersion),
            ("review",v.ReviewId),("resolution",v.ResolutionId),("version",v.ExpectedShiftVersion),
            ("plan",v.PlanDigest),("command",v.CommandDigest));
        ExactHistorical(result.OperationId == v.OperationId && result.MovementId == request.MovementId &&
            result.JournalId != Guid.Empty && result.ResultingShiftVersion == request.ResultingShiftVersion,
            "Historical posting receipt identity mismatch");
        return result;
    }
}
