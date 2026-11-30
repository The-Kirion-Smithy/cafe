using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private sealed record MixedSale(Guid Shift,Guid Cashier,long Total,DateOnly Day);
    private sealed record MixedTender(Guid Tender,Guid Journal,string Kind,long Amount,Guid? Reversal);
    private static ReverseMixedTenders NormalizeMixed(ReverseMixedTenders c)
    {
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId);Required(c.SaleId);Required(c.ApprovalId);Version(c.ExpectedSaleVersion);
        if(c.Lines is null || c.Lines.Count is <1 or >100)throw new ArgumentException("Reversal requires 1–100 complete original tender lines");
        var lines=c.Lines.Select(x=>{
            Required(x.TenderId);Required(x.OriginalJournalId);Required(x.EvidenceId);PositiveMoney(x.AmountCentavos);
            if(x.CashExchangeId.HasValue==!string.IsNullOrWhiteSpace(x.ExternalReference))throw new ArgumentException("Exactly one cash exchange or external refund reference required");
            if(x.CashExchangeId is Guid e)Required(e);
            return x with{ExternalReference=x.ExternalReference is null?null:FinanceReference(x.ExternalReference)};
        }).OrderBy(x=>x.TenderId).ToArray();
        if(lines.Select(x=>x.TenderId).Distinct().Count()!=lines.Length ||
           lines.Select(x=>x.OriginalJournalId).Distinct().Count()!=lines.Length ||
           lines.Select(x=>x.EvidenceId).Distinct().Count()!=lines.Length ||
           lines.Any(x=>x.EvidenceId==c.SourceId||x.EvidenceId==c.ApprovalId) ||
           lines.Where(x=>x.ExternalReference!=null).Select(x=>x.ExternalReference).Distinct().Count()!=lines.Count(x=>x.ExternalReference!=null))
            throw new ArgumentException("Distinct tender, journal, evidence and source identities required");
        return c with{Lines=lines,Reason=FinanceReason(c.Reason)};
    }

    private static async Task<(MixedSale Sale,List<MixedTender> Tenders)> ValidateMixed(Sql s,Guid requester,ReverseMixedTenders c)
    {
        var sale=await s.One("""
            SELECT o.shift_id,sh.cashier_id,(o.bill_snapshot->>'total')::bigint,sh.business_date
            FROM sales_order o JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
            WHERE o.branch_id=@branch AND o.sale_id=@sale AND o.version=@version AND o.state='Confirmed' AND sh.state='Open'
              AND sh.cashier_id=@requester
            FOR UPDATE OF o,sh
            """,r=>new MixedSale(r.GetGuid(0),r.GetGuid(1),r.GetInt64(2),Day(r,3)),("sale",c.SaleId),("version",c.ExpectedSaleVersion),("requester",requester));
        if(sale.Day!=c.BusinessDate)throw new InvalidOperationException("Business date does not match custody");
        if(await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender WHERE branch_id=@branch AND sale_id=@sale AND state='Pending') OR EXISTS(SELECT 1 FROM erp_reservation_order WHERE branch_id=@branch AND order_id=@sale AND state<>'reserved')",r=>r.GetBoolean(0),("sale",c.SaleId)))
            throw new InvalidOperationException("Unresolved payment or prepared order requires separate recovery");
        await s.One("SELECT order_id FROM erp_reservation_order WHERE branch_id=@branch AND order_id=@sale AND state='reserved' FOR UPDATE",r=>r.GetGuid(0),("sale",c.SaleId));
        var tenders=await s.Read("""
            SELECT t.tender_id,j.journal_id,t.kind,t.applied_centavos,j.reversal_of
            FROM sales_tender t JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id
              AND j.posting_type=CASE t.kind WHEN 'Cash' THEN 'tender_cash' WHEN 'ManualClearing' THEN 'tender_clearing' END
            WHERE t.branch_id=@branch AND t.sale_id=@sale AND t.state='Confirmed'
            ORDER BY t.tender_id FOR UPDATE OF t,j
            """,r=>new MixedTender(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),NullableGuid(r,4)),("sale",c.SaleId));
        var count=await s.One("SELECT count(*) FROM sales_tender WHERE branch_id=@branch AND sale_id=@sale AND state='Confirmed'",r=>r.GetInt64(0),("sale",c.SaleId));
        var paid=tenders.Sum(x=>x.Amount);
        if(tenders.Count!=count || tenders.Count!=c.Lines.Count || paid<=0 || paid>sale.Total)
            throw new InvalidOperationException("All original confirmed tenders required; no partial tender reversal or overrefund");
        foreach(var line in c.Lines)
        {
            var t=tenders.SingleOrDefault(x=>x.Tender==line.TenderId);
            if(t is null||t.Journal!=line.OriginalJournalId||t.Amount!=line.AmountCentavos||t.Reversal!=null||
               (t.Kind=="Cash")!=line.CashExchangeId.HasValue)
                throw new InvalidOperationException("Original tender or amount mismatch");
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_journal WHERE branch_id=@branch AND reversal_of=@journal) OR EXISTS(SELECT 1 FROM sales_reversal WHERE branch_id=@branch AND original_tender_id=@tender)",r=>r.GetBoolean(0),("journal",t.Journal),("tender",t.Tender)))
                throw new InvalidOperationException("Original tender reversal budget already used");
            var original=JournalRules.Validate(await Lines(s,t.Journal),true);
            if(original.Sum(x=>x.DebitCentavos)!=t.Amount)throw new InvalidOperationException("Original journal amount mismatch");
        }
        if(c.Lines.Where(x=>x.CashExchangeId.HasValue).Select(x=>x.CashExchangeId).Distinct().Count()>1)
            throw new InvalidOperationException("At most one aggregate cash refund exchange required");
        return (sale,tenders);
    }

    public Task<ErpResult> ApproveMixedReversalAsync(PlatformWork w,ApproveMixedReversal c,CancellationToken ct)
    {
        Scope(w,"approve_finance");Required(c.RequesterId);c=c with{Command=NormalizeMixed(c.Command)};
        return Execute(w,"proc_approve_mixed",c.SourceId,c,async s=>{
            await ValidateMixed(s,c.RequesterId,c.Command);
            await IssueFinanceApproval(s,w,c.Command.ApprovalId,c.RequesterId,"mixed_reversal",c.Command);
            return Document();
        },ct);
    }

    public Task<MixedReversalResult> ReverseMixedAsync(PlatformWork w,ReverseMixedTenders c,CancellationToken ct)
    {
        if(w.Scope.Feature!="sales"||w.Scope.Action!="mixed-reversal-complete")throw new UnauthorizedAccessException();
        c=NormalizeMixed(c);
        return ExecuteResult(w,"mixed_reverse",c.SourceId,c,async s=>{
            var (sale,tenders)=await ValidateMixed(s,s.Actor,c);
            var approval=await ConsumeFinanceApproval(s,c.ApprovalId,"mixed_reversal",c);
            await RequireUnusedApproval(s,c.ApprovalId);
            long cash=c.Lines.Where(x=>x.CashExchangeId.HasValue).Sum(x=>x.AmountCentavos);
            if(cash>0)
            {
                var exchange=c.Lines.First(x=>x.CashExchangeId.HasValue).CashExchangeId!.Value;
                await s.One("""
                SELECT e.exchange_id FROM sales_exchange e
                JOIN sales_cash_movement m ON m.branch_id=e.branch_id AND m.source_id=e.exchange_id
                JOIN sales_shift sh ON sh.branch_id=e.branch_id AND sh.shift_id=e.shift_id
                WHERE e.branch_id=@branch AND e.exchange_id=@exchange AND e.shift_id=@shift AND e.sale_id=@sale
                  AND e.actor_id=@actor AND e.kind='Refund' AND e.state='Applied'
                  AND e.xmin=pg_current_xact_id()::xid AND m.xmin=pg_current_xact_id()::xid
                  AND e.applied_centavos=@cash AND e.received_centavos=0 AND e.change_centavos=@cash
                  AND e.custody_epoch=sh.custody_epoch AND e.terminal_id=sh.terminal_id AND sh.cashier_id=e.actor_id
                  AND m.shift_id=e.shift_id AND m.actor_id=e.actor_id AND m.movement_type='Refund'
                  AND m.amount_centavos=@cash AND m.direction=-1 AND m.reason=@reason
                FOR UPDATE OF e
                """,r=>r.GetGuid(0),("exchange",exchange),("shift",sale.Shift),("sale",c.SaleId),("actor",s.Actor),("cash",cash),("reason",c.Reason));
            }
            var journals=new List<Guid>();
            foreach(var line in c.Lines)
            {
                var tender=tenders.Single(x=>x.Tender==line.TenderId);
                await s.One("""
                    SELECT evidence_id FROM sales_tender_reversal_evidence
                    WHERE branch_id=@branch AND evidence_id=@id AND approval_id=@approval AND sale_id=@sale
                      AND tender_id=@tender AND original_journal_id=@journal AND kind=@kind AND amount_centavos=@amount
                      AND cash_exchange_id IS NOT DISTINCT FROM @exchange
                      AND coalesce(external_reference,'')=@reference AND actor_id=@actor AND xmin=pg_current_xact_id()::xid
                    FOR UPDATE
                    """,r=>r.GetGuid(0),("id",line.EvidenceId),("approval",c.ApprovalId),("sale",c.SaleId),
                    ("tender",line.TenderId),("journal",line.OriginalJournalId),("kind",tender.Kind),("amount",line.AmountCentavos),
                    ("exchange",line.CashExchangeId),("reference",line.ExternalReference??""),("actor",s.Actor));
                // Per-effect receipt reserves its own globally unique source and journal approval ID.
                // Parent approval and all exact evidence are immutable; this is still one outer transaction.
                await RequireUnusedApproval(s,line.EvidenceId);
                var effect=await Execute(w,"mixed_reverse_effect",line.EvidenceId,new{c.ApprovalId,c.SaleId,Line=line},async inner=>{
                    var reversed=JournalRules.Reverse(await Lines(inner,line.OriginalJournalId),true);
                    if(reversed.Sum(x=>x.DebitCentavos)!=line.AmountCentavos)throw new InvalidOperationException("Exact full reversal required");
                    var journal=await Journal(inner,line.EvidenceId,c.SaleId,"tender_reversal",c.BusinessDate,reversed,line.OriginalJournalId,line.EvidenceId,approval.Manager,c.Reason);
                    return Document(journal);
                },ct);
                journals.Add(effect.JournalId??throw new InvalidOperationException("Missing reversal journal"));
            }
            return new MixedReversalResult(journals,cash,checked(tenders.Sum(x=>x.Amount)-cash));
        },_=>"monetary_posted",ct);
    }
}
