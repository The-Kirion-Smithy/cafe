#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    private static async Task<StockKey> NamedStock(Fixture f,bool existing=false)
    {
        var key=existing?f.Key:new StockKey(Id(),Id());
        await f.Run("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Stock room',true,0); INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Ingredient','g',true,0)",("l",key.LocationId),("i",key.ItemId));
        if(!existing)await f.Run("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)",("l",key.LocationId),("i",key.ItemId));
        return key;
    }
    private static StockOperation StockCmd(string kind,StockKey key,long version,decimal qty)
        =>new(Id(),Id(),Id(),kind,key,version,qty,null,null,null,Day,"Approved stock observation");
    private static Task<ErpResult> StockRequest(Fixture f,StockOperation c)
        =>f.Tx("erp",(w,t)=>f.Service.RequestStockOperationAsync(w,new(Id(),c),t),"stock_manage");
    private static Task<ErpResult> StockApproval(Fixture f,StockOperation c,bool self=false)
        =>f.Tx("erp",(w,t)=>f.Service.ApproveStockOperationAsync(w,new(Id(),f.Actor,c),t),"approve_finance",self?f.Session:f.ManagerSession);
    private static Task<ErpResult> StockPost(Fixture f,StockOperation c)
        =>f.Tx("erp",(w,t)=>f.Service.PostStockOperationAsync(w,c,t),"stock_manage");
    private static async Task StockApprove(Fixture f,StockOperation c)
    {await StockRequest(f,c);await StockApproval(f,c);}
    private static async Task MapStockLoss(Fixture f)
    {
        await MapFinance(f,"stock_count_loss",f.Cogs,f.Inventory);
        await MapFinance(f,"stock_waste",f.Cogs,f.Inventory);
    }

    [Fact]
    public async Task Count_waste_and_transfer_preserve_reserved_floor_and_exact_value()
    {
        await using var f=await Fixture.Create();
        await NamedStock(f,true);await MapStockLoss(f);
        await f.Receive(new(Id(),f.Key,10,1001,0,Day));
        var order=Id();await f.Reserve(new(Id(),order,Id(),new[]{new StockDemand(f.Key,2,1)}));
        var count=StockCmd("count",f.Key,2,8);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockRequest(f,count with{Quantity=1}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockRequest(f,count with{Quantity=11}));
        await StockRequest(f,count);
        Assert.Equal(f.Actor,await f.Scalar<Guid>("SELECT requester_id FROM erp_stock_command WHERE branch_id=@b AND request_id=@id",("id",count.RequestId)));
        var pending=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.StockOperationsAsync(w,50,0,true,t),"approve_finance",f.ManagerSession));
        Assert.Equal("pending",pending.State);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>StockApproval(f,count,true));
        await StockApproval(f,count);
        var counted=await StockPost(f,count);
        Assert.Equal(200L,counted.CostCentavos);
        Assert.Equal(f.Actor,await f.Scalar<Guid>("SELECT actor FROM erp_journal WHERE branch_id=@b AND journal_id=@id",("id",counted.JournalId!.Value)));
        Assert.Equal(f.Manager,await f.Scalar<Guid>("SELECT approved_by FROM erp_journal WHERE branch_id=@b AND journal_id=@id",("id",counted.JournalId!.Value)));
        Assert.Equal(counted.JournalId,(await StockPost(f,count)).JournalId);
        var waste=StockCmd("waste",f.Key,3,1);
        await StockApprove(f,waste);
        Assert.Equal(100L,(await StockPost(f,waste)).CostCentavos);
        var destination=Id();
        await f.Run("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Destination',true,0); INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)",("l",destination),("i",f.Key.ItemId));
        var transfer=StockCmd("transfer",f.Key,4,3) with{DestinationLocationId=destination,ExpectedDestinationVersion=0};
        await StockApprove(f,transfer);
        var moved=await StockPost(f,transfer);
        Assert.Equal(300L,moved.CostCentavos);
        Assert.Equal(2,moved.Effects.Count);
        Assert.Equal(0m,moved.Effects.Sum(x=>x.QuantityDelta));
        Assert.Equal(0L,moved.Effects.Sum(x=>x.ValueDeltaCentavos));
        Assert.Equal(701m,await f.Scalar<decimal>("SELECT sum(value_centavos) FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND location_id=@l",("l",f.Key.LocationId)));
        Assert.Equal(701m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a",("a",f.Inventory)));
        Assert.Equal(300m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a",("a",f.Cogs)));
    }

    [Fact]
    public async Task Stock_operation_stale_version_and_locked_period_leave_no_posting_or_consumed_approval()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);await MapStockLoss(f);
        await f.Receive(new(Id(),f.Key,10,0,0,Day));
        var stale=StockCmd("waste",f.Key,1,2);await StockApprove(f,stale);
        await f.Receive(new(Id(),f.Key,1,0,1,Day));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockPost(f,stale));
        var count=StockCmd("count",f.Key,2,11);await StockApprove(f,count);
        Assert.Empty((await StockPost(f,count)).Effects);
        var zero=StockCmd("waste",f.Key,2,1);await StockApprove(f,zero);
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockPost(f,zero));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_finance_approval WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NOT NULL",("id",zero.ApprovalId)));
        await f.Run("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        var posted=await StockPost(f,zero);
        Assert.Null(posted.JournalId);
        Assert.Equal("zero_value_no_journal",posted.PostingDisposition);
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Multi_line_purchase_batch_all_or_none_approval_partial_receipt_and_exact_residual()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var other=await NamedStock(f);
        var pr1=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,3,101);
        var pr2=new PurchaseRequest(Id(),Id(),f.Supplier,other,2,200);
        var request=new CreatePurchaseBatch(Id(),Id(),f.Supplier,new[]{pr1,pr2});
        await f.Tx("erp",(w,t)=>f.Service.CreatePurchaseBatchAsync(w,request,t),"purchase_request");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Approve(new(Id(),pr1.RequestId,0)));
        var approvals=new ApprovePurchaseBatch(Id(),request.BatchId,new[]{new ApprovePurchaseRequest(Id(),pr1.RequestId,0),new ApprovePurchaseRequest(Id(),pr2.RequestId,0)});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.ApprovePurchaseBatchAsync(w,approvals with{Lines=new[]{approvals.Lines[0]}},t),"approve_purchase",f.ManagerSession));
        await f.Tx("erp",(w,t)=>f.Service.ApprovePurchaseBatchAsync(w,approvals,t),"approve_purchase",f.ManagerSession);
        var po1=new CreatePurchaseOrder(Id(),Id(),pr1.RequestId,1,101);
        var po2=new CreatePurchaseOrder(Id(),Id(),pr2.RequestId,1,200);
        var purchase=new OrderPurchaseBatch(Id(),Id(),request.BatchId,new[]{po1,po2});
        await f.Tx("erp",(w,t)=>f.Service.OrderPurchaseBatchAsync(w,purchase,t),"purchase_order");
        var rr1=new ReceivePurchaseOrder(Id(),Id(),po1.OrderId,1,0,0,Day);
        var rr2=new ReceivePurchaseOrder(Id(),Id(),po2.OrderId,1,0,0,Day);
        var receipt=new ReceivePurchaseBatch(Id(),Id(),purchase.BatchId,new[]{rr1,rr2});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,receipt with{Lines=new[]{rr1,rr2 with{Quantity=3}}},t),"purchase_receive"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b"));
        var received=await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,receipt,t),"purchase_receive");
        Assert.Equal(134L,received.CostCentavos);
        Assert.Equal(2,received.RelatedJournalIds!.Count);
        var replay=await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,receipt with{Lines=receipt.Lines.Reverse().ToArray()},t),"purchase_receive");
        Assert.Equal(received.RelatedJournalIds!.ToArray(),replay.RelatedJournalIds!.ToArray());
        var final=new ReceivePurchaseBatch(Id(),Id(),purchase.BatchId,new[]{new ReceivePurchaseOrder(Id(),Id(),po1.OrderId,2,1,1,Day),new ReceivePurchaseOrder(Id(),Id(),po2.OrderId,1,1,1,Day)});
        Assert.Equal(167L,(await f.Tx("erp",(w,t)=>f.Service.ReceivePurchaseBatchAsync(w,final,t),"purchase_receive")).CostCentavos);
        Assert.Equal(301m,await f.Scalar<decimal>("SELECT sum(value_centavos) FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(4, (await f.Tx("erp",(w,t)=>f.Service.PurchaseBatchesAsync(w,50,0,t),"procurement_read")).Count);
    }

    [Fact]
    public async Task Supplier_return_preserves_original_receipt_value_and_blocks_later_invoice()
    {
        await using var f=await Fixture.Create();await f.SeedParties();await NamedStock(f,true);
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,2,100);
        await f.Request(pr);await f.Approve(new(Id(),pr.RequestId,0));
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,100);await f.Order(po);
        var rr=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,2,0,0,Day);await f.ReceivePo(rr);
        await f.Receive(new(Id(),f.Key,2,300,1,Day));
        var returned=StockCmd("supplier_return",f.Key,2,2) with{ReceiptId=rr.ReceiptId};
        await StockApprove(f,returned);
        Assert.Equal(100L,(await StockPost(f,returned)).CostCentavos);
        Assert.Equal(300L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_supplier_return WHERE branch_id=@b"));
        Assert.Equal(f.Actor,await f.Scalar<Guid>("SELECT actor FROM erp_supplier_return WHERE branch_id=@b AND return_id=@id",("id",returned.RequestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Invoice(new(Id(),Id(),rr.ReceiptId,f.Supplier,"RETURNED-1",100,Day)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockRequest(f,returned with{SourceId=Id(),RequestId=Id(),ApprovalId=Id(),ExpectedVersion=3}));
        Assert.Equal(300m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@a",("a",f.Inventory)));
        var returnRow=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.SupplierReturnsAsync(w,50,0,t),"procurement_read"));
        Assert.Equal(rr.ReceiptId,returnRow.ReceiptId);Assert.Equal(100L,returnRow.CostCentavos);
    }

    [Fact]
    public async Task Statements_and_trial_balance_reconcile_full_totals_independent_of_pagination()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,2,600);
        await f.Request(pr);await f.Approve(new(Id(),pr.RequestId,0));
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,600);await f.Order(po);
        var rr=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,2,0,0,Day.AddDays(-1));await f.ReceivePo(rr);
        var invoice=new MatchSupplierInvoice(Id(),Id(),rr.ReceiptId,f.Supplier,"STATEMENT-1",600,Day.AddDays(-1));await f.Invoice(invoice);
        await f.Allocate(new(Id(),Id(),invoice.InvoiceId,f.Supplier,SettlementKind.PayablePayment,250,0,Day));
        var ap=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day.AddDays(-1),Day,1,0,t),"finance_read");
        Assert.Equal(600m,ap.ChargesCentavos);Assert.Equal(250m,ap.SettledCentavos);Assert.Equal(350m,ap.ClosingCentavos);
        Assert.Equal(2,ap.EntryCount);Assert.Single(ap.Entries);
        var day=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Supplier,"AP",Day,Day,50,0,t),"finance_read");
        Assert.Equal(600m,day.OpeningCentavos);Assert.Equal(350m,day.ClosingCentavos);
        var ar=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Customer,"AR",Day,Day,50,0,t),"finance_read");
        Assert.Equal(0m,ar.ClosingCentavos);
        var tb=await f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day,t),"journal_read");
        Assert.Equal(600m,tb.OpeningDebit);Assert.Equal(tb.OpeningDebit,tb.OpeningCredit);
        Assert.Equal(250m,tb.MovementDebit);Assert.Equal(tb.MovementDebit,tb.MovementCredit);
        Assert.Equal(600m,tb.ClosingDebit);Assert.Equal(tb.ClosingDebit,tb.ClosingCredit);
        Assert.Equal(350m,Assert.Single(tb.Accounts,x=>x.AccountId==f.Payable).ClosingCredit);
        var reconciliation=await f.Tx("erp",(w,t)=>f.Service.LedgerReconciliationAsync(w,t),"journal_read");
        Assert.Equal(600m,reconciliation.StockValueCentavos);Assert.Equal(600m,reconciliation.StockMovementValueCentavos);
        Assert.Equal(0,reconciliation.StockKeyMismatches);Assert.Equal(600m,reconciliation.CurrentInventoryLedgerCentavos);
        var payable=Assert.Single(reconciliation.Controls,x=>x.Kind=="AP");Assert.Equal(350m,payable.OutstandingCentavos);Assert.Equal(350m,payable.LedgerCentavos);
        Assert.Equal(0,reconciliation.UnlinkedDocumentCount);Assert.Equal(0,reconciliation.UnpostedDrawerMovementCount);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.TrialBalanceAsync(w,Day,Day,t),"stock_read"));
        // Actual AR workflow is tested here against the same historical statement oracle.
        await MapFinance(f,"ar_invoice",f.Receivable,f.TenderControl);
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,1000,1,'Synthetic approved rule',@manager,now())",("manager",f.Manager));
        var credit=new OriginateReceivable(Id(),Id(),f.Customer,"AR-STMT",500,1,Id(),"Documented obligation",Day.AddDays(-1));
        await f.Tx("erp",(w,t)=>f.Service.RequestReceivableAsync(w,new(Id(),credit),t),"ar_originate");
        await f.Tx("erp",(w,t)=>f.Service.ApproveReceivableAsync(w,new(Id(),f.Actor,credit),t),"approve_finance",f.ManagerSession);
        await f.Tx("erp",(w,t)=>f.Service.OriginateReceivableAsync(w,credit,t),"ar_originate");
        await f.Allocate(new(Id(),Id(),credit.DocumentId,f.Customer,SettlementKind.ReceivableCollection,200,0,Day));
        var arDay=await f.Tx("erp",(w,t)=>f.Service.PartyStatementAsync(w,f.Customer,"AR",Day,Day,50,0,t),"finance_read");
        Assert.Equal(500m,arDay.OpeningCentavos);Assert.Equal(200m,arDay.SettledCentavos);Assert.Equal(300m,arDay.ClosingCentavos);
        var arControl=Assert.Single((await f.Tx("erp",(w,t)=>f.Service.LedgerReconciliationAsync(w,t),"journal_read")).Controls,x=>x.Kind=="AR");
        Assert.Equal(300m,arControl.OutstandingCentavos);Assert.Equal(300m,arControl.LedgerCentavos);
    }
}
#endif
