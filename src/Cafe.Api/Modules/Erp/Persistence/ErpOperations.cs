using System;
using System.Collections.Generic;
namespace Cafe.Api.Modules.Erp;

// All stock changes are explicit, independently approved immutable requests.
public sealed record StockOperation(Guid SourceId,Guid RequestId,Guid ApprovalId,string Kind,StockKey Key,
    long ExpectedVersion,decimal Quantity,Guid? DestinationLocationId,long? ExpectedDestinationVersion,Guid? ReceiptId,
    DateOnly BusinessDate,string Reason);
public sealed record RequestStockOperation(Guid SourceId,StockOperation Command);
public sealed record ApproveStockOperation(Guid SourceId,Guid RequesterId,StockOperation Command);
public sealed record StockOperationRow(Guid RequesterId,StockOperation Command,string State,DateTimeOffset CreatedAt,DateTimeOffset? ExpiresAt);

public sealed record CreatePurchaseBatch(Guid SourceId,Guid BatchId,Guid SupplierId,IReadOnlyList<PurchaseRequest> Lines);
public sealed record ApprovePurchaseBatch(Guid SourceId,Guid BatchId,IReadOnlyList<ApprovePurchaseRequest> Lines);
public sealed record OrderPurchaseBatch(Guid SourceId,Guid BatchId,Guid RequestBatchId,IReadOnlyList<CreatePurchaseOrder> Lines);
public sealed record ReceivePurchaseBatch(Guid SourceId,Guid BatchId,Guid OrderBatchId,IReadOnlyList<ReceivePurchaseOrder> Lines);
public sealed record PurchaseBatchRow(Guid BatchId,string Kind,Guid? ParentId,Guid SupplierId,DateTimeOffset CreatedAt,IReadOnlyList<Guid> LineIds);

public sealed record TrialBalanceRow(Guid AccountId,string Code,string Classification,decimal OpeningDebit,decimal OpeningCredit,
    decimal MovementDebit,decimal MovementCredit,decimal ClosingDebit,decimal ClosingCredit);
public sealed record TrialBalanceReport(DateOnly From,DateOnly Through,IReadOnlyList<TrialBalanceRow> Accounts,
    decimal OpeningDebit,decimal OpeningCredit,decimal MovementDebit,decimal MovementCredit,decimal ClosingDebit,decimal ClosingCredit);
public sealed record StatementEntry(Guid DocumentId,Guid SourceId,Guid JournalId,string EntryKind,DateOnly BusinessDate,decimal IncreaseCentavos,decimal DecreaseCentavos)
{
    public DateOnly DocumentBusinessDate {get;init;}
    public DateOnly? ActualPaidDate {get;init;}
    public DateTimeOffset RecordedAt {get;init;}
    public Guid? AllocationId {get;init;}
    public decimal RunningBalanceCentavos {get;init;}
    public bool SettlementBeforeDocument=>ActualPaidDate is DateOnly paid&&paid<DocumentBusinessDate;
}
public sealed record PartyStatement(Guid PartyId,string PartyName,string Kind,DateOnly From,DateOnly Through,
    decimal OpeningCentavos,decimal ChargesCentavos,decimal SettledCentavos,decimal ClosingCentavos,int EntryCount,IReadOnlyList<StatementEntry> Entries);

public sealed record SupplierReturnRow(Guid ReturnId,Guid ReceiptId,Guid SupplierId,decimal Quantity,long CostCentavos,Guid MovementId,Guid? JournalId,DateOnly BusinessDate);
public sealed record ControlReconciliationRow(string Kind,Guid AccountId,string Code,decimal OutstandingCentavos,decimal LedgerCentavos,bool SharedControlAccount)
{
    public decimal DifferenceCentavos=>OutstandingCentavos-LedgerCentavos;
    public string Status=>SharedControlAccount?"shared_control":DifferenceCentavos==0?"matched":"mismatch";
}
public sealed record LedgerReconciliationReport(decimal StockValueCentavos,decimal StockMovementValueCentavos,int StockKeyMismatches,
    Guid? CurrentInventoryAccountId,decimal? CurrentInventoryLedgerCentavos,int HistoricalInventoryAccountCount,
    int UnlinkedDocumentCount,int UnpostedDrawerMovementCount,IReadOnlyList<ControlReconciliationRow> Controls)
{
    public decimal StockMovementDifferenceCentavos=>StockValueCentavos-StockMovementValueCentavos;
    // Do not label current mapping totals as reconciled where historical mappings differ.
    public string InventoryStatus=>StockKeyMismatches!=0||StockMovementDifferenceCentavos!=0?"movement_mismatch":
        CurrentInventoryLedgerCentavos is null?"missing_mapping":
        HistoricalStockJournalMismatchCount!=0?"historical_evidence_incomplete":
        HistoricalInventoryMappingMismatch?"historical_mapping_ambiguous":
        StockValueCentavos==CurrentInventoryLedgerCentavos?"matched":"ledger_mismatch";
    public bool HistoricalInventoryMappingMismatch {get;init;}
    public int ControlMismatchCount {get;init;}
    public int DocumentAllocationMismatchCount {get;init;}
    public int HistoricalStockJournalMismatchCount {get;init;}
    public int AllocationJournalMismatchCount {get;init;}
    public bool HasFinancialReconciliationExceptions=>InventoryStatus!="matched"||UnlinkedDocumentCount!=0||
        UnpostedDrawerMovementCount!=0||ControlMismatchCount!=0||DocumentAllocationMismatchCount!=0||AllocationJournalMismatchCount!=0;
}
