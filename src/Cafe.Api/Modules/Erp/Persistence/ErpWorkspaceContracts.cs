using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed record StockRow(Guid LocationId,Guid ItemId,decimal OnHand,decimal Reserved,decimal Allocated,long ValueCentavos,long Version)
{
    public decimal Available=>OnHand-Reserved-Allocated;
}
public sealed record PartyRow(Guid PartyId,string Name,bool Supplier,bool Customer,bool Active);
public sealed record CatalogRow(Guid VariantId,Guid RevisionId,string Description,long UnitCentavos,Guid LocationId,Guid ItemId,decimal UnitsPerItem,bool Enabled);
public sealed record PurchaseRequestRow(Guid RequestId,Guid SupplierId,Guid LocationId,Guid ItemId,decimal Quantity,long CeilingCentavos,string State,long Version,Guid RequestedBy,Guid? ApprovedBy);
public sealed record PurchaseOrderRow(Guid OrderId,Guid RequestId,Guid SupplierId,Guid LocationId,Guid ItemId,decimal OrderedQuantity,long TotalCentavos,decimal ReceivedQuantity,long ReceivedCentavos,long Version);
public sealed record ReceivingReportRow(Guid ReceiptId,Guid OrderId,Guid SupplierId,decimal Quantity,long CostCentavos,Guid MovementId,DateOnly BusinessDate);
public sealed record OpenDocumentRow(Guid DocumentId,Guid PartyId,string Kind,long PrincipalCentavos,long OutstandingCentavos,long Version,Guid JournalId,DateOnly BusinessDate);
public sealed record AllocationRow(Guid AllocationId,Guid DocumentId,Guid PartyId,string Kind,long AmountCentavos,Guid JournalId,DateOnly ActualPaidDate);
public sealed record JournalRow(Guid JournalId,Guid SourceId,Guid SubjectId,string PostingType,DateOnly BusinessDate,Guid? ReversalOf,Guid Actor);
public sealed record JournalDetail(JournalRow Header,IReadOnlyList<JournalLine> Lines);
public sealed record MovementRow(Guid MovementId,Guid LocationId,Guid ItemId,Guid SourceId,Guid SubjectId,string EffectKind,decimal QuantityDelta,decimal ReservedDelta,long ValueDeltaCentavos,long Version,Guid? JournalId,string Reason);
public sealed record CreateStockKey(Guid SourceId,StockKey Key);
public sealed record SaveParty(Guid SourceId,Guid PartyId,string Name,bool Supplier,bool Customer,bool Active,PartyRow? Expected);
public sealed record SaveCatalogVariant(Guid SourceId,Guid VariantId,Guid? ExpectedRevisionId,Guid RevisionId,string Description,long UnitCentavos,StockKey Key,decimal UnitsPerItem,bool Enabled);
public sealed record MenuRow(Guid VariantId,Guid RevisionId,string Description,long UnitCentavos,bool Available);
public sealed record LocationRow(Guid LocationId,string Name,bool Active,long Version);
public sealed record ItemRow(Guid ItemId,string Name,string BaseUnit,bool Active,long Version);
public sealed record SaveLocation(Guid SourceId,Guid LocationId,string Name,bool Active,long? ExpectedVersion);
public sealed record SaveItem(Guid SourceId,Guid ItemId,string Name,string BaseUnit,bool Active,long? ExpectedVersion);
public sealed record RecipeIngredient(Guid ItemId,decimal Quantity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Unit {get;init;}
}
public sealed record PublishRecipe(Guid SourceId,Guid RecipeId,Guid VersionId,string Description,decimal MinimumSaleIncrement,decimal Yield,IReadOnlyList<RecipeIngredient> Ingredients);
public sealed record RecipeRow(Guid RecipeId,Guid VersionId,string Description,decimal MinimumSaleIncrement,decimal Yield,IReadOnlyList<RecipeIngredient> Ingredients,DateTimeOffset CreatedAt);
public sealed record SupplierInvoiceRow(Guid InvoiceId,Guid ReceiptId,Guid SupplierId,string Reference,long PrincipalCentavos,long OutstandingCentavos,long Version,Guid JournalId,DateOnly BusinessDate);
public sealed record AccountRow(Guid AccountId,string Code,string Classification,string? ControlMapping,bool Active);
