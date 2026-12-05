using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private sealed record Pr(Guid Supplier, StockKey Key, decimal Quantity, long Ceiling, Guid RequestedBy, string State, long Version);
    private sealed record Po(Guid Supplier, StockKey Key, decimal Quantity, long Total, decimal Received, long ReceivedCost, long Version);
    private sealed record Rr(Guid Supplier, long Cost, Guid Movement, Guid Source);
    private sealed record OpenDocument(Guid Party, string Kind, long Outstanding, long Version, long Principal, Guid Journal, Guid Source);
    private static ErpResult Document(Guid? journal=null)=>new(Empty,journal,0);
    private static Task<Pr> LoadPr(Sql s,Guid id)=>s.One(
        "SELECT supplier_id,location_id,item_id,quantity,ceiling_centavos,requested_by,state,version FROM erp_purchase_request WHERE branch_id=@branch AND request_id=@id FOR UPDATE",
        r=>new Pr(r.GetGuid(0),new(r.GetGuid(1),r.GetGuid(2)),r.GetDecimal(3),r.GetInt64(4),r.GetGuid(5),r.GetString(6),r.GetInt64(7)),("id",id));
    private static Task<Po> LoadPo(Sql s,Guid id)=>s.One(
        "SELECT supplier_id,location_id,item_id,ordered_qty,total_centavos,received_qty,received_centavos,version FROM erp_purchase_order WHERE branch_id=@branch AND order_id=@id FOR UPDATE",
        r=>new Po(r.GetGuid(0),new(r.GetGuid(1),r.GetGuid(2)),r.GetDecimal(3),r.GetInt64(4),r.GetDecimal(5),r.GetInt64(6),r.GetInt64(7)),("id",id));

    private static async Task<Mapping> OriginalPair(Sql s,Guid id,Guid source,Guid subject,string kind,long amount)
    {
        await s.One("SELECT journal_id FROM erp_journal WHERE branch_id=@branch AND journal_id=@id AND source_event_id=@source AND subject_id=@subject AND posting_type=@kind AND reversal_of IS NULL",
            r=>r.GetGuid(0),("id",id),("source",source),("subject",subject),("kind",kind));
        var lines=JournalRules.Validate(await Lines(s,id),true);
        if(lines.Count!=2 || lines.Sum(x=>x.DebitCentavos)!=amount) throw new InvalidOperationException("Original document journal mismatch");
        return new Mapping(lines.Single(x=>x.DebitCentavos>0).AccountId,lines.Single(x=>x.CreditCentavos>0).AccountId);
    }

    public Task<ErpResult> CreateRequestAsync(PlatformWork w,PurchaseRequest c,CancellationToken ct)
    {
        if(w.Scope.Action!="purchase_request") throw new UnauthorizedAccessException("Scoped procurement action required");
        Required(c.RequestId);Required(c.SupplierId);Key(c.Key);
        c=c with {Quantity=Quantity(c.Quantity)};
        if(c.ApprovedCeilingCentavos<=0) throw new ArgumentOutOfRangeException(nameof(c));
        return Execute(w,"proc_request",c.SourceId,c,async s=>{
            await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@id AND supplier AND active FOR SHARE",r=>r.GetGuid(0),("id",c.SupplierId));
            await Load(s,c.Key);
            var quantity=await PurchasingQuantity(s,c.Key.ItemId,c.SupplierId,c.Quantity,c.Unit,c.PurchasingUnitRevisionId,c.SourceId,c.RequestId,"request");
            await s.Changed("INSERT INTO erp_purchase_request(branch_id,request_id,supplier_id,location_id,item_id,quantity,ceiling_centavos,requested_by,state,version,source_id,created_at) VALUES(@branch,@id,@supplier,@location,@item,@q,@cost,@actor,'requested',0,@source,now())",
                ("id",c.RequestId),("supplier",c.SupplierId),("location",c.Key.LocationId),("item",c.Key.ItemId),("q",quantity),("cost",c.ApprovedCeilingCentavos),("actor",s.Actor),("source",c.SourceId));
            return Document();
        },ct);
    }

    public Task<ErpResult> ApproveRequestAsync(PlatformWork w,ApprovePurchaseRequest c,CancellationToken ct)=>ApproveRequestCore(w,c,false,ct);
    private Task<ErpResult> ApproveRequestCore(PlatformWork w,ApprovePurchaseRequest c,bool inBatch,CancellationToken ct)
    {
        Required(c.RequestId);Version(c.ExpectedVersion);
        if(w.Scope.Action!="approve_purchase") throw new UnauthorizedAccessException("Purchase approval grant required");
        return Execute(w,"proc_approve",c.SourceId,c,async s=>{
            await RequireUngrouped(s,c.RequestId,inBatch);
            var pr=await LoadPr(s,c.RequestId);
            if(pr.RequestedBy==s.Actor) throw new UnauthorizedAccessException("Independent purchase approval required");
            if(pr.State!="requested" || pr.Version!=c.ExpectedVersion) throw new InvalidOperationException("PR state or version conflict");
            await s.Changed("UPDATE erp_purchase_request SET state='approved',approved_by=@actor,approval_source=@source,approved_at=now(),version=version+1 WHERE branch_id=@branch AND request_id=@id AND version=@version",
                ("actor",s.Actor),("source",c.SourceId),("id",c.RequestId),("version",c.ExpectedVersion));
            return Document();
        },ct);
    }

    public Task<ErpResult> CreateOrderAsync(PlatformWork w,CreatePurchaseOrder c,CancellationToken ct)=>CreateOrderCore(w,c,false,ct);
    private Task<ErpResult> CreateOrderCore(PlatformWork w,CreatePurchaseOrder c,bool inBatch,CancellationToken ct)
    {
        if(w.Scope.Action!="purchase_order") throw new UnauthorizedAccessException("Scoped procurement action required");
        Required(c.OrderId);Required(c.RequestId);Version(c.ExpectedRequestVersion);
        if(c.AgreedTotalCentavos<=0) throw new ArgumentOutOfRangeException(nameof(c));
        return Execute(w,"proc_order",c.SourceId,c,async s=>{
            await RequireUngrouped(s,c.RequestId,inBatch);
            var pr=await LoadPr(s,c.RequestId);
            if(pr.State!="approved" || pr.Version!=c.ExpectedRequestVersion || c.AgreedTotalCentavos>pr.Ceiling)
                throw new InvalidOperationException("Approved PR/ceiling required");
            await s.Changed("INSERT INTO erp_purchase_order(branch_id,order_id,request_id,supplier_id,location_id,item_id,ordered_qty,total_centavos,received_qty,received_centavos,version,source_id,actor,created_at) VALUES(@branch,@id,@pr,@supplier,@location,@item,@q,@cost,0,0,0,@source,@actor,now())",
                ("id",c.OrderId),("pr",c.RequestId),("supplier",pr.Supplier),("location",pr.Key.LocationId),("item",pr.Key.ItemId),("q",pr.Quantity),("cost",c.AgreedTotalCentavos),("source",c.SourceId),("actor",s.Actor));
            await s.Changed("UPDATE erp_purchase_request SET state='ordered',version=version+1 WHERE branch_id=@branch AND request_id=@id AND version=@version",("id",c.RequestId),("version",c.ExpectedRequestVersion));
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            await s.Run("INSERT INTO erp_purchasing_unit_use(branch_id,source_id,document_id,kind,item_id,revision_id,entered_quantity,base_quantity) SELECT branch_id,@source,@order,'order',item_id,revision_id,entered_quantity,base_quantity FROM erp_purchasing_unit_use WHERE branch_id=@branch AND document_id=@request AND kind='request'",("source",c.SourceId),("order",c.OrderId),("request",c.RequestId));
#endif
            return Document();
        },ct);
    }

    public Task<ErpResult> ReceiveOrderAsync(PlatformWork w,ReceivePurchaseOrder c,CancellationToken ct)=>ReceiveOrderCore(w,c,false,ct);
    private Task<ErpResult> ReceiveOrderCore(PlatformWork w,ReceivePurchaseOrder c,bool inBatch,CancellationToken ct)
    {
        if(w.Scope.Action!="purchase_receive") throw new UnauthorizedAccessException("Scoped procurement action required");
        Required(c.OrderId);Required(c.ReceiptId);Version(c.ExpectedOrderVersion);Version(c.ExpectedStockVersion);
        c=c with {Quantity=Quantity(c.Quantity)};
        return Execute(w,"proc_receipt",c.SourceId,c,async s=>{
            await RequireUngrouped(s,c.OrderId,inBatch);
            var po=await LoadPo(s,c.OrderId);
            if(po.Version!=c.ExpectedOrderVersion) throw new InvalidOperationException("PO version conflict");
            var quantity=await PurchasingQuantity(s,po.Key.ItemId,po.Supplier,c.Quantity,c.Unit,c.PurchasingUnitRevisionId,c.SourceId,c.ReceiptId,"receipt",c.OrderId);
            var remaining=ProcurementRules.RemainingAfterReceipt(po.Quantity,po.Received,quantity);
            var cumulative=po.Quantity-remaining;
            // Cumulative exact rounding against original PO value; final RR takes residual.
            var cumulativeCost=StockRules.ConsumeReserved(new(po.Quantity,cumulative,po.Total),cumulative).CostCentavos;
            var priorNominalCost=po.Received==0m?0L:StockRules.CurrentCost(new(po.Quantity,0m,po.Total),po.Received);
            var cost=checked(cumulativeCost-priorNominalCost);
            if(cost<0) throw new InvalidOperationException("Receipt cost budget conflict");
            var b=await Load(s,po.Key);Expect(b,c.ExpectedStockVersion);
            var next=StockRules.Receive(b.Stock,quantity,cost);
            var j=await Automatic(s,c.SourceId,c.ReceiptId,"inventory_receipt",c.BusinessDate,cost);
            var effect=await Move(s,po.Key,b,next,c.SourceId,"receive",c.ReceiptId,null,j);
            await s.Changed("INSERT INTO erp_receiving_report(branch_id,receipt_id,order_id,supplier_id,quantity,cost_centavos,movement_id,source_id,actor,business_date,created_at) VALUES(@branch,@id,@po,@supplier,@q,@cost,@movement,@source,@actor,@day,now())",
                ("id",c.ReceiptId),("po",c.OrderId),("supplier",po.Supplier),("q",quantity),("cost",cost),("movement",effect.MovementId),("source",c.SourceId),("actor",s.Actor),("day",c.BusinessDate));
            await s.Changed("UPDATE erp_purchase_order SET received_qty=@qty,received_centavos=@cost,version=version+1 WHERE branch_id=@branch AND order_id=@id AND version=@version",
                ("qty",cumulative),("cost",checked(po.ReceivedCost+cost)),("id",c.OrderId),("version",c.ExpectedOrderVersion));
            return new(new[]{effect},j,cost);
        },ct);
    }

    public Task<ErpResult> MatchInvoiceAsync(PlatformWork w,MatchSupplierInvoice c,CancellationToken ct)
    {
        if(w.Scope.Action!="ap_invoice") throw new UnauthorizedAccessException("Scoped procurement action required");
        Required(c.InvoiceId);Required(c.ReceiptId);Required(c.SupplierId);
        var reference=c.SupplierReference.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(reference.Length is 0 or >128 || c.AmountCentavos<=0) throw new ArgumentException("Positive invoice and normalized reference required");
        c=c with {SupplierReference=reference};
        return Execute(w,"proc_invoice",c.SourceId,c,async s=>{
            var rr=await s.One("SELECT supplier_id,cost_centavos,movement_id,source_id FROM erp_receiving_report WHERE branch_id=@branch AND receipt_id=@id",
                r=>new Rr(r.GetGuid(0),r.GetInt64(1),r.GetGuid(2),r.GetGuid(3)),("id",c.ReceiptId));
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_supplier_return WHERE branch_id=@branch AND receipt_id=@receipt) OR EXISTS(SELECT 1 FROM erp_supplier_invoice WHERE branch_id=@branch AND receipt_id=@receipt)",r=>r.GetBoolean(0),("receipt",c.ReceiptId)))throw new InvalidOperationException("Receipt already invoiced or returned");
#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_three_way_match WHERE branch_id=@branch AND receipt_id=@receipt)",r=>r.GetBoolean(0),("receipt",c.ReceiptId)))throw new InvalidOperationException("Receipt already matched");
#endif
            if(rr.Supplier!=c.SupplierId || rr.Cost!=c.AmountCentavos) throw new InvalidOperationException("Invoice must exactly match accepted receipt");
            // Receipt already posted inventory. Invoice reclassifies receipt accrual to AP only.
            var receiptJournal=await s.One("SELECT journal_id FROM erp_stock_movement WHERE branch_id=@branch AND movement_id=@movement AND subject_id=@receipt AND event_source=@source AND effect_kind='receive' AND value_delta_centavos=@amount AND journal_id IS NOT NULL",
                r=>r.GetGuid(0),("movement",rr.Movement),("receipt",c.ReceiptId),("source",rr.Source),("amount",rr.Cost));
            var original=await OriginalPair(s,receiptJournal,rr.Source,c.ReceiptId,"inventory_receipt",rr.Cost);
            var map=await Mapped(s,"ap_invoice");
            if(map.Debit!=original.Credit) throw new InvalidOperationException("Invoice does not clear original receipt control account");
            var j=await Journal(s,c.SourceId,c.InvoiceId,"ap_invoice",c.BusinessDate,Pair(map,c.AmountCentavos));
            await s.Changed("INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES(@branch,@id,@party,'AP',@amount,@amount,0,@source,@journal,@day,now())",
                ("id",c.InvoiceId),("party",c.SupplierId),("amount",c.AmountCentavos),("source",c.SourceId),("journal",j),("day",c.BusinessDate));
            await s.Changed("INSERT INTO erp_supplier_invoice(branch_id,invoice_id,receipt_id,supplier_id,normalized_reference) VALUES(@branch,@id,@rr,@supplier,@reference)",
                ("id",c.InvoiceId),("rr",c.ReceiptId),("supplier",c.SupplierId),("reference",reference));
            return Document(j);
        },ct);
    }

    public Task<ErpResult> AllocateAsync(PlatformWork w,AllocateSettlement c,CancellationToken ct)
    {
        if(w.Scope.Action!="settle_document") throw new UnauthorizedAccessException("Scoped procurement action required");
        Required(c.AllocationId);Required(c.DocumentId);Required(c.PartyId);Version(c.ExpectedVersion);
        if(c.AmountCentavos<=0) throw new ArgumentOutOfRangeException(nameof(c));
        string kind=c.Kind switch {SettlementKind.PayablePayment=>"AP",SettlementKind.ReceivableCollection=>"AR",_=>throw new ArgumentOutOfRangeException(nameof(c))};
        return Execute(w,"proc_allocate",c.SourceId,c,async s=>{
            var d=await s.One("SELECT party_id,kind,outstanding_centavos,version,principal_centavos,journal_id,source_id FROM erp_open_document WHERE branch_id=@branch AND document_id=@id FOR UPDATE",
                r=>new OpenDocument(r.GetGuid(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetGuid(5),r.GetGuid(6)),("id",c.DocumentId));
            if(d.Kind!=kind || d.Version!=c.ExpectedVersion) throw new InvalidOperationException("Settlement kind or version conflict");
            var remaining=ProcurementRules.OutstandingAfterAllocation(s.Branch,s.Branch,d.Party,c.PartyId,d.Outstanding,c.AmountCentavos);
            var original=await OriginalPair(s,d.Journal,d.Source,c.DocumentId,kind=="AP"?"ap_invoice":"ar_invoice",d.Principal);
            var posting=kind=="AP"?"ap_payment":"ar_collection";
            var map=await Mapped(s,posting);
            if(kind=="AP"?map.Debit!=original.Credit:map.Credit!=original.Debit)
                throw new InvalidOperationException("Settlement does not clear original document control account");
            var j=await Journal(s,c.SourceId,c.AllocationId,posting,c.ActualPaidDate,Pair(map,c.AmountCentavos));
            await s.Changed("INSERT INTO erp_settlement_allocation(branch_id,allocation_id,document_id,party_id,kind,amount_centavos,source_id,journal_id,actor,actual_paid_date,recorded_at) VALUES(@branch,@id,@doc,@party,@kind,@amount,@source,@journal,@actor,@day,now())",
                ("id",c.AllocationId),("doc",c.DocumentId),("party",c.PartyId),("kind",kind),("amount",c.AmountCentavos),("source",c.SourceId),("journal",j),("actor",s.Actor),("day",c.ActualPaidDate));
            await s.Changed("UPDATE erp_open_document SET outstanding_centavos=@remaining,version=version+1 WHERE branch_id=@branch AND document_id=@id AND version=@version",
                ("remaining",remaining),("id",c.DocumentId),("version",c.ExpectedVersion));
            return Document(j);
        },ct);
    }
}
