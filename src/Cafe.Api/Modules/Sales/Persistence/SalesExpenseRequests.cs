using System.Text.Json;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;

public sealed record ExpenseCategoryCommand(Guid SourceId,Guid CategoryId,string Name);
public sealed record RetireExpenseCategory(Guid SourceId,Guid CategoryId);
public sealed record PublishExpenseCategoryRisk(Guid SourceId,Guid RevisionId,Guid CategoryId,Guid? ExpectedRevisionId,bool HighRisk,string Reason);
public sealed record ExpenseCategoryRiskRow(Guid CategoryId,Guid RevisionId,bool HighRisk,string Reason);
public sealed record SubmitExpenseRequest(Guid SourceId,Guid RequestId,Custody Custody,Guid CategoryId,long AmountCentavos,string Description,string EvidenceReference,Guid? ScheduleRevisionId=null,DateOnly? ObligationBusinessDate=null,Guid? PreauthorizedApprovalId=null);
public sealed record DecideExpenseRequest(Guid SourceId,Guid RequestId,long ShiftVersion,Guid? ApprovalId,bool Approve,string Reason);
public sealed record WithdrawExpenseRequest(Guid SourceId,Guid RequestId,Custody Custody,string Reason);
public sealed record ExpenseCategoryRow(Guid CategoryId,string Name,bool Retired,bool HighRisk=false);
public sealed record PublishExpenseAllowance(Guid SourceId,Guid RevisionId,Guid CategoryId,string Scope,Guid? ExpectedRevisionId,long LimitCentavos,bool Enabled,string Reason);
public sealed record ExpenseAllowanceRow(Guid CategoryId,string Scope,Guid RevisionId,long LimitCentavos,bool Enabled,string Reason);
public sealed record PublishDailyExpenseSchedule(Guid SourceId,Guid RevisionId,Guid CategoryId,Guid? ExpectedRevisionId,long AmountCentavos,string Description,bool Enabled,string Reason,bool Preauthorized=false);
public sealed record DailyExpenseScheduleRow(Guid CategoryId,Guid RevisionId,long AmountCentavos,string Description,bool Enabled,string Reason,DateOnly? LastRequestedBusinessDate,bool Preauthorized=false);
public sealed record ExpenseRequestRow(Guid RequestId,Guid CategoryId,string Category,Guid ShiftId,long ShiftVersion,Guid RequestedBy,long AmountCentavos,string Description,string EvidenceReference,string MovementReason,string State,Guid? ApprovalId,Guid? JournalId,Guid? ScheduleRevisionId,DateOnly? ScheduledBusinessDate,Guid? CarriedFromRequestId,bool HandedOver);

public sealed partial class SalesTransactions
{
    private static void ExpenseRequestsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Expense requests require the development/qualification profile");
#endif
    }
    // Existing execution privilege is required even for submission. Distinct receipt operation names
    // keep request metadata separate from the original physical intent/completion protocol.
    private Task<MutationOutcome> RunExpense<T>(BranchScope scope,SalesRequest r,string permission,string operation,Guid resource,T command,Func<PlatformWork,Sql,CancellationToken,Task<object>> effect,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(scope.Feature!="sales"||scope.Action!=permission)throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new(operation,r.Key,Id(r.SourceId),Id(resource).ToString("D"),Digest(command)),async(w,t)=>{
            var result=await effect(w,new Sql(w,t),t);
            w.AppendAudit("sales."+operation,resource.ToString("D"),"Policy or request metadata; physical effects use original drawer authority",r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales."+operation,JsonSerializer.Serialize(new{resourceId=resource},Json),t);
            return JsonSerializer.Serialize(result,Json);
        },ct);
    }
    public Task<MutationOutcome> PublishExpenseCategoryAsync(BranchScope scope,SalesRequest r,ExpenseCategoryCommand c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","expense-category",c.CategoryId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.CategoryId,"Source-bound category required");
            var name=Bounded(c.Name,160);
            await s.Change("INSERT INTO sales_expense_category(branch_id,category_id,name,actor) VALUES(@b,@id,@name,@actor)",("id",c.CategoryId),("name",name),("actor",s.Actor));
            return new{c.CategoryId,name};
        },ct);
    public Task<MutationOutcome> RetireExpenseCategoryAsync(BranchScope scope,SalesRequest r,RetireExpenseCategory c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","retire-expense-category",c.CategoryId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId,"Source identity required");
            await s.Change("INSERT INTO sales_expense_category_retirement(branch_id,category_id,source_id,actor) VALUES(@b,@id,@source,@actor)",("id",Id(c.CategoryId)),("source",r.SourceId),("actor",s.Actor));
            return new{c.CategoryId,state="Retired"};
        },ct);
    public Task<MutationOutcome> PublishExpenseCategoryRiskAsync(BranchScope scope,SalesRequest r,PublishExpenseCategoryRisk c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","expense-category-risk",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId,"Source-bound category risk policy required");
            await s.One("SELECT category_id FROM sales_expense_category WHERE branch_id=@b AND category_id=@category",x=>x.GetGuid(0),("category",Id(c.CategoryId)));
            var prior=await s.Read("SELECT revision_id FROM sales_expense_category_policy p WHERE p.branch_id=@b AND p.category_id=@category AND NOT EXISTS(SELECT 1 FROM sales_expense_category_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("category",c.CategoryId));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Category risk policy revision changed");
            await s.Change("INSERT INTO sales_expense_category_policy(branch_id,revision_id,prior_revision_id,category_id,high_risk,reason,actor) VALUES(@b,@rev,@prior,@category,@risk,@reason,@actor)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("category",c.CategoryId),("risk",c.HighRisk),("reason",Bounded(c.Reason,160)),("actor",s.Actor));
            return new{c.RevisionId,c.CategoryId,c.HighRisk};
        },ct);
    public Task<List<ExpenseCategoryRiskRow>> ExpenseCategoryRisksAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.category_id,p.revision_id,p.high_risk,p.reason FROM sales_expense_category_policy p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_expense_category_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.category_id",
            x=>new ExpenseCategoryRiskRow(x.GetGuid(0),x.GetGuid(1),x.GetBoolean(2),x.GetString(3)));
    }
    private static async Task<bool> IsHighRiskCategory(Sql s,Guid categoryId)
    {
        var rows=await s.Read("SELECT p.high_risk FROM sales_expense_category_policy p WHERE p.branch_id=@b AND p.category_id=@category AND NOT EXISTS(SELECT 1 FROM sales_expense_category_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
            x=>x.GetBoolean(0),("category",categoryId));
        return rows.Count==1&&rows[0];
    }
    public Task<MutationOutcome> PublishExpenseAllowanceAsync(BranchScope scope,SalesRequest r,PublishExpenseAllowance c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","expense-allowance",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId&&c.LimitCentavos>0&&c.Scope is "Daily" or "Shift" or "Transaction","Valid source-bound positive allowance required");
            var prior=await s.Read("SELECT revision_id FROM sales_expense_allowance p WHERE branch_id=@b AND category_id=@category AND scope=@scope AND NOT EXISTS(SELECT 1 FROM sales_expense_allowance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("category",Id(c.CategoryId)),("scope",c.Scope));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Allowance revision changed");
            await s.Change("INSERT INTO sales_expense_allowance(branch_id,revision_id,prior_revision_id,category_id,scope,limit_centavos,enabled,reason,actor) VALUES(@b,@rev,@prior,@category,@scope,@limit,@enabled,@reason,@actor)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("category",c.CategoryId),("scope",c.Scope),("limit",c.LimitCentavos),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor));
            return new{c.RevisionId,c.CategoryId,c.Scope};
        },ct);
    public Task<List<ExpenseAllowanceRow>> ExpenseAllowancesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("SELECT p.category_id,p.scope,p.revision_id,p.limit_centavos,p.enabled,p.reason FROM sales_expense_allowance p WHERE p.branch_id=@b AND NOT EXISTS(SELECT 1 FROM sales_expense_allowance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id) ORDER BY p.category_id,p.scope",
            x=>new ExpenseAllowanceRow(x.GetGuid(0),x.GetString(1),x.GetGuid(2),x.GetInt64(3),x.GetBoolean(4),x.GetString(5)));
    }
    public Task<MutationOutcome> PublishDailyExpenseScheduleAsync(BranchScope scope,SalesRequest r,PublishDailyExpenseSchedule c,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","daily-expense-schedule",c.RevisionId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==c.RevisionId&&c.AmountCentavos>0,"Source-bound positive daily expense required");
            if(c.Preauthorized)Must(!await IsHighRiskCategory(s,Id(c.CategoryId)),"High-risk expense categories cannot be preauthorized");
            var prior=await s.Read("SELECT revision_id FROM sales_daily_expense_schedule p WHERE branch_id=@b AND category_id=@category AND NOT EXISTS(SELECT 1 FROM sales_daily_expense_schedule n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",x=>x.GetGuid(0),("category",Id(c.CategoryId)));
            Must(prior.Count<=1&&(prior.Count==0?null:(Guid?)prior[0])==c.ExpectedRevisionId,"Daily expense schedule revision changed");
            await s.Change("INSERT INTO sales_daily_expense_schedule(branch_id,revision_id,prior_revision_id,category_id,description,amount_centavos,enabled,reason,actor,preauthorized,actor_session_id) VALUES(@b,@rev,@prior,@category,@description,@amount,@enabled,@reason,@actor,@preauth,@session)",
                ("rev",c.RevisionId),("prior",c.ExpectedRevisionId),("category",c.CategoryId),("description",Bounded(c.Description,160)),("amount",c.AmountCentavos),("enabled",c.Enabled),("reason",Bounded(c.Reason,160)),("actor",s.Actor),("preauth",c.Preauthorized),("session",c.Preauthorized?(object)s.Session:DBNull.Value));
            return new{c.RevisionId,c.CategoryId,c.Preauthorized};
        },ct);
    public Task<List<DailyExpenseScheduleRow>> DailyExpenseSchedulesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT p.category_id,p.revision_id,p.amount_centavos,p.description,p.enabled,p.reason,
              (SELECT max(r.scheduled_business_date) FROM sales_expense_request r WHERE r.branch_id=p.branch_id AND r.category_id=p.category_id AND r.schedule_revision_id IS NOT NULL
                AND NOT EXISTS(SELECT 1 FROM sales_daily_expense_handover h WHERE h.branch_id=r.branch_id AND h.request_id=r.request_id)
                AND NOT EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn'))),
              p.preauthorized
            FROM sales_daily_expense_schedule p WHERE p.branch_id=@b
              AND NOT EXISTS(SELECT 1 FROM sales_daily_expense_schedule n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            ORDER BY p.category_id
            """,x=>new DailyExpenseScheduleRow(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetString(3),x.GetBoolean(4),x.GetString(5),x.IsDBNull(6)?null:DateOnly.FromDateTime(x.GetDateTime(6)),x.GetBoolean(7)));
    }
    public Task<MutationOutcome> SubmitExpenseRequestAsync(BranchScope scope,SalesRequest r,SubmitExpenseRequest c,CancellationToken ct=default)=>
        RunExpense(scope,r,"drawer-operation-complete","expense-request",c.RequestId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId&&c.AmountCentavos>0,"Source and positive amount required");
            var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);
            Guid? carriedFrom=null;
            (Guid Revision,long Amount,string Description,bool Preauthorized,Guid Actor,Guid? Session)? activeSchedule=null;
            Must(c.ScheduleRevisionId.HasValue||!c.ObligationBusinessDate.HasValue,"Obligation date requires a scheduled expense");
            Must(c.ScheduleRevisionId.HasValue||!c.PreauthorizedApprovalId.HasValue,"Preauthorized approval requires an enabled preauthorized daily schedule");
            var obligationDay=c.ObligationBusinessDate??sh.Day;
            if(c.ScheduleRevisionId.HasValue)
            {
                Must(obligationDay!=DateOnly.MinValue&&obligationDay<=sh.Day,"Past or current obligation business date required");
                var schedule=await s.One("SELECT revision_id,amount_centavos,description,preauthorized,actor,actor_session_id FROM sales_daily_expense_schedule p WHERE p.branch_id=@b AND p.category_id=@category AND p.revision_id=@revision AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_daily_expense_schedule n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
                    x=>(Revision:x.GetGuid(0),Amount:x.GetInt64(1),Description:x.GetString(2),Preauthorized:x.GetBoolean(3),Actor:x.GetGuid(4),Session:x.IsDBNull(5)?(Guid?)null:x.GetGuid(5)),("category",Id(c.CategoryId)),("revision",Id(c.ScheduleRevisionId.Value)));
                Must(schedule.Amount==c.AmountCentavos&&schedule.Description==c.Description,"Exact current daily schedule amount and description required");
                activeSchedule=schedule;
                var heads=await s.Read("""
                    SELECT r.request_id,r.amount_centavos,r.description FROM sales_expense_request r WHERE r.branch_id=@b AND r.category_id=@category AND r.scheduled_business_date=@day
                      AND r.schedule_revision_id IS NOT NULL
                      AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
                    """,x=>(Id:x.GetGuid(0),Amount:x.GetInt64(1),Description:x.GetString(2)),("category",c.CategoryId),("day",obligationDay));
                Must(heads.Count<=1,"Ambiguous daily expense obligation");
                if(heads.Count==1)
                {
                    var prior=heads[0];
                    var state=await s.One("""
                        SELECT EXISTS(SELECT 1 FROM sales_daily_expense_handover h JOIN sales_shift sh ON sh.branch_id=h.branch_id AND sh.shift_id=h.shift_id
                          WHERE h.branch_id=@b AND h.request_id=@id AND sh.state='Closed'),
                          EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=@b AND d.request_id=@id AND d.kind IN ('Rejected','Withdrawn')),
                          EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=@b AND o.operation_id=@id)
                        """,x=>(HandedOver:x.GetBoolean(0),Terminal:x.GetBoolean(1),Physical:x.GetBoolean(2)),("id",prior.Id));
                    Must(!state.Physical&&(state.HandedOver||state.Terminal),"Daily expense is active, executed or physically unresolved");
                    Must(obligationDay==sh.Day||state.HandedOver,"Past-day obligation requires an explicit prior-shift handover");
                    if(state.HandedOver)Must(prior.Amount==c.AmountCentavos&&prior.Description==c.Description,"Carried obligation amount and description must stay exact");
                    carriedFrom=prior.Id;
                }
                else Must(obligationDay==sh.Day,"Past-day obligation requires an explicit prior-shift handover");
            }
            // PlatformTransactions holds the branch lock; allowance and spend reads share that transaction.
            var allowances=await s.Read("SELECT p.scope,p.limit_centavos,p.enabled FROM sales_expense_allowance p WHERE p.branch_id=@b AND p.category_id=@category AND NOT EXISTS(SELECT 1 FROM sales_expense_allowance n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",
                x=>(Scope:x.GetString(0),Limit:x.GetInt64(1),Enabled:x.GetBoolean(2)),("category",Id(c.CategoryId)));
            Must(allowances.All(x=>x.Enabled)&&allowances.Select(x=>x.Scope).Distinct().Count()==allowances.Count&&allowances.Any(x=>x.Scope=="Daily")&&allowances.Any(x=>x.Scope=="Shift"),"Daily and shift expense allowances must both be configured and enabled");
            foreach(var allowance in allowances)
            {
                if(allowance.Scope=="Transaction")
                {
                    Must(c.AmountCentavos<=allowance.Limit,"Transaction expense allowance exceeded");
                    continue;
                }
                var spent=await s.One("""
                    SELECT COALESCE(sum(r.amount_centavos),0)::bigint FROM sales_expense_request r
                    JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.shift_id
                    LEFT JOIN sales_expense_decision d ON d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn')
                    LEFT JOIN sales_drawer_operation o ON o.branch_id=r.branch_id AND o.operation_id=r.request_id
                    WHERE r.branch_id=@b AND r.category_id=@category AND sh.business_date=@day
                      AND (@scope='Daily' OR r.shift_id=@shift) AND d.request_id IS NULL AND (o.operation_id IS NULL OR o.state<>'Cancelled')
                      AND NOT EXISTS(SELECT 1 FROM sales_daily_expense_handover h WHERE h.branch_id=r.branch_id AND h.request_id=r.request_id)
                    """,x=>x.GetInt64(0),("category",c.CategoryId),("day",sh.Day),("scope",allowance.Scope),("shift",sh.Id));
                Must(spent<=allowance.Limit&&c.AmountCentavos<=allowance.Limit-spent,$"{allowance.Scope} expense allowance exceeded");
            }
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id) OR EXISTS(SELECT 1 FROM sales_approval_context WHERE branch_id=@b AND operation_id=@id)",x=>x.GetBoolean(0),("id",c.RequestId)),"Expense submission must precede approval and physical intent");
            var category=await s.One("SELECT c.name FROM sales_expense_category c LEFT JOIN sales_expense_category_retirement r USING(branch_id,category_id) WHERE c.branch_id=@b AND c.category_id=@id AND r.category_id IS NULL",x=>x.GetString(0),("id",Id(c.CategoryId)));
            var description=Bounded(c.Description,160);var evidence=Bounded(c.EvidenceReference,160);
            var reason=Reason(category+": "+description+" [ref: "+evidence+"]");
            await s.Change("INSERT INTO sales_expense_request(branch_id,request_id,category_id,shift_id,custody_epoch,terminal_id,requested_by,amount_centavos,description,evidence_reference,reason,schedule_revision_id,scheduled_business_date,carried_from_request_id) VALUES(@b,@id,@category,@shift,@epoch,@terminal,@actor,@amount,@description,@evidence,@reason,@revision,CAST(@scheduled_day AS date),@carried)",
                ("id",c.RequestId),("category",c.CategoryId),("shift",sh.Id),("epoch",sh.Epoch),("terminal",sh.Terminal),("actor",s.Actor),("amount",c.AmountCentavos),("description",description),("evidence",evidence),("reason",reason),("revision",c.ScheduleRevisionId),("scheduled_day",c.ScheduleRevisionId.HasValue?obligationDay.ToDateTime(TimeOnly.MinValue):DBNull.Value),("carried",carriedFrom));
            if(c.PreauthorizedApprovalId is Guid preauthApprovalId)
            {
                Id(preauthApprovalId);
                Must(activeSchedule is {Preauthorized:true,Session:Guid mgrSession} sched && sched.Actor!=s.Actor,"Independent preauthorized schedule required");
                Must(!await IsHighRiskCategory(s,c.CategoryId),"High-risk expense categories require live independent approval");
                var schedVal=activeSchedule!.Value;
                var mgrSessionId=schedVal.Session!.Value;
                var mgrScope=await access.RequireAsync(mgrSessionId,s.Branch,"sales","approve-cash-operation",t);
                if(mgrScope?.ActorId!=schedVal.Actor)throw new UnauthorizedAccessException("Preauthorizing manager authority expired or revoked; live approval required");
                await CheckTransfer(s,sh,"Expense",c.AmountCentavos);
                var digest=DrawerDigest(sh,c.RequestId,"Expense",c.AmountCentavos,reason);
                await s.Change("INSERT INTO sales_approval(branch_id,approval_id,shift_id,sale_id,action,request_digest,requested_by,approved_by,approved_session_id,expires_at) VALUES(@b,@id,@shift,NULL,'cash-operation',@digest,@requester,@manager,@session,now()+interval '10 minutes')",
                    ("id",preauthApprovalId),("shift",sh.Id),("digest",digest),("requester",sh.Cashier),("manager",schedVal.Actor),("session",mgrSessionId));
                await s.Change("INSERT INTO sales_approval_context(branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos) VALUES(@b,@id,@ver,@reason,@op,'Expense',@amt)",
                    ("id",preauthApprovalId),("ver",sh.Version),("reason",reason),("op",c.RequestId),("amt",c.AmountCentavos));
                await s.Change("INSERT INTO sales_expense_decision(branch_id,source_id,request_id,kind,approval_id,actor,reason) VALUES(@b,@source,@id,'Approved',@approval,@actor,@reason)",
                    ("source",preauthApprovalId),("id",c.RequestId),("approval",preauthApprovalId),("actor",schedVal.Actor),("reason","Preauthorized recurring schedule"));
                return new{c.RequestId,state="Approved",approvalId=preauthApprovalId,preauthorized=true};
            }
            return new{c.RequestId,state="Pending"};
        },ct);
    private sealed record Expense(Guid Shift,long Epoch,Guid Terminal,Guid Requester,long Amount,string Reason);
    private static Task<Expense> ExpenseBy(Sql s,Guid request)=>s.One("SELECT shift_id,custody_epoch,terminal_id,requested_by,amount_centavos,reason FROM sales_expense_request WHERE branch_id=@b AND request_id=@id",
        x=>new Expense(x.GetGuid(0),x.GetInt64(1),x.GetGuid(2),x.GetGuid(3),x.GetInt64(4),x.GetString(5)),("id",Id(request)));
    public Task<MutationOutcome> DecideExpenseRequestAsync(BranchScope scope,SalesRequest r,DecideExpenseRequest c,ApprovalContext approval,CancellationToken ct=default)=>
        RunExpense(scope,r,"approve-cash-operation","expense-decision",c.RequestId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId,"Source identity required");
            if(c.Approve!=c.ApprovalId.HasValue)throw new ArgumentException("Approval identity required only for approval");
            var request=await ExpenseBy(s,c.RequestId);var sh=await ShiftBy(s,request.Shift);
            Must(request.Requester!=s.Actor&&sh.Cashier==request.Requester&&sh.Epoch==request.Epoch&&sh.Terminal==request.Terminal&&sh.State=="Open"&&sh.Version==c.ShiftVersion,"Independent current custody decision required");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id) OR EXISTS(SELECT 1 FROM sales_expense_decision WHERE branch_id=@b AND request_id=@id AND kind IN ('Rejected','Withdrawn'))",x=>x.GetBoolean(0),("id",c.RequestId)),"Expense already terminal or in physical execution");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_expense_decision d JOIN sales_approval a USING(branch_id,approval_id) JOIN sales_approval_context c USING(branch_id,approval_id) JOIN sessions ses ON ses.\"Id\"=a.approved_session_id WHERE d.branch_id=@b AND d.request_id=@id AND a.expires_at>now() AND a.consumed_at IS NULL AND c.shift_version=@version AND NOT ses.\"Revoked\" AND ses.\"ExpiresAt\">now())",x=>x.GetBoolean(0),("id",c.RequestId),("version",sh.Version)),"Live approval already exists");
            if(c.Approve)
            {
                await ApproveDrawerOperationCore(s,new(sh.Id,sh.Version,c.RequestId,"Expense",request.Amount,Id(c.ApprovalId??Guid.Empty),request.Reason));
                approval.Pending=new(c.ApprovalId!.Value,sh.Id,sh.Version,request.Reason,c.RequestId,"Expense",request.Amount);
            }
            await s.Change("INSERT INTO sales_expense_decision(branch_id,source_id,request_id,kind,approval_id,actor,reason) VALUES(@b,@source,@id,@kind,@approval,@actor,@reason)",
                ("source",r.SourceId),("id",c.RequestId),("kind",c.Approve?"Approved":"Rejected"),("approval",c.Approve?c.ApprovalId:null),("actor",s.Actor),("reason",Bounded(c.Reason,160)));
            return new{c.RequestId,state=c.Approve?"Approved":"Rejected",approvalId=c.Approve?c.ApprovalId:null};
        },ct);
    public Task<MutationOutcome> WithdrawExpenseRequestAsync(BranchScope scope,SalesRequest r,WithdrawExpenseRequest c,CancellationToken ct=default)=>
        RunExpense(scope,r,"drawer-operation-complete","expense-withdrawal",c.RequestId,c,async(w,s,t)=>{
            Must(c.SourceId==r.SourceId,"Source identity required");var sh=await Own(s,c.Custody);var request=await ExpenseBy(s,c.RequestId);
            Must(request.Requester==s.Actor&&request.Shift==sh.Id&&request.Epoch==sh.Epoch&&request.Terminal==sh.Terminal,"Original request custody required");
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_expense_decision WHERE branch_id=@b AND request_id=@id) OR EXISTS(SELECT 1 FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id)",x=>x.GetBoolean(0),("id",c.RequestId)),"Only undecided requests may be withdrawn");
            await s.Change("INSERT INTO sales_expense_decision(branch_id,source_id,request_id,kind,approval_id,actor,reason) VALUES(@b,@source,@id,'Withdrawn',NULL,@actor,@reason)",("source",r.SourceId),("id",c.RequestId),("actor",s.Actor),("reason",Bounded(c.Reason,160)));
            return new{c.RequestId,state="Withdrawn"};
        },ct);
    private static async Task RequireExpenseRequestApproval(Sql s,Shift sh,Guid operation,Guid approval,string kind,long amount,string reason)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        if(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_expense_request WHERE branch_id=@b AND request_id=@id)",x=>x.GetBoolean(0),("id",operation)))return;
        var request=await ExpenseBy(s,operation);
        Must(kind=="Expense"&&request.Shift==sh.Id&&request.Epoch==sh.Epoch&&request.Terminal==sh.Terminal&&request.Requester==s.Actor&&request.Amount==amount&&request.Reason==reason,"Exact original expense request required");
        Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_expense_decision WHERE branch_id=@b AND request_id=@id AND kind='Approved' AND approval_id=@approval) AND NOT EXISTS(SELECT 1 FROM sales_expense_decision WHERE branch_id=@b AND request_id=@id AND kind IN ('Rejected','Withdrawn'))",x=>x.GetBoolean(0),("id",operation),("approval",approval)),"Expense request not approved for this intent");
#else
        await Task.CompletedTask;
#endif
    }
    public Task<List<ExpenseCategoryRow>> ExpenseCategoriesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("""
            SELECT c.category_id,c.name,r.category_id IS NOT NULL,COALESCE(cp.high_risk,false)
            FROM sales_expense_category c
            LEFT JOIN sales_expense_category_retirement r USING(branch_id,category_id)
            LEFT JOIN sales_expense_category_policy cp ON cp.branch_id=c.branch_id AND cp.category_id=c.category_id
              AND NOT EXISTS(SELECT 1 FROM sales_expense_category_policy n WHERE n.branch_id=cp.branch_id AND n.prior_revision_id=cp.revision_id)
            WHERE c.branch_id=@b ORDER BY c.name,c.category_id LIMIT @limit OFFSET @offset
            """,x=>new ExpenseCategoryRow(x.GetGuid(0),x.GetString(1),x.GetBoolean(2),x.GetBoolean(3)),("limit",limit),("offset",offset));
    }
    public Task<List<ExpenseRequestRow>> ExpenseRequestsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("""
            SELECT r.request_id,r.category_id,c.name,r.shift_id,sh.version,r.requested_by,r.amount_centavos,r.description,r.evidence_reference,r.reason,
              CASE WHEN o.state='Applied' THEN CASE WHEN j.journal_id IS NOT NULL THEN 'Executed' ELSE 'AccountingPending' END
                WHEN o.state='Pending' THEN 'PhysicalPending' WHEN o.state='Cancelled' THEN 'Cancelled'
                WHEN h.request_id IS NOT NULL THEN 'HandedOver'
                WHEN d.kind IN ('Rejected','Withdrawn') THEN d.kind WHEN d.kind='Approved' THEN
                    CASE WHEN a.expires_at>now() AND a.consumed_at IS NULL AND ac.shift_version=sh.version AND sh.state='Open' AND ses."Id" IS NOT NULL AND NOT ses."Revoked" AND ses."ExpiresAt">now() THEN 'Approved' ELSE 'ApprovalStale' END
                ELSE 'Pending' END,d.approval_id,j.journal_id,r.schedule_revision_id,r.scheduled_business_date,r.carried_from_request_id,h.request_id IS NOT NULL
            FROM sales_expense_request r JOIN sales_expense_category c ON c.branch_id=r.branch_id AND c.category_id=r.category_id
            JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.shift_id
            LEFT JOIN LATERAL (SELECT d.kind,d.approval_id FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id ORDER BY d.created_at DESC,d.source_id DESC LIMIT 1) d ON true
            LEFT JOIN sales_approval a ON a.branch_id=r.branch_id AND a.approval_id=d.approval_id
            LEFT JOIN sessions ses ON ses."Id"=a.approved_session_id
            LEFT JOIN sales_approval_context ac ON ac.branch_id=a.branch_id AND ac.approval_id=a.approval_id
            LEFT JOIN sales_drawer_operation o ON o.branch_id=r.branch_id AND o.operation_id=r.request_id
            LEFT JOIN erp_journal j ON j.branch_id=r.branch_id AND j.source_event_id=r.request_id AND j.subject_id=r.request_id AND j.posting_type='cash_expense'
            LEFT JOIN sales_daily_expense_handover h ON h.branch_id=r.branch_id AND h.request_id=r.request_id
            WHERE r.branch_id=@b AND (@manager OR r.requested_by=@actor)
            ORDER BY r.created_at DESC,r.request_id LIMIT @limit OFFSET @offset
            """,x=>new ExpenseRequestRow(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetGuid(3),x.GetInt64(4),x.GetGuid(5),x.GetInt64(6),x.GetString(7),x.GetString(8),x.GetString(9),x.GetString(10),x.IsDBNull(11)?null:x.GetGuid(11),x.IsDBNull(12)?null:x.GetGuid(12),x.IsDBNull(13)?null:x.GetGuid(13),x.IsDBNull(14)?null:DateOnly.FromDateTime(x.GetDateTime(14)),x.IsDBNull(15)?null:x.GetGuid(15),x.GetBoolean(16)),("manager",w.Scope.Action=="approve-cash-operation"),("actor",w.Scope.ActorId),("limit",limit),("offset",offset));
    }
}
