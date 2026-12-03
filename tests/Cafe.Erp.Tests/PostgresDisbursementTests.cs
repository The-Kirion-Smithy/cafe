#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Disbursement_approval_is_not_payment_and_recording_allocates_all_lines_once()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,2,600);
        await f.Request(pr);await f.Approve(new(Id(),pr.RequestId,0));
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,600);await f.Order(po);
        var first=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,1,0,0,Day);await f.ReceivePo(first);
        var second=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,1,1,1,Day);await f.ReceivePo(second);
        var invoice1=new MatchSupplierInvoice(Id(),Id(),first.ReceiptId,f.Supplier,"INV-A",300,Day);await f.Invoice(invoice1);
        var invoice2=new MatchSupplierInvoice(Id(),Id(),second.ReceiptId,f.Supplier,"INV-B",300,Day);await f.Invoice(invoice2);
        var voucher=new RequestDisbursement(Id(),Id(),f.Supplier,f.Cash,"Documented cash","Approved partial supplier payment",new[]{new DisbursementLine(Id(),invoice1.InvoiceId,100,0),new DisbursementLine(Id(),invoice2.InvoiceId,200,0)});
        await f.Tx("erp",(w,t)=>f.Service.RequestDisbursementAsync(w,voucher,t),"settle_document");
        var duplicate=voucher with{SourceId=Id(),VoucherId=Id()};
        await f.Tx("erp",(w,t)=>f.Service.RequestDisbursementAsync(w,duplicate,t),"settle_document");
        var approval=new DecideDisbursement(Id(),voucher.VoucherId,Id(),true,"Checked original invoices");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.DecideDisbursementAsync(w,approval,t),"approve_finance"));
        await f.Tx("erp",(w,t)=>f.Service.DecideDisbursementAsync(w,approval,t),"approve_finance",f.ManagerSession);
        var duplicateApproval=approval with{SourceId=Id(),VoucherId=duplicate.VoucherId,ApprovalId=Id()};
        await f.Tx("erp",(w,t)=>f.Service.DecideDisbursementAsync(w,duplicateApproval,t),"approve_finance",f.ManagerSession);
        Assert.Equal(600m,await f.Scalar<decimal>("SELECT sum(outstanding_centavos) FROM erp_open_document WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_settlement_allocation WHERE branch_id=@b"));
        var state=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.DisbursementsAsync(w,50,0,t),"finance_read"),r=>r.VoucherId==voucher.VoucherId);
        Assert.Equal("Approved",state.State);Assert.Null(state.ActualPaidDate);
        var record=new RecordDisbursement(Id(),voucher.VoucherId,approval.ApprovalId,Day," paid-001 ","Receipt evidence A");
        await f.Tx("erp",(w,t)=>f.Service.RecordDisbursementAsync(w,record,t),"settle_document");
        await f.Tx("erp",(w,t)=>f.Service.RecordDisbursementAsync(w,record,t),"settle_document");
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_settlement_allocation WHERE branch_id=@b"));
        Assert.Equal(300m,await f.Scalar<decimal>("SELECT sum(outstanding_centavos) FROM erp_open_document WHERE branch_id=@b"));
        state=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.DisbursementsAsync(w,50,0,t),"finance_read"),r=>r.VoucherId==voucher.VoucherId);
        Assert.Equal("Recorded",state.State);Assert.Equal("PAID-001",state.PaymentReference);Assert.Equal(Day,state.ActualPaidDate);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordDisbursementAsync(w,record with{SourceId=Id()},t),"settle_document"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordDisbursementAsync(w,record with{SourceId=Id(),VoucherId=duplicate.VoucherId,ApprovalId=duplicateApproval.ApprovalId,PaymentReference="SECOND-PAYMENT"},t),"settle_document"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_disbursement_record WHERE branch_id=@b"));
        var stale=voucher with{SourceId=Id(),VoucherId=Id(),Lines=new[]{new DisbursementLine(Id(),invoice1.InvoiceId,50,1),new DisbursementLine(Id(),invoice2.InvoiceId,50,1)}};
        await f.Tx("erp",(w,t)=>f.Service.RequestDisbursementAsync(w,stale,t),"settle_document");
        var staleApproval=approval with{SourceId=Id(),VoucherId=stale.VoucherId,ApprovalId=Id()};
        await f.Tx("erp",(w,t)=>f.Service.DecideDisbursementAsync(w,staleApproval,t),"approve_finance",f.ManagerSession);
        var last=stale.Lines.OrderBy(x=>x.DocumentId).Last();
        await f.Allocate(new(Id(),Id(),last.DocumentId,f.Supplier,SettlementKind.PayablePayment,20,1,Day));
        var journals=await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.RecordDisbursementAsync(w,record with{SourceId=Id(),VoucherId=stale.VoucherId,ApprovalId=staleApproval.ApprovalId,PaymentReference="STALE"},t),"settle_document"));
        Assert.Equal(journals,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM erp_settlement_allocation WHERE branch_id=@b"));
        Assert.Equal(280m,await f.Scalar<decimal>("SELECT sum(outstanding_centavos) FROM erp_open_document WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id=@b GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x"));
    }
}
#endif
