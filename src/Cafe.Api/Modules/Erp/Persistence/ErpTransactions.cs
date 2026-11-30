using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record StockKey(Guid LocationId, Guid ItemId);
public sealed record StockDemand(StockKey Key, decimal Quantity, long ExpectedVersion);
public sealed record ReceiveStock(Guid SourceId, StockKey Key, decimal Quantity, long CostCentavos,
    long ExpectedVersion, DateOnly BusinessDate);
public sealed record ReserveStock(Guid SourceId, Guid OrderId, Guid SnapshotId, IReadOnlyList<StockDemand> Demand)
{
    // Server-derived from a validated all-service frozen snapshot, never a client flag.
    public bool NoStockService {get;init;}
}
public sealed record FinishReservation(Guid SourceId, Guid OrderId, DateOnly BusinessDate);
public sealed record ReturnStock(Guid SourceId, Guid OriginalMovementId, decimal ApprovedQuantity, long ExpectedVersion,
    Guid ApprovalId, Guid ApproverId, string Reason, DateOnly BusinessDate);
public enum TenderPosting { Cash = 1, ManualClearing = 2 }
public sealed record PostTender(Guid SourceId, Guid SaleId, TenderPosting Kind, long AmountCentavos, DateOnly BusinessDate);
public sealed record ReverseTender(Guid SourceId, Guid OriginalJournalId, Guid SaleId, long ApprovedAmountCentavos, Guid ApprovalId, Guid ApproverId,
    string Reason, DateOnly BusinessDate);
public sealed record StockEffect(Guid MovementId, StockKey Key, decimal QuantityDelta, decimal ReservedDelta,
    long ValueDeltaCentavos, long Version)
{
    public string PostingDisposition => ValueDeltaCentavos != 0 ? "monetary_posted" :
        QuantityDelta != 0 ? "zero_value_no_journal" : "reservation_nonfinancial";
}
public sealed record ErpResult(IReadOnlyList<StockEffect> Effects, Guid? JournalId, long CostCentavos)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Guid>? RelatedJournalIds {get;init;}
    public string PostingDisposition => JournalId.HasValue || RelatedJournalIds is {Count:>0} ? "monetary_posted" :
        Effects.Count == 0 ? "no_stock_effect" :
        Effects.Any(e => e.QuantityDelta != 0) ? "zero_value_no_journal" : "reservation_nonfinancial";
}

// Internal server-only contract. Source IDs are durable business events, not arbitrary request keys.
// Caller owns authorization of the business transition, approved manager identity, immutable BOM and
// payment evidence. All operations require the SAME PlatformWork transaction. Never catch a failed
// operation inside the callback and commit; let W04 roll back the complete business transaction.
// No public routes or financial policy activation in this checkpoint.
public interface IErpTransactions
{
    Task<ErpResult> ReceiveAsync(PlatformWork work, ReceiveStock command, CancellationToken ct);
    Task<ErpResult> ReserveAsync(PlatformWork work, ReserveStock command, CancellationToken ct);
    Task<ErpResult> ConsumeAsync(PlatformWork work, FinishReservation command, CancellationToken ct);
    Task<ErpResult> ReleaseAsync(PlatformWork work, FinishReservation command, CancellationToken ct);
    Task<ErpResult> ReturnAsync(PlatformWork work, ReturnStock command, CancellationToken ct);
    Task<ErpResult> PostAsync(PlatformWork work, PostTender command, CancellationToken ct);
    Task<ErpResult> ReverseAsync(PlatformWork work, ReverseTender command, CancellationToken ct);
}
