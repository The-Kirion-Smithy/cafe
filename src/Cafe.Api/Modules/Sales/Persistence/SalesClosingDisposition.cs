using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record PublishClosingDispositionPolicy(Guid SourceId,Guid RevisionId,Guid DrawerId,Guid? ExpectedRevisionId,bool Enabled,string Reason,string Mode="FullTurnover",long RetainedFloatCentavos=0);
public sealed record ClosingDispositionPolicyRow(Guid DrawerId,Guid RevisionId,string Mode,bool Enabled,string Reason,long RetainedFloatCentavos=0);
public sealed record AcknowledgeDropRecipient(Guid SourceId,Guid AckId,Guid ShiftId,long CountVersion,Guid OperationId,string EvidenceReference);
public sealed record ClosingDropRow(Guid ShiftId,long CountVersion,Guid OperationId,Guid CashierId,long AmountCentavos,bool Acknowledged);
public sealed record VerifyNextShiftTransfer(Guid SourceId,Guid TransferId,Guid ShiftId,long CountVersion,string EvidenceReference,Guid PolicyRevisionId,long ExpectedCountedCentavos);
public sealed record RecordClosingTreasuryDeposit(Guid SourceId,Guid DepositId,Guid ShiftId,long CountVersion,string TreasuryReference,Guid PolicyRevisionId,long ExpectedAcknowledgedDropCentavos);
public sealed record ClosingCustodyReviewRow(Guid ShiftId,long CountVersion,Guid DrawerId,Guid CashierId,string? RegisterLabel,
    long CountedCentavos,long ExpectedCentavos,Guid PolicyRevisionId,string Mode,Guid? DiscrepancyPolicyRevisionId,
    long AppliedDropCentavos,long AcknowledgedDropCentavos,long UnacknowledgedDropCount,Guid? TransferId,Guid? DepositId);
public sealed record PublishDiscrepancyPolicy(Guid SourceId,Guid RevisionId,Guid? ExpectedRevisionId,long MinorThresholdCentavos,long InvestigationThresholdCentavos,bool Enabled,string Reason);
public sealed record DiscrepancyPolicyRow(Guid RevisionId,long MinorThresholdCentavos,long InvestigationThresholdCentavos,bool Enabled,string Reason);
public sealed record RecordDiscrepancyInvestigation(Guid SourceId,Guid InvestigationId,Guid ShiftId,long CountVersion,string RootCause,string Findings,Guid DiscrepancyPolicyRevisionId);
public sealed record DiscrepancyInvestigationRow(Guid InvestigationId,Guid ShiftId,long CountVersion,long VarianceCentavos,string RootCause,string Findings,Guid InvestigatedBy,DateTimeOffset CreatedAt);

public sealed partial class SalesTransactions
{
    public Task<List<ClosingCustodyReviewRow>> ClosingCustodyReviewAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT sh.shift_id,c.count_version,sh.drawer_id,sh.cashier_id,r.label,c.actual_centavos,c.expected_centavos,
              p.revision_id,p.mode,dp.revision_id,COALESCE(d.applied,0),COALESCE(d.acknowledged,0),COALESCE(d.unacknowledged,0),
              tr.transfer_id,td.deposit_id
            FROM sales_shift sh
            JOIN LATERAL (SELECT c.count_version,c.actual_centavos,c.expected_centavos FROM sales_count c WHERE c.branch_id=sh.branch_id AND c.shift_id=sh.shift_id ORDER BY c.count_version DESC LIMIT 1) c ON true
            JOIN sales_register r ON r.branch_id=sh.branch_id AND r.drawer_id=sh.drawer_id
            JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id AND p.enabled
              AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            LEFT JOIN sales_discrepancy_policy dp ON dp.branch_id=sh.branch_id
              AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=dp.branch_id AND n.prior_revision_id=dp.revision_id)
            LEFT JOIN LATERAL (
              SELECT COALESCE(sum(o.amount_centavos),0)::bigint AS applied,
                COALESCE(sum(CASE WHEN a.count_version=c.count_version AND a.amount_centavos=o.amount_centavos THEN a.amount_centavos ELSE 0 END),0)::bigint AS acknowledged,
                count(*) FILTER (WHERE a.ack_id IS NULL OR a.count_version<>c.count_version OR a.amount_centavos<>o.amount_centavos) AS unacknowledged
              FROM sales_drawer_operation o
              LEFT JOIN sales_drop_recipient_ack a ON a.branch_id=o.branch_id AND a.operation_id=o.operation_id
              WHERE o.branch_id=sh.branch_id AND o.shift_id=sh.shift_id AND o.kind='Drop' AND o.state='Applied'
            ) d ON true
            LEFT JOIN sales_shift_cash_transfer tr ON tr.branch_id=sh.branch_id AND tr.from_shift_id=sh.shift_id
            LEFT JOIN sales_closing_treasury_deposit td ON td.branch_id=sh.branch_id AND td.shift_id=sh.shift_id
            WHERE sh.branch_id=@b AND sh.state IN ('Counted','ClosingAuthorization') AND sh.cashier_id<>@actor
            ORDER BY sh.opened_at,sh.shift_id LIMIT 100
            """,x=>new ClosingCustodyReviewRow(x.GetGuid(0),x.GetInt64(1),x.GetGuid(2),x.GetGuid(3),
                x.IsDBNull(4)?null:x.GetString(4),x.GetInt64(5),x.GetInt64(6),x.GetGuid(7),x.GetString(8),
                x.IsDBNull(9)?null:x.GetGuid(9),x.GetInt64(10),x.GetInt64(11),x.GetInt64(12),
                x.IsDBNull(13)?null:x.GetGuid(13),x.IsDBNull(14)?null:x.GetGuid(14)),("actor",w.Scope.ActorId));
    }

    private static async Task<long> RequireAcknowledgedDrops(Sql s,Shift shift,long countVersion)
    {
        var drops=await s.One("""
            SELECT COALESCE(sum(o.amount_centavos),0)::bigint,
              count(*) FILTER (WHERE a.ack_id IS NULL OR a.count_version<>@version OR a.amount_centavos<>o.amount_centavos)
            FROM sales_drawer_operation o
            LEFT JOIN sales_drop_recipient_ack a ON a.branch_id=o.branch_id AND a.operation_id=o.operation_id
            WHERE o.branch_id=@b AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'
            """,x=>(Total:x.GetInt64(0),Unacknowledged:x.GetInt64(1)),("shift",shift.Id),("version",countVersion));
        Must(drops.Unacknowledged==0,"Applied cash drop lacks matching independent recipient evidence");
        return drops.Total;
    }
    public Task<MutationOutcome> PublishClosingDispositionPolicyAsync(BranchScope scope,SalesRequest r,PublishClosingDispositionPolicy c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","closing-disposition-policy",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId,"Source-bound closing policy required");
            Must(c.Mode is "FullTurnover" or "RetainedFloat" or "NextShiftTransfer" or "TreasuryDeposit","Valid closing disposition mode required");
            Must(c.RetainedFloatCentavos>=0&&(c.Mode=="RetainedFloat"||c.RetainedFloatCentavos==0),"Retained float amount applies only to RetainedFloat mode");
            await s.One("SELECT drawer_id FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND enabled FOR SHARE",x=>x.GetGuid(0),("drawer",Id(c.DrawerId)));
            var prior=await s.Read("SELECT revision_id FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("drawer",c.DrawerId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Closing disposition policy revision changed");
            await s.Change("INSERT INTO sales_closing_disposition_policy(branch_id,revision_id,prior_revision_id,drawer_id,mode,enabled,reason,actor,retained_float_centavos) VALUES(@b,@rev,@prior,@drawer,@mode,@enabled,@reason,@actor,@retained)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("drawer",c.DrawerId),("mode",c.Mode),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor),("retained",c.RetainedFloatCentavos));
            return new{c.RevisionId,c.DrawerId,mode=c.Mode,c.RetainedFloatCentavos};
        },ct);

    public Task<List<ClosingDispositionPolicyRow>> ClosingDispositionPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.drawer_id,p.revision_id,p.mode,p.enabled,p.reason,p.retained_float_centavos FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.drawer_id",
            x=>new ClosingDispositionPolicyRow(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetBoolean(3),x.GetString(4),x.GetInt64(5)));
    }

    public Task<List<ClosingDropRow>> ClosingDropQueueAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action!="approve-cash-operation")throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT sh.shift_id,cnt.count_version,o.operation_id,sh.cashier_id,o.amount_centavos,a.ack_id IS NOT NULL
            FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
              AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            JOIN LATERAL (SELECT c.count_version FROM sales_count c WHERE c.branch_id=sh.branch_id AND c.shift_id=sh.shift_id ORDER BY c.count_version DESC LIMIT 1) cnt ON true
            JOIN sales_drawer_operation o ON o.branch_id=sh.branch_id AND o.shift_id=sh.shift_id
            LEFT JOIN sales_drop_recipient_ack a ON a.branch_id=o.branch_id AND a.operation_id=o.operation_id
            WHERE sh.branch_id=@b AND sh.state IN ('Counted','ClosingAuthorization') AND o.kind='Drop' AND o.state='Applied'
            ORDER BY sh.opened_at,sh.shift_id,o.completed_at,o.operation_id
            """,x=>new ClosingDropRow(x.GetGuid(0),x.GetInt64(1),x.GetGuid(2),x.GetGuid(3),x.GetInt64(4),x.GetBoolean(5)));
    }

    public Task<MutationOutcome> AcknowledgeDropRecipientAsync(BranchScope scope,SalesRequest r,AcknowledgeDropRecipient c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","drop-recipient-ack",c.AckId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.AckId,"Source-bound recipient acknowledgment required");
            var sh=await ShiftBy(s,Id(c.ShiftId));
            var count=await LatestCountOrDefault(s,sh.Id);
            Must(sh.State is "Counted" or "ClosingAuthorization"&&count is not null&&count.Version==c.CountVersion&&sh.Cashier!=s.Actor,"Independent current counted shift required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",x=>x.GetBoolean(0),("drawer",sh.Drawer)),"Enabled closing disposition policy required");
            var drop=await s.One("""
                SELECT o.amount_centavos FROM sales_drawer_operation o
                JOIN sales_cash_movement m ON m.branch_id=o.branch_id AND m.source_id=o.operation_id
                JOIN erp_journal j ON j.branch_id=o.branch_id AND j.source_event_id=o.operation_id
                WHERE o.branch_id=@b AND o.operation_id=@op AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'
                  AND m.shift_id=o.shift_id AND m.direction=-1 AND m.movement_type='Drop' AND m.amount_centavos=o.amount_centavos
                  AND j.subject_id=o.operation_id AND j.posting_type='drawer_drop'
                FOR SHARE OF o
                """,x=>x.GetInt64(0),("op",Id(c.OperationId)),("shift",sh.Id));
            await s.Change("INSERT INTO sales_drop_recipient_ack(branch_id,ack_id,shift_id,operation_id,count_version,amount_centavos,recipient_actor,evidence_reference) VALUES(@b,@id,@shift,@op,@version,@amount,@actor,@ref)",
                ("id",c.AckId),("shift",sh.Id),("op",c.OperationId),("version",c.CountVersion),("amount",drop),("actor",s.Actor),("ref",Bounded(c.EvidenceReference,160)));
            return new{c.AckId,c.OperationId,amountCentavos=drop};
        },ct);

    public Task<MutationOutcome> VerifyNextShiftTransferAsync(BranchScope scope,SalesRequest r,VerifyNextShiftTransfer c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","verify-next-shift-transfer",c.TransferId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.TransferId,"Source-bound next-shift transfer verification required");
            var sh=await ShiftBy(s,Id(c.ShiftId));
            var count=await LatestCountOrDefault(s,sh.Id);
            Must(sh.State is "Counted" or "ClosingAuthorization"&&count is not null&&count.Version==c.CountVersion&&sh.Cashier!=s.Actor,"Independent current counted shift required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND p.revision_id=@revision AND p.enabled AND p.mode='NextShiftTransfer' AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",x=>x.GetBoolean(0),("drawer",sh.Drawer),("revision",Id(c.PolicyRevisionId))),"Reviewed current NextShiftTransfer policy required");
            Must(count!.Actual>0&&count.Actual==c.ExpectedCountedCentavos,"Reviewed positive counted cash required for next-shift transfer");
            await RequireAcknowledgedDrops(s,sh,count.Version);
            await s.Change("INSERT INTO sales_shift_cash_transfer(branch_id,transfer_id,from_shift_id,from_count_version,drawer_id,amount_centavos,handed_over_by,verified_by,evidence_reference) VALUES(@b,@tid,@shift,@ver,@drawer,@amt,@cashier,@actor,@ref)",
                ("tid",c.TransferId),("shift",sh.Id),("ver",count.Version),("drawer",sh.Drawer),("amt",count.Actual),("cashier",sh.Cashier),("actor",s.Actor),("ref",Bounded(c.EvidenceReference,160)));
            return new{c.TransferId,sh.Id,amountCentavos=count.Actual};
        },ct);

    public Task<MutationOutcome> RecordClosingTreasuryDepositAsync(BranchScope scope,SalesRequest r,RecordClosingTreasuryDeposit c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","closing-treasury-deposit",c.DepositId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.DepositId,"Source-bound treasury deposit verification required");
            var sh=await ShiftBy(s,Id(c.ShiftId));
            var count=await LatestCountOrDefault(s,sh.Id);
            Must(sh.State is "Counted" or "ClosingAuthorization"&&count is not null&&count.Version==c.CountVersion&&sh.Cashier!=s.Actor,"Independent current counted shift required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND p.revision_id=@revision AND p.enabled AND p.mode='TreasuryDeposit' AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",x=>x.GetBoolean(0),("drawer",sh.Drawer),("revision",Id(c.PolicyRevisionId))),"Reviewed current TreasuryDeposit policy required");
            var dropTotal=await RequireAcknowledgedDrops(s,sh,c.CountVersion);
            Must(dropTotal>0&&dropTotal==c.ExpectedAcknowledgedDropCentavos,"Reviewed acknowledged cash drops required for treasury deposit verification");
            await s.Change("INSERT INTO sales_closing_treasury_deposit(branch_id,deposit_id,shift_id,count_version,amount_centavos,treasury_reference,verified_by) VALUES(@b,@id,@shift,@ver,@amt,@ref,@actor)",
                ("id",c.DepositId),("shift",sh.Id),("ver",c.CountVersion),("amt",dropTotal),("ref",Bounded(c.TreasuryReference,160)),("actor",s.Actor));
            return new{c.DepositId,sh.Id,amountCentavos=dropTotal};
        },ct);

    public Task<MutationOutcome> PublishDiscrepancyPolicyAsync(BranchScope scope,SalesRequest r,PublishDiscrepancyPolicy c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","discrepancy-policy",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId&&c.MinorThresholdCentavos>=0&&c.InvestigationThresholdCentavos>=c.MinorThresholdCentavos,"Valid source-bound discrepancy thresholds required");
            var prior=await s.Read("SELECT revision_id FROM sales_discrepancy_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Discrepancy policy revision changed");
            await s.Change("INSERT INTO sales_discrepancy_policy(branch_id,revision_id,prior_revision_id,minor_threshold_centavos,investigation_threshold_centavos,enabled,reason,actor) VALUES(@b,@rev,@prior,@minor,@inv,@enabled,@reason,@actor)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("minor",c.MinorThresholdCentavos),("inv",c.InvestigationThresholdCentavos),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor));
            return new{c.RevisionId,c.MinorThresholdCentavos,c.InvestigationThresholdCentavos,c.Enabled};
        },ct);

    public Task<List<DiscrepancyPolicyRow>> DiscrepancyPoliciesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation" or "approve-close"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.revision_id,p.minor_threshold_centavos,p.investigation_threshold_centavos,p.enabled,p.reason FROM sales_discrepancy_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x=>new DiscrepancyPolicyRow(x.GetGuid(0),x.GetInt64(1),x.GetInt64(2),x.GetBoolean(3),x.GetString(4)));
    }

    public Task<MutationOutcome> RecordDiscrepancyInvestigationAsync(BranchScope scope,SalesRequest r,RecordDiscrepancyInvestigation c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","discrepancy-investigation",c.InvestigationId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.InvestigationId,"Source-bound discrepancy investigation required");
            var sh=await ShiftBy(s,Id(c.ShiftId));
            var count=await LatestCountOrDefault(s,sh.Id);
            Must(sh.State is "Counted" or "ClosingAuthorization"&&count is not null&&count.Version==c.CountVersion&&sh.Cashier!=s.Actor,"Independent current counted shift required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_discrepancy_policy p WHERE p.branch_id=@b AND p.revision_id=@revision AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id))",x=>x.GetBoolean(0),("revision",Id(c.DiscrepancyPolicyRevisionId))),"Reviewed current discrepancy policy required");
            long variance=checked(count!.Actual-count.Expected);
            Must(variance!=0,"No discrepancy to investigate on balanced shift");
            await s.Change("INSERT INTO sales_discrepancy_investigation(branch_id,investigation_id,shift_id,count_version,variance_centavos,root_cause,findings,investigated_by) VALUES(@b,@id,@shift,@ver,@var,@root,@find,@actor)",
                ("id",c.InvestigationId),("shift",sh.Id),("ver",count.Version),("var",variance),("root",Bounded(c.RootCause,160)),("find",Bounded(c.Findings,500)),("actor",s.Actor));
            return new{c.InvestigationId,sh.Id,varianceCentavos=variance};
        },ct);

    public Task<List<DiscrepancyInvestigationRow>> DiscrepancyInvestigationsAsync(PlatformWork w,Guid? shiftId,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("approve-cash-operation" or "approve-close"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT investigation_id,shift_id,count_version,variance_centavos,root_cause,findings,investigated_by,created_at
            FROM sales_discrepancy_investigation
            WHERE branch_id=@b AND (@shift IS NULL OR shift_id=@shift)
            ORDER BY created_at DESC,investigation_id
            """,x=>new DiscrepancyInvestigationRow(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetInt64(3),x.GetString(4),x.GetString(5),x.GetGuid(6),new DateTimeOffset(x.GetDateTime(7),TimeSpan.Zero)),
            ("shift",shiftId));
    }

    private static async Task RequireDiscrepancyInvestigationIfSignificant(Sql s,Shift sh,Count count)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        long absVariance=Math.Abs(checked(count.Actual-count.Expected));
        if(absVariance==0)return;
        var policies=await s.Read("SELECT p.investigation_threshold_centavos,p.enabled FROM sales_discrepancy_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_discrepancy_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x=>(Threshold:x.GetInt64(0),Enabled:x.GetBoolean(1)));
        if(policies.Count==1&&policies[0].Enabled&&absVariance>policies[0].Threshold)
        {
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_discrepancy_investigation WHERE branch_id=@b AND shift_id=@shift AND count_version=@ver AND investigated_by<>@cashier)",
                x=>x.GetBoolean(0),("shift",sh.Id),("ver",count.Version),("cashier",sh.Cashier)),
                "Significant cash discrepancy requires independent investigation before approval or close");
        }
#else
        await Task.CompletedTask;
#endif
    }

    private static async Task<Guid?> RequireClosingDisposition(Sql s,Shift sh,Count count)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var policies=await s.Read("SELECT p.revision_id,p.enabled,p.mode,p.retained_float_centavos FROM sales_closing_disposition_policy p WHERE p.branch_id=@b AND p.drawer_id=@drawer AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x=>(Revision:x.GetGuid(0),Enabled:x.GetBoolean(1),Mode:x.GetString(2),Retained:x.GetInt64(3)),("drawer",sh.Drawer));
        Must(policies.Count<=1,"Ambiguous closing disposition policy");
        if(policies.Count==0)return null;
        var policy=policies[0];Must(policy.Enabled,"Closing disposition policy disabled");
        Must(!await s.One("""
            SELECT EXISTS(SELECT 1 FROM sales_drawer_operation o
              WHERE o.branch_id=@b AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'
                AND NOT EXISTS(SELECT 1 FROM sales_drop_recipient_ack a WHERE a.branch_id=o.branch_id AND a.operation_id=o.operation_id
                  AND a.shift_id=o.shift_id AND a.count_version=@version AND a.amount_centavos=o.amount_centavos))
            """,x=>x.GetBoolean(0),("shift",sh.Id),("version",count.Version)),"All applied drops require exact independent recipient acknowledgment");
        switch(policy.Mode)
        {
            case "FullTurnover":
                Must(count.Expected==0&&count.Actual==0,"Full turnover requires zero expected and counted cash after applied drops");
                break;
            case "RetainedFloat":
                Must(count.Actual==policy.Retained,"Retained float closing count must equal configured retained float");
                break;
            case "NextShiftTransfer":
                if(count.Actual>0)
                    Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_shift_cash_transfer WHERE branch_id=@b AND from_shift_id=@shift AND from_count_version=@ver AND amount_centavos=@amt)",
                        x=>x.GetBoolean(0),("shift",sh.Id),("ver",count.Version),("amt",count.Actual)),"Verified next-shift cash transfer required before close");
                break;
            case "TreasuryDeposit":
                Must(count.Expected==0&&count.Actual==0,"Treasury deposit mode requires zero remaining drawer cash after drops");
                var dropTotal=await s.One("SELECT COALESCE(sum(o.amount_centavos),0)::bigint FROM sales_drawer_operation o WHERE o.branch_id=@b AND o.shift_id=@shift AND o.kind='Drop' AND o.state='Applied'",x=>x.GetInt64(0),("shift",sh.Id));
                if(dropTotal>0)
                    Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_closing_treasury_deposit WHERE branch_id=@b AND shift_id=@shift AND count_version=@ver AND amount_centavos=@amt)",
                        x=>x.GetBoolean(0),("shift",sh.Id),("ver",count.Version),("amt",dropTotal)),"Verified treasury deposit reference required before close");
                break;
            default:
                throw new InvalidOperationException("Unsupported closing disposition mode");
        }
        return policy.Revision;
#else
        await Task.CompletedTask;return null;
#endif
    }
}
