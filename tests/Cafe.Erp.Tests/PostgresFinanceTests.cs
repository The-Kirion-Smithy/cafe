#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    private static async Task MapFinance(Fixture f,string kind,Guid debit,Guid credit)
        =>await f.Run("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,@kind,@d,@c,true)",("kind",kind),("d",debit),("c",credit));

    // Synthetic custody intent is persisted in actual W04 schema. Tests do not claim physical cash
    // or Sales service acceptance; production caller must own custody checks and recovery.
    private static async Task<Guid> DrawerIntent(Fixture f,string kind,long amount,string reason)
    {
        var approval=Id();var operation=Id();
        var version=await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b AND shift_id=@shift",("shift",f.Shift));
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{action="cash-operation",Id=f.Shift,Epoch=1L,Version=version,Cashier=f.Actor,Terminal=f.Terminal,operation,kind,amount,reason},new JsonSerializerOptions(JsonSerializerDefaults.Web))));
        await f.Run("""
            INSERT INTO sales_approval(branch_id,approval_id,shift_id,action,request_digest,requested_by,approved_by,approved_session_id,expires_at,consumed_at)
            VALUES(@b,@approval,@shift,'cash-operation',@digest,@actor,@manager,@session,now()+interval '10 minutes',now());
            INSERT INTO sales_approval_context(branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos) VALUES(@b,@approval,@version,@reason,@op,@kind,@amount);
            INSERT INTO sales_drawer_operation(branch_id,operation_id,shift_id,custody_epoch,actor_id,terminal_id,kind,amount_centavos,reason,state,approval_id,created_at)
            VALUES(@b,@op,@shift,1,@actor,@terminal,@kind,@amount,@reason,'Pending',@approval,now());
            UPDATE sales_shift SET version=version+1 WHERE branch_id=@b AND shift_id=@shift
            """,("approval",approval),("shift",f.Shift),("actor",f.Actor),("manager",f.Manager),("session",f.ManagerSession),("op",operation),("terminal",f.Terminal),("kind",kind),("amount",amount),("reason",reason),("version",version),("digest",digest));
        return operation;
    }
    private static Task<ErpResult> CompleteFinance(Fixture f,Guid operation,bool apply=true)
        =>f.Tx("sales",async(w,t)=>{
            if(apply)
            {
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_cash_movement(branch_id,movement_id,shift_id,source_id,actor_id,movement_type,amount_centavos,direction,reason,occurred_at) SELECT branch_id,operation_id,shift_id,operation_id,actor_id,kind,amount_centavos,CASE WHEN kind='CashIn' THEN 1 ELSE -1 END,reason,now() FROM sales_drawer_operation WHERE branch_id={f.Branch} AND operation_id={operation} AND state='Pending'",t);
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_drawer_operation SET state='Applied',completed_at=now() WHERE branch_id={f.Branch} AND operation_id={operation} AND state='Pending'",t);
            }
            return await f.Service.PostDrawerFinanceAsync(w,new(operation,operation),t);
        },"drawer-operation-complete");

    [Fact]
    public async Task Expense_and_treasury_transfers_reconcile_exact_cash_without_duplicate_posting()
    {
        await using var f=await Fixture.Create();
        // Synthetic approved mappings: treasury and expense counterpart IDs are distinct.
        var vault=Id();var expense=Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@v,'vault',true,'synthetic'),(@b,@e,'expense',true,'synthetic')",("v",vault),("e",expense));
        await MapFinance(f,"drawer_cash_in",f.Cash,vault);
        await MapFinance(f,"drawer_cash_out",vault,f.Cash);
        await MapFinance(f,"drawer_drop",vault,f.Cash);
        await MapFinance(f,"cash_expense",expense,f.Cash);
        var incoming=await DrawerIntent(f,"CashIn",10000,"Treasury replenishment");
        var first=await CompleteFinance(f,incoming);
        Assert.Equal(first.JournalId,(await CompleteFinance(f,incoming,false)).JournalId);
        var drop=await DrawerIntent(f,"Drop",3000,"Vault transfer");
        await CompleteFinance(f,drop);
        var outgoing=await DrawerIntent(f,"CashOut",1000,"Treasury return");
        await CompleteFinance(f,outgoing);
        var paidExpense=await DrawerIntent(f,"Expense",250,"Approved supplies");
        await CompleteFinance(f,paidExpense);
        Assert.Equal(5750m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        Assert.Equal(-6000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",vault)));
        Assert.Equal(250m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",expense)));
        Assert.Equal(5750m,await f.Scalar<decimal>("SELECT sum(amount_centavos*direction) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(4L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Drawer_accounting_missing_or_wrong_mapping_and_locked_period_roll_back_custody_effect()
    {
        await using var f=await Fixture.Create();
        var op=await DrawerIntent(f,"Drop",3000,"Vault transfer");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>CompleteFinance(f,op));
        await MapFinance(f,"drawer_drop",f.Inventory,f.ReceiptControl);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>CompleteFinance(f,op));
        await f.Run("UPDATE erp_posting_map SET credit_account_id=@cash WHERE branch_id=@b AND posting_type='drawer_drop'",("cash",f.Cash));
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>CompleteFinance(f,op));
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@op",("op",op)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
        // Failed accounting is unresolved custody, NOT a claim that physical cash was restored.
        await Assert.ThrowsAsync<InvalidOperationException>(()=>CompleteFinance(f,op,false));
    }

    [Fact]
    public async Task Approved_credit_document_origin_and_collection_respect_policy_reference_and_historical_control()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        await MapFinance(f,"ar_invoice",f.Receivable,f.TenderControl);
        var command=new OriginateReceivable(Id(),Id(),f.Customer,"  credit-01 ",600,1,Id(),"Documented obligation",Day);
        Task<ErpResult> Origin(OriginateReceivable c)=>f.Tx("erp",(w,t)=>f.Service.OriginateReceivableAsync(w,c,t),"ar_originate");
        Task<ErpResult> Approve(OriginateReceivable c,bool self=false)=>f.Tx("erp",(w,t)=>f.Service.ApproveReceivableAsync(w,new(Id(),f.Actor,c),t),"approve_finance",self?f.Session:f.ManagerSession);
        Task<ErpResult> Request(OriginateReceivable c)=>f.Tx("erp",(w,t)=>f.Service.RequestReceivableAsync(w,new(Id(),c),t),"ar_originate");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Request(command));
        await f.Run("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@b,true,1000,1,'Synthetic approved credit rule',@manager,now())",("manager",f.Manager));
        await Request(command);
        var pending=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CreditRequestsAsync(w,50,0,true,t),"approve_finance",f.ManagerSession));
        Assert.Equal("pending",pending.State);
        Assert.Equal("CREDIT-01",pending.Command.Reference);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Origin(command));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Approve(command,true));
        await Approve(command);
        Assert.Equal("approved",Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CreditRequestsAsync(w,50,0,false,t),"ar_originate")).State);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Origin(command with{AmountCentavos=601}));
        await f.Run("UPDATE erp_posting_map SET credit_account_id=@other WHERE branch_id=@b AND posting_type=\u0027ar_invoice\u0027",("other",f.Inventory));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Origin(command));
        await f.Run("UPDATE erp_posting_map SET credit_account_id=@original WHERE branch_id=@b AND posting_type=\u0027ar_invoice\u0027",("original",f.TenderControl));
        var result=await Origin(command);
        Assert.Equal(result.JournalId,(await Origin(command with{Reference="CREDIT-01"})).JournalId);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Request(command with{SourceId=Id(),DocumentId=Id(),ApprovalId=Id(),AmountCentavos=1}));
        var tooMuch=command with{SourceId=Id(),DocumentId=Id(),ApprovalId=Id(),Reference="CREDIT-02",AmountCentavos=401};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Request(tooMuch));
        await f.Allocate(new(Id(),Id(),command.DocumentId,f.Customer,SettlementKind.ReceivableCollection,250,0,Day));
        Assert.Equal(350L,await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id",("id",command.DocumentId)));
        Assert.Equal(350m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Receivable)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_credit_invoice WHERE branch_id=@b"));
        Assert.Equal("originated",Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CreditRequestsAsync(w,50,0,false,t),"ar_originate")).State);
        Assert.Equal(350L,Assert.Single(await f.Tx("erp",(w,t)=>f.Service.CreditInvoicesAsync(w,50,0,t),"finance_read")).OutstandingCentavos);
        var next=tooMuch with{AmountCentavos=500};
        await Request(next);
        await Approve(next);
        await f.Run("UPDATE erp_credit_policy SET enabled=false,version=2 WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Origin(next));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_finance_approval WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NOT NULL",("id",next.ApprovalId)));
    }

    [Fact]
    public async Task Full_mixed_reversal_requires_exact_evidence_and_approval_and_preserves_historical_journals()
    {
        await using var f=await Fixture.Create();
        var clearing=Id();
        await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'manual-clearing',true,'synthetic')",("id",clearing));
        await MapFinance(f,"tender_clearing",clearing,f.TenderControl);
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var sale=Id();var cashTender=Id();var electronicTender=Id();
        await f.Reserve(new(Id(),sale,Id(),new[]{new StockDemand(f.Key,2,1)}));
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',4,'{\"total\":20000}'::jsonb)",("sale",sale),("shift",f.Shift));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@cash,@sale,'Cash','Confirmed',13000,13000,NULL,NULL,NULL),(@b,@electronic,@sale,'ManualClearing','Confirmed',7000,7000,'MANUAL','ORIG-1',@manager)",("cash",cashTender),("electronic",electronicTender),("sale",sale),("manager",f.Manager));
        var cash=await f.Post(new(cashTender,sale,TenderPosting.Cash,13000,Day));
        var electronic=await f.Post(new(electronicTender,sale,TenderPosting.ManualClearing,7000,Day));
        var exchange=Id();
        var command=new ReverseMixedTenders(Id(),sale,4,Id(),new[]{
            new TenderReversalLine(cashTender,cash.JournalId!.Value,13000,Id(),exchange,null),
            new TenderReversalLine(electronicTender,electronic.JournalId!.Value,7000,Id(),null,"REFUND-1")},"Approved complete pre-prep cancellation",Day);
        Task<ErpResult> Approve(ReverseMixedTenders c)=>f.Tx("erp",(w,t)=>f.Service.ApproveMixedReversalAsync(w,new(Id(),f.Actor,c),t),"approve_finance",f.ManagerSession);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Approve(command with{Lines=new[]{command.Lines[0],command.Lines[1] with{AmountCentavos=6999}}}));
        await Approve(command);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("sales",(w,t)=>f.Service.ReverseMixedAsync(w,command with{Reason="Changed approval intent"},t),"mixed-reversal-complete"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("sales",(w,t)=>f.Service.ReverseMixedAsync(w,command,t),"mixed-reversal-complete"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_finance_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        // Real migrated relational custody evidence; W01 integration must provide these effects.
        await f.Run("INSERT INTO sales_exchange(branch_id,exchange_id,shift_id,sale_id,custody_epoch,actor_id,terminal_id,kind,received_centavos,change_centavos,applied_centavos,state,created_at) VALUES(@b,@exchange,@shift,@sale,1,@actor,@terminal,'Refund',0,13000,13000,'Pending',now())",("exchange",exchange),("shift",f.Shift),("sale",sale),("actor",f.Actor),("terminal",f.Terminal));
        // Current mappings intentionally changed; reversal must use immutable original accounts.
        await f.Run("UPDATE erp_posting_map SET debit_account_id=@inventory WHERE branch_id=@b AND posting_type='tender_clearing'",("inventory",f.Inventory));
        var reversed=await f.Tx("sales",async(w,t)=>{
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_exchange SET state='Applied',completed_at=now() WHERE branch_id={f.Branch} AND exchange_id={exchange}",t);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_cash_movement(branch_id,movement_id,shift_id,source_id,actor_id,movement_type,amount_centavos,direction,reason,occurred_at) VALUES({f.Branch},{exchange},{f.Shift},{exchange},{f.Actor},'Refund',13000,-1,{command.Reason},now())",t);
            foreach(var line in command.Lines)
            {
                var kind=line.CashExchangeId.HasValue?"Cash":"ManualClearing";
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_tender_reversal_evidence(branch_id,evidence_id,approval_id,sale_id,tender_id,original_journal_id,kind,amount_centavos,cash_exchange_id,external_reference,actor_id,created_at) VALUES({f.Branch},{line.EvidenceId},{command.ApprovalId},{sale},{line.TenderId},{line.OriginalJournalId},{kind},{line.AmountCentavos},{line.CashExchangeId},{line.ExternalReference},{f.Actor},now())",t);
            }
            var result=await f.Service.ReverseMixedAsync(w,command,t);
            await f.Service.ReleaseAsync(w,new(Id(),sale,Day),t);
            foreach(var line in command.Lines)
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_reversal(branch_id,reversal_id,original_tender_id,amount_centavos,actor_id,approved_by,approval_id,reason) VALUES({f.Branch},{command.SourceId},{line.TenderId},{line.AmountCentavos},{f.Actor},{f.Manager},{command.ApprovalId},{command.Reason})",t);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_order SET state='Voided',version=version+1 WHERE branch_id={f.Branch} AND sale_id={sale}",t);
            return result;
        },"mixed-reversal-complete");
        Assert.Equal(2,reversed.JournalIds.Count);
        Assert.Equal(13000L,reversed.CashCentavos);
        Assert.Equal(7000L,reversed.ClearingCentavos);
        var replay=await f.Tx("sales",(w,t)=>f.Service.ReverseMixedAsync(w,command with{Lines=command.Lines.Reverse().ToArray()},t),"mixed-reversal-complete");
        Assert.Equal(reversed.JournalIds.ToArray(),replay.JournalIds.ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("sales",(w,t)=>f.Service.ReverseMixedAsync(w,command with{Reason="Changed replay"},t),"mixed-reversal-complete"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND reversal_of IS NOT NULL"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",clearing)));
        Assert.Equal(1000L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
    }
    [Fact]
    public async Task Abandoned_partially_paid_clearing_order_reverses_full_confirmed_tender_without_cash_effect()
    {
        await using var f=await Fixture.Create();
        var clearing=Id();await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,'manual-clearing',true,'synthetic')",("id",clearing));
        await MapFinance(f,"tender_clearing",clearing,f.TenderControl);
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var sale=Id();var tender=Id();await f.Reserve(new(Id(),sale,Id(),new[]{new StockDemand(f.Key,2,1)}));
        await f.Run("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES(@b,@sale,@shift,'Confirmed',3,'{\"total\":20000}'::jsonb)",("sale",sale),("shift",f.Shift));
        await f.Run("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@tender,@sale,'ManualClearing','Confirmed',7000,7000,'MANUAL','ORIG-2',@manager)",("tender",tender),("sale",sale),("manager",f.Manager));
        var journal=await f.Post(new(tender,sale,TenderPosting.ManualClearing,7000,Day));
        var line=new TenderReversalLine(tender,journal.JournalId!.Value,7000,Id(),null,"REFUND-2");
        var command=new ReverseMixedTenders(Id(),sale,3,Id(),new[]{line},"Abandoned pre-prep order",Day);
        await f.Tx("erp",(w,t)=>f.Service.ApproveMixedReversalAsync(w,new(Id(),f.Actor,command),t),"approve_finance",f.ManagerSession);
        var result=await f.Tx("sales",async(w,t)=>{
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_tender_reversal_evidence(branch_id,evidence_id,approval_id,sale_id,tender_id,original_journal_id,kind,amount_centavos,external_reference,actor_id,created_at) VALUES({f.Branch},{line.EvidenceId},{command.ApprovalId},{sale},{line.TenderId},{line.OriginalJournalId},'ManualClearing',7000,'REFUND-2',{f.Actor},now())",t);
            var reversal=await f.Service.ReverseMixedAsync(w,command,t);
            await f.Service.ReleaseAsync(w,new(Id(),sale,Day),t);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_reversal(branch_id,reversal_id,original_tender_id,amount_centavos,actor_id,approved_by,approval_id,reason) VALUES({f.Branch},{command.SourceId},{tender},7000,{f.Actor},{f.Manager},{command.ApprovalId},{command.Reason})",t);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_order SET state='Voided',version=version+1 WHERE branch_id={f.Branch} AND sale_id={sale}",t);
            return reversal;
        },"mixed-reversal-complete");
        Assert.Single(result.JournalIds);
        Assert.Equal(0L,result.CashCentavos);
        Assert.Equal(7000L,result.ClearingCentavos);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",clearing)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task PublishCreditPolicy_publishes_updates_and_enforces_version_and_authorization()
    {
        await using var f=await Fixture.Create();
        // Unauthorized scope without approve_finance is refused by PublishCreditPolicyAsync
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(Id(),null,true,500000,"Unauthorized"),t),"finance_read"));

        // Invalid limit / reference refused
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(Id(),null,true,0,"Zero limit"),t),"approve_finance",f.ManagerSession));
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(Id(),null,true,500000,"   "),t),"approve_finance",f.ManagerSession));

        // Initial publish creates version 1 + audit entry
        var src1=Id();
        await f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(src1,null,true,500000,"M01 Credit v1"),t),"approve_finance",f.ManagerSession);
        var p1=await f.Tx("erp",(w,t)=>f.Service.CreditPolicyAsync(w,t),"finance_read");
        Assert.NotNull(p1);
        Assert.True(p1!.Enabled);
        Assert.Equal(500000L,p1.MaxCustomerOutstandingCentavos);
        Assert.Equal(1L,p1.Version);
        Assert.Equal("M01 Credit v1",p1.PolicyReference);

        // Stale expectedVersion refused
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(Id(),0,true,600000,"Stale"),t),"approve_finance",f.ManagerSession));

        // Authorized update increments version to 2
        await f.Tx("erp",(w,t)=>f.Service.PublishCreditPolicyAsync(w,new(Id(),1,false,750000,"M01 Credit v2"),t),"approve_finance",f.ManagerSession);
        var p2=await f.Tx("erp",(w,t)=>f.Service.CreditPolicyAsync(w,t),"finance_read");
        Assert.NotNull(p2);
        Assert.False(p2!.Enabled);
        Assert.Equal(750000L,p2.MaxCustomerOutstandingCentavos);
        Assert.Equal(2L,p2.Version);
        Assert.Equal("M01 Credit v2",p2.PolicyReference);
    }
}
#endif
