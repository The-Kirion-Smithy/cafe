using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// Internal Sales integration: source equals the immutable physical operation identity.
public sealed record PostDrawerFinance(Guid SourceId,Guid OperationId);

// Non-fiscal credit document, not a cash tender or a paid Sales order.
// Policy version and reference must identify an explicitly approved branch credit policy.
public sealed record OriginateReceivable(Guid SourceId,Guid DocumentId,Guid CustomerId,string Reference,long AmountCentavos,
    long ExpectedPolicyVersion,Guid ApprovalId,string Reason,DateOnly BusinessDate);
public sealed record RequestReceivable(Guid SourceId,OriginateReceivable Command);
public sealed record CreditRequestRow(Guid RequestedBy,OriginateReceivable Command,string State,DateTimeOffset CreatedAt,DateTimeOffset? ExpiresAt);
public sealed record CreditPolicyRow(bool Enabled,long MaxCustomerOutstandingCentavos,long Version,string PolicyReference);
public sealed record PublishCreditPolicy(Guid SourceId,long? ExpectedVersion,bool Enabled,long MaxCustomerOutstandingCentavos,string PolicyReference);
public sealed record CreditInvoiceRow(Guid DocumentId,Guid CustomerId,string Reference,long PrincipalCentavos,long OutstandingCentavos,Guid JournalId,long PolicyVersion,DateOnly BusinessDate);
public sealed record ApproveReceivable(Guid SourceId,Guid RequesterId,OriginateReceivable Command);

// Each line completely reverses one original confirmed tender and its historical journal.
// Evidence IDs are durable per-effect identities, not substitute manager approvals.
public sealed record TenderReversalLine(Guid TenderId,Guid OriginalJournalId,long AmountCentavos,Guid EvidenceId,
    Guid? CashExchangeId,string? ExternalReference);
public sealed record ReverseMixedTenders(Guid SourceId,Guid SaleId,long ExpectedSaleVersion,Guid ApprovalId,IReadOnlyList<TenderReversalLine> Lines,
    string Reason,DateOnly BusinessDate);
public sealed record ApproveMixedReversal(Guid SourceId,Guid RequesterId,ReverseMixedTenders Command);
public sealed record MixedReversalResult(IReadOnlyList<Guid> JournalIds,long CashCentavos,long ClearingCentavos);

// Explicitly internal unless W04 maps a qualified branch-scoped named workflow.
// The caller must commit all business/custody, ERP and outbox effects together.
public interface IErpFinance
{
    Task<ErpResult> PostDrawerFinanceAsync(PlatformWork work,PostDrawerFinance command,CancellationToken ct);
    Task<ErpResult> RequestReceivableAsync(PlatformWork work,RequestReceivable command,CancellationToken ct);
    Task<ErpResult> ApproveReceivableAsync(PlatformWork work,ApproveReceivable command,CancellationToken ct);
    Task<ErpResult> OriginateReceivableAsync(PlatformWork work,OriginateReceivable command,CancellationToken ct);
    Task<ErpResult> ApproveMixedReversalAsync(PlatformWork work,ApproveMixedReversal command,CancellationToken ct);
    Task<MixedReversalResult> ReverseMixedAsync(PlatformWork work,ReverseMixedTenders command,CancellationToken ct);
}
