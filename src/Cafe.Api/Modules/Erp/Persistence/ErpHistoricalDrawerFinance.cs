using System;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// D25: W01/W02/W04 reconciled internal-module contract. No HTTP endpoint.
// Both raw legacy preimages are required; capture derives actor/session from
// PlatformWork and all financial accounts/time/xid from authoritative rows/DB.
public sealed record HistoricalCaptureRequest(Guid OperationId, Guid OriginalApprovalId,
    long OriginalContextVersion, string OriginalApprovalDigest, string PendingIntentDigest,
    string PendingIntentPreimage, string OriginalApprovalPreimage);

public sealed record HistoricalMappingReceipt(Guid MappingEvidenceId, string MappingDigest, int CanonicalVersion);

public sealed record HistoricalPreviewRequest(Guid OperationId, Guid ReviewId, Guid ResolutionId,
    Guid IntendedExecutor, long ExpectedShiftVersion);

public sealed record HistoricalDrawerPlan(HistoricalPlanFields Fields, string PlanDigest);

public sealed record HistoricalDrawerValidation(Guid OperationId, Guid ReviewId, Guid ResolutionId,
    Guid ApprovalId, long ExpectedShiftVersion, string PlanDigest, string CommandDigest);

public sealed record HistoricalDrawerPosting(HistoricalDrawerValidation Validation, Guid MovementId,
    long ResultingShiftVersion);

public sealed record HistoricalPostingReceipt(Guid OperationId, Guid MovementId, Guid JournalId,
    long ResultingShiftVersion);

// Capture in the original Pending transaction before V1; preview and validation
// require current named authority and locked persisted evidence. W01 alone consumes
// dedicated approval, records original-actor custody, advances Applied/R+1, then calls
// Post in the same outer transaction. ERP posts as current executor, with current
// dedicated approver and original accounting date/accounts. No fallback or replay
// through ordinary IErpFinance. No implementation registration before schema gate.
public interface IErpHistoricalDrawerFinance
{
    Task<HistoricalMappingReceipt> CaptureMappingAsync(PlatformWork work, HistoricalCaptureRequest request, CancellationToken ct);
    Task<HistoricalDrawerPlan> PreviewAsync(PlatformWork work, HistoricalPreviewRequest request, CancellationToken ct);
    Task ValidateAsync(PlatformWork work, HistoricalDrawerValidation request, CancellationToken ct);
    Task<HistoricalPostingReceipt> PostAsync(PlatformWork work, HistoricalDrawerPosting request, CancellationToken ct);
}
