using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record PublishClosingDispositionPolicy(Guid SourceId,Guid RevisionId,Guid DrawerId,Guid? ExpectedRevisionId,bool Enabled,string Reason);
public sealed record ClosingDispositionPolicyRow(Guid DrawerId,Guid RevisionId,string Mode,bool Enabled,string Reason);
public sealed record AcknowledgeDropRecipient(Guid SourceId,Guid AckId,Guid ShiftId,long CountVersion,Guid OperationId,string EvidenceReference);
public sealed record ClosingDropRow(Guid ShiftId,long CountVersion,Guid OperationId,Guid CashierId,long AmountCentavos,bool Acknowledged);

public sealed partial class SalesTransactions
{
    public Task<MutationOutcome> PublishClosingDispositionPolicyAsync(BranchScope scope,SalesRequest r,PublishClosingDispositionPolicy c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","closing-disposition-policy",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId,"Source-bound closing policy required");
            await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled FOR SHARE",x=>x.GetGuid(0),("drawer",Id(c.DrawerId)));
            var prior=await s.Read("SELECT revision_id FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("drawer",c.DrawerId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Closing disposition policy revision changed");
            await s.Change("INSERT INTO sales_closing_disposition_policy(branch_id,revision_id,prior_revision_id,drawer_id,mode,enabled,reason,actor) VALUES(@b,@rev,@prior,@drawer,'FullTurnover',@enabled,@reason,@actor)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("drawer",c.DrawerId),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor));
            return new{c.RevisionId,c.DrawerId,mode="FullTurnover"};
        },ct);

    public Task<List<ClosingDispositionPolicyRow>> ClosingDispositionPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.drawer_id,p.revision_id,p.mode,p.enabled,p.reason FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.drawer_id",
            x=>new ClosingDispositionPolicyRow(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetBoolean(3),x.GetString(4)));
    }

    public Task<List<ClosingDropRow>> ClosingDropQueueAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT sh.shift_id,sh.version,o.operation_id,sh.cashier_id,o.amount_centavos,a.ack_id IS NOT NULL
            FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
              AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            JOIN sales_drawer_operation o ON o.branch_id=sh.branch_id AND o.shift_id=sh.shift_id
            LEFT JOIN sales_drop_recipient_ack a ON a.branch_id=o.branch_id AND a.operation_id=o.operation_id
            WHERE sh.branch_id=@b AND sh.state='Counted' AND o.kind='Drop' AND o.state='Applied'
            ORDER BY sh.opened_at,sh.shift_id,o.completed_at,o.operation_id
            """,x=>new ClosingDropRow(x.GetGuid(0),x.GetInt64(1),x.GetGuid(2),x.GetGuid(3),x.GetInt64(4),x.GetBoolean(5)));
    }

    public Task<MutationOutcome> AcknowledgeDropRecipientAsync(BranchScope scope,SalesRequest r,AcknowledgeDropRecipient c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","drop-recipient-ack",c.AckId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.AckId,"Source-bound recipient acknowledgment required");
            var sh=await ShiftBy(s,Id(c.ShiftId));
            Must(sh.State=="Counted"&&sh.Version==c.CountVersion&&sh.Cashier!=s.Actor,"Independent current counted shift required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",x=>x.GetBoolean(0),("drawer",sh.Drawer)),"Enabled full turnover policy required");
            var drop=await s.One("""
                SELECT o.amount_centavos FROM sales_drawer_operation o
                JOIN sales_cash_movement m ON m.branch_id=o.branch_id AND m.source_id=o.operation_id
                JOIN erp_journal j ON j.branch_id=o.branch_id AND j.source_event_id=o.operation_id
                WHERE o.branch_id=@b AND o.operation_id=@op AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'
                  AND m.shift_id=o.shift_id AND m.direction=-1 AND m.movement_type='Drop' AND m.amount_centavos=o.amount_centavos
                  AND j.subject_id=o.operation_id AND j.posting_type='drawer_drop'
                FOR SHARE OF o,m,j
                """,x=>x.GetInt64(0),("op",Id(c.OperationId)),("shift",sh.Id));
            await s.Change("INSERT INTO sales_drop_recipient_ack(branch_id,ack_id,shift_id,operation_id,count_version,amount_centavos,recipient_actor,evidence_reference) VALUES(@b,@id,@shift,@op,@version,@amount,@actor,@ref)",
                ("id",c.AckId),("shift",sh.Id),("op",c.OperationId),("version",c.CountVersion),("amount",drop),("actor",s.Actor),("ref",Bounded(c.EvidenceReference,160)));
            return new{c.AckId,c.OperationId,amountCentavos=drop};
        },ct);

    private static async Task<Guid?> RequireClosingDisposition(Sql s,Shift sh,Count count)
    {
#if CAFE_QUALIFICATION_BUSINESS
        var policies=await s.Read("SELECT p.revision_id,p.enabled FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) FOR SHARE OF p",
            x=>(Revision:x.GetGuid(0),Enabled:x.GetBoolean(1)),("drawer",sh.Drawer));
        Must(policies.Count<=1,"Ambiguous closing disposition policy");
        if(policies.Count==0)return null;
        var policy=policies[0];Must(policy.Enabled,"Closing disposition policy disabled");
        Must(count.Expected==0&&count.Actual==0,"Full turnover requires zero expected and counted cash after applied drops");
        Must(!await s.One("""
            SELECT EXISTS(SELECT 1 FROM sales_drawer_operation o
              WHERE o.branch_id=@b AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'
                AND NOT EXISTS(SELECT 1 FROM sales_drop_recipient_ack a WHERE a.branch_id=o.branch_id AND a.operation_id=o.operation_id
                  AND a.shift_id=o.shift_id AND a.count_version=@version AND a.amount_centavos=o.amount_centavos))
            """,x=>x.GetBoolean(0),("shift",sh.Id),("version",count.Version)),"All applied drops require exact independent recipient acknowledgment");
        return policy.Revision;
#else
        await Task.CompletedTask;return null;
#endif
    }
}
