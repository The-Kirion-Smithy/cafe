#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using Cafe.Api.Modules.Sales;
using Xunit;
namespace Cafe.Sales.Tests;
public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Booking_deposits_post_liability_apply_to_converted_sale_once_and_refund_independently_on_cancel()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g1,@c,@b,'sales','booking-reserve'),(@g2,@c,@b,'erp','settle_document'),(@g3,@c,@b,'sales','booking-revise'),(@g4,@c,@b,'sales','booking-cancel'),(@g5,@c,@b,'sales','booking.read'),(@g6,@m,@b,'erp','approve_finance'),(@g7,@m,@b,'sales','booking-resource-save'),(@g8,@m,@b,'erp','settle_document'),(@g9,@c,@b,'sales','menu.read') ON CONFLICT DO NOTHING""",
            ("g1",Id()),("g2",Id()),("g3",Id()),("g4",Id()),("g5",Id()),("g6",Id()),("g7",Id()),("g8",Id()),("g9",Id()),("c",f.Cashier),("m",f.Manager));
        var cashAcc=await f.Scalar<Guid>("SELECT debit_account_id FROM erp_posting_map WHERE branch_id=@b AND posting_type='tender_cash'");
        var tenderCtrl=await f.Scalar<Guid>("SELECT credit_account_id FROM erp_posting_map WHERE branch_id=@b AND posting_type='tender_cash'");
        var depLiability=Id();var revenueAcc=Id();
        await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@liab,'2150-BOOKING-DEP',true,'liability'),(@b,@rev,'4000-BAD-REV',true,'income')",("liab",depLiability),("rev",revenueAcc));
        // Misconfigured revenue mapping must be refused (no premature revenue recognition).
        await f.Sql("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,'booking_deposit_receive',@cash,@rev,true)",("cash",cashAcc),("rev",revenueAcc));
        var resId=Id();
        await f.Call("booking-resource-save",(s,a)=>s.SaveBookingResourceAsync(a,new(Id(),"cp17-res"),new(resId,null,"Coffee Cart 1","CoffeeCart",50,true)),f.Manager);
        var b1=Id();var b2=Id();var starts=DateTimeOffset.UtcNow.AddDays(2);var ends=starts.AddHours(3);
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,new(Id(),"cp17-b1"),new(b1,resId,0,"CoffeeCart","Event Host 1","0917",starts,ends,20,"Makati","Wedding")));
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,new(Id(),"cp17-b2"),new(b2,resId,0,"CoffeeCart","Event Host 2","0918",starts.AddDays(1),ends.AddDays(1),20,"BGC","Launch")));
        var day=await f.Scalar<DateOnly>("SELECT business_date FROM sales_shift WHERE branch_id=@b AND shift_id=@s",("s",f.ShiftId));
        var badDep=Id();var badSrc=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-reserve",(s,a)=>s.RecordBookingDepositAsync(a,new(badSrc,"cp17-bad"),new(badSrc,badDep,b1,5000,"BANK","REF-BAD",day))));
        // Configure proper liability mappings.
        await f.Sql("""
            UPDATE erp_posting_map SET credit_account_id=@liab WHERE branch_id=@b AND posting_type='booking_deposit_receive';
            INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES
              (@b,'booking_deposit_apply',@liab,@ctrl,true),
              (@b,'booking_deposit_refund',@liab,@cash,true);
            """,("liab",depLiability),("ctrl",tenderCtrl),("cash",cashAcc));
        // Record deposit 20000 on b1 (exact full price of 2 units @ 10000) -> posts to liability account.
        var dep1=Id();var dep1Src=Id();
        await f.Call("booking-reserve",(s,a)=>s.RecordBookingDepositAsync(a,new(dep1Src,"cp17-d1"),new(dep1Src,dep1,b1,20000,"BANK","DEP-REF-001",day)));
        Assert.Equal(-20000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@liab",("liab",depLiability)));
        // Reserve stock on b1 and convert b1 to unpaid sale.
        var commitId=Id();var commitSrc=Id();
        await f.Call("booking-reserve",(s,a)=>s.CommitBookingStockAsync(a,new(commitSrc,"cp17-c1"),new(commitSrc,b1,1,commitId,f.Variant,f.Revision,2)));
        var convSale=Id();var convSrc=Id();
        await f.Call("confirm-cart",(s,a)=>s.ConvertBookingAsync(a,new(convSrc,"cp17-conv"),new(convSrc,b1,2,commitId,f.At(1),convSale,Id(),Id())));
        // Apply deposit 20000 to converted sale -> extinguishes liability, pays sale in full, emits exactly ONE kitchen ticket!
        var appId=Id();var appSrc=Id();
        await f.Call("confirm-cart",(s,a)=>s.ApplyBookingDepositAsync(a,new(appSrc,"cp17-app"),new(appSrc,appId,dep1,b1,convSale,1)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@liab",("liab",depLiability)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b AND sale_id=@sale",("sale",convSale)));
        // Second application of same deposit refused.
        var app2Src=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ApplyBookingDepositAsync(a,new(app2Src,"cp17-app2"),new(app2Src,Id(),dep1,b1,convSale,2))));

        // Record deposit 5000 on b2; refund before cancellation refused; self-refund refused; cancel b2 then independent manager refund succeeds!
        var dep2=Id();var dep2Src=Id();
        await f.Call("booking-reserve",(s,a)=>s.RecordBookingDepositAsync(a,new(dep2Src,"cp17-d2"),new(dep2Src,dep2,b2,5000,"GCASH","DEP-REF-002",day)));
        var refPre=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Exec("erp","approve_finance",(s,a)=>s.RefundBookingDepositAsync(a,new(refPre,"cp17-rpre"),new(refPre,Id(),dep2,b2,day,"REFUND-001","Early")),f.Manager));
        await f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,new(Id(),"cp17-can"),new(b2,1,"Client cancelled")));
        // Self-refund refused even when requester also holds approve_finance.
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g,@c,@b,'erp','approve_finance') ON CONFLICT DO NOTHING""",("g",Id()),("c",f.Cashier));
        var selfRef=Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Exec("erp","approve_finance",(s,a)=>s.RefundBookingDepositAsync(a,new(selfRef,"cp17-self"),new(selfRef,Id(),dep2,b2,day,"REFUND-SELF","Self")),f.Cashier));
        var refSrc=Id();var refDisp=Id();
        await f.Exec("erp","approve_finance",(s,a)=>s.RefundBookingDepositAsync(a,new(refSrc,"cp17-ref"),new(refSrc,refDisp,dep2,b2,day,"REFUND-002","Cancelled booking refund")),f.Manager);
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@liab",("liab",depLiability)));
        var list=await f.ReadWork("sales","booking.read",(s,w,t)=>s.BookingDepositsAsync(w,50,0,t));
        Assert.Equal(2,list.Count);
        Assert.Single(list,x=>x.DepositId==dep1&&x.State=="AppliedToSale"&&x.AppliedSaleId==convSale);
        Assert.Single(list,x=>x.DepositId==dep2&&x.State=="Refunded"&&x.RefundApprovedBy==f.Manager);
    }
}
#endif
