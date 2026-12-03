using System;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// One line per requisition/PO and one invoice per accepted RR in this bounded slice.
// No direct buying, credit issuance, variance, returns, or public routes yet.
public sealed record PurchaseRequest(Guid SourceId, Guid RequestId, Guid SupplierId, StockKey Key,
    decimal Quantity, long ApprovedCeilingCentavos)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Unit {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PurchasingUnitRevisionId {get;init;}
}
public sealed record ApprovePurchaseRequest(Guid SourceId, Guid RequestId, long ExpectedVersion);
public sealed record CreatePurchaseOrder(Guid SourceId, Guid OrderId, Guid RequestId, long ExpectedRequestVersion, long AgreedTotalCentavos);
public sealed record ReceivePurchaseOrder(Guid SourceId, Guid ReceiptId, Guid OrderId, decimal Quantity,
    long ExpectedOrderVersion, long ExpectedStockVersion, DateOnly BusinessDate)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Unit {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PurchasingUnitRevisionId {get;init;}
}
public sealed record MatchSupplierInvoice(Guid SourceId, Guid InvoiceId, Guid ReceiptId, Guid SupplierId,
    string SupplierReference, long AmountCentavos, DateOnly BusinessDate);
public enum SettlementKind { PayablePayment = 1, ReceivableCollection = 2 }
public sealed record AllocateSettlement(Guid SourceId, Guid AllocationId, Guid DocumentId, Guid PartyId,
    SettlementKind Kind, long AmountCentavos, long ExpectedVersion, DateOnly ActualPaidDate);
public interface IErpProcurement
{
    Task<ErpResult> CreateRequestAsync(PlatformWork work, PurchaseRequest command, CancellationToken ct);
    Task<ErpResult> ApproveRequestAsync(PlatformWork work, ApprovePurchaseRequest command, CancellationToken ct);
    Task<ErpResult> CreateOrderAsync(PlatformWork work, CreatePurchaseOrder command, CancellationToken ct);
    Task<ErpResult> ReceiveOrderAsync(PlatformWork work, ReceivePurchaseOrder command, CancellationToken ct);
    Task<ErpResult> MatchInvoiceAsync(PlatformWork work, MatchSupplierInvoice command, CancellationToken ct);
    Task<ErpResult> AllocateAsync(PlatformWork work, AllocateSettlement command, CancellationToken ct);
}
