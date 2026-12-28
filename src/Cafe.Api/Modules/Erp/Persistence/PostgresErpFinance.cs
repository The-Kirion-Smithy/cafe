using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private sealed record FinanceApproval(Guid Manager,Guid Session);
    private sealed record CreditPolicy(long Limit,long Version);
    private sealed record DrawerPosting(Guid Shift,Guid Approval,Guid Manager,Guid Session,string Kind,long Amount,string Reason,DateOnly BusinessDate,long Epoch,long ApprovalVersion,Guid Terminal,string Digest);
    private static string FinanceReason(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Trim().Length>500)throw new ArgumentException("Reason required (1–500 characters)");
        return value.Trim();
    }
    private static string FinanceReference(string value)
    {
        if(string.IsNullOrWhiteSpace(value))throw new ArgumentException("Reference required");
        var normalized=value.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(normalized.Length>128)throw new ArgumentException("Reference too long");
        return normalized;
    }
    private static long PositiveMoney(long amount)=>amount>0?amount:throw new ArgumentOutOfRangeException(nameof(amount));
    private static string ApprovalDigest<T>(Guid branch,Guid requester,string action,T command)
        =>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{branch,requester,action,command},Json)));

    private static async Task IssueFinanceApproval<T>(Sql s,PlatformWork w,Guid id,Guid requester,string action,T command)
    {
        Required(id);Required(requester);
        if(requester==s.Actor)throw new UnauthorizedAccessException("Independent finance approval required");
        await s.One("SELECT \"ActorId\" FROM branch_members WHERE \"BranchId\"=@branch AND \"ActorId\"=@requester AND \"Enabled\"",r=>r.GetGuid(0),("requester",requester));
        var digest=ApprovalDigest(s.Branch,requester,action,command);
        await s.Changed("INSERT INTO erp_finance_approval(branch_id,approval_id,action,requester_id,approved_by,approved_session_id,digest,expires_at,created_at) VALUES(@branch,@id,@action,@requester,@manager,@session,@digest,now()+interval '10 minutes',now())",
            ("id",id),("action",action),("requester",requester),("manager",s.Actor),("session",w.Scope.SessionId),("digest",digest));
    }
    private static async Task<FinanceApproval> ConsumeFinanceApproval<T>(Sql s,Guid id,string action,T command)
    {
        var digest=ApprovalDigest(s.Branch,s.Actor,action,command);
        var rows=await s.Read("SELECT approved_by,approved_session_id FROM erp_finance_approval WHERE branch_id=@branch AND approval_id=@id AND action=@action AND requester_id=@requester AND approved_by<>@requester AND digest=@digest AND consumed_at IS NULL AND expires_at>now() FOR UPDATE",
            r=>new FinanceApproval(r.GetGuid(0),r.GetGuid(1)),("id",id),("action",action),("requester",s.Actor),("digest",digest));
        if(rows.Count!=1)throw new UnauthorizedAccessException("Missing, stale or mismatched finance approval");
        var approval=rows[0];
        var current=await s.Access.RequireAsync(approval.Session,s.Branch,"erp","approve_finance",s.Token);
        if(current?.ActorId!=approval.Manager)throw new UnauthorizedAccessException("Finance approver access revoked");
        await s.Changed("UPDATE erp_finance_approval SET consumed_at=now() WHERE branch_id=@branch AND approval_id=@id AND consumed_at IS NULL",("id",id));
        return approval;
    }

    // Called AFTER Sales has recorded the physical movement and transitioned intent to Applied,
    // but BEFORE committing that transaction. Cannot backfill prior unposted custody history.
    public Task<ErpResult> PostDrawerFinanceAsync(PlatformWork w,PostDrawerFinance c,CancellationToken ct)
    {
        if(w.Scope.Feature!="sales"||w.Scope.Action!="drawer-operation-complete")throw new UnauthorizedAccessException();
        Required(c.OperationId);
        if(c.SourceId!=c.OperationId)throw new ArgumentException("Source must be the physical operation identity");
        return Execute(w,"drawer_finance",c.SourceId,c,async s=>{
            var rows=await s.Read("""
                SELECT d.shift_id,d.approval_id,a.approved_by,a.approved_session_id,d.kind,d.amount_centavos,d.reason,sh.business_date,d.custody_epoch,x.shift_version,d.terminal_id,a.request_digest
                FROM sales_drawer_operation d
                JOIN sales_shift sh ON sh.branch_id=d.branch_id AND sh.shift_id=d.shift_id
                JOIN sales_approval a ON a.branch_id=d.branch_id AND a.approval_id=d.approval_id
                JOIN sales_approval_context x ON x.branch_id=a.branch_id AND x.approval_id=a.approval_id
                JOIN sales_cash_movement m ON m.branch_id=d.branch_id AND m.source_id=d.operation_id
                WHERE d.branch_id=@branch AND d.operation_id=@id AND d.actor_id=@actor AND d.state='Applied'
                  AND d.xmin=pg_current_xact_id()::xid AND m.xmin=pg_current_xact_id()::xid
                  AND m.shift_id=d.shift_id AND m.actor_id=d.actor_id AND m.movement_type=d.kind
                  AND m.amount_centavos=d.amount_centavos AND m.reason=d.reason
                  AND m.direction=CASE WHEN d.kind='CashIn' THEN 1 ELSE -1 END
                  AND sh.cashier_id=d.actor_id AND sh.terminal_id=d.terminal_id AND sh.custody_epoch=d.custody_epoch
                  AND a.shift_id=d.shift_id AND a.sale_id IS NULL AND a.action='cash-operation'
                  AND a.requested_by=d.actor_id AND a.approved_by<>d.actor_id
                  AND x.operation_id=d.operation_id AND x.kind=d.kind AND x.amount_centavos=d.amount_centavos AND x.reason=d.reason
                  AND sh.version=x.shift_version+1 AND sh.state='Open'
                  AND a.consumed_at IS NOT NULL AND a.consumed_at<=a.expires_at
                FOR UPDATE OF d,sh,a
                """,r=>new DrawerPosting(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetGuid(3),r.GetString(4),r.GetInt64(5),r.GetString(6),Day(r,7),r.GetInt64(8),r.GetInt64(9),r.GetGuid(10),r.GetString(11)),("id",c.OperationId),("actor",s.Actor));
            if(rows.Count!=1)throw new InvalidOperationException("Applied current-transaction drawer movement required");
            var d=rows[0];
            // Exact W01 DrawerDigest property names and order, bound to immutable approval context.
            var expected=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{action="cash-operation",Id=d.Shift,Epoch=d.Epoch,Version=d.ApprovalVersion,Cashier=s.Actor,Terminal=d.Terminal,operation=c.OperationId,kind=d.Kind,amount=d.Amount,reason=d.Reason},Json)));
            if(!string.Equals(expected,d.Digest,StringComparison.Ordinal))throw new UnauthorizedAccessException("Drawer approval digest mismatch");
            var access=await s.Access.RequireAsync(d.Session,s.Branch,"sales","approve-cash-operation",ct);
            if(access?.ActorId!=d.Manager)throw new UnauthorizedAccessException("Drawer approver access revoked; recovery required");
            await RequireUnusedApproval(s,d.Approval);
            var kind=d.Kind switch{"CashIn"=>"drawer_cash_in","CashOut"=>"drawer_cash_out","Drop"=>"drawer_drop","Expense"=>"cash_expense",_=>throw new InvalidOperationException("Unsupported drawer accounting kind")};
            var map=await Mapped(s,kind);
            var drawer=await Mapped(s,"tender_cash");
            if((d.Kind=="CashIn"?map.Debit:map.Credit)!=drawer.Debit)
                throw new InvalidOperationException("Posting must use the original drawer control account");
            var journal=await Journal(s,c.SourceId,c.OperationId,kind,d.BusinessDate,Pair(map,d.Amount),null,d.Approval,d.Manager,d.Reason);
            return Document(journal);
        },ct);
    }

    private static OriginateReceivable NormalizeAr(OriginateReceivable c)
    {
        ArgumentNullException.ThrowIfNull(c);
        Required(c.SourceId);Required(c.DocumentId);Required(c.CustomerId);Required(c.ApprovalId);
        PositiveMoney(c.AmountCentavos);Version(c.ExpectedPolicyVersion);
        return c with{Reference=FinanceReference(c.Reference),Reason=FinanceReason(c.Reason)};
    }
    private static async Task<(Mapping Map,Guid? ExceptionId)> ValidateAr(Sql s,OriginateReceivable c,Guid requesterId)
    {
        await s.One("SELECT party_id FROM erp_party WHERE branch_id=@branch AND party_id=@customer AND customer AND active FOR SHARE",r=>r.GetGuid(0),("customer",c.CustomerId));
        var policy=await s.One("SELECT max_customer_outstanding_centavos,version FROM erp_credit_policy WHERE branch_id=@branch AND enabled AND length(trim(policy_reference))>0",
            r=>new CreditPolicy(r.GetInt64(0),r.GetInt64(1)));
        if(policy.Version!=c.ExpectedPolicyVersion)throw new InvalidOperationException("Credit policy changed");
        var outstanding=await s.One("SELECT COALESCE(sum(outstanding_centavos),0) FROM erp_open_document WHERE branch_id=@branch AND party_id=@customer AND kind='AR'",r=>r.GetDecimal(0),("customer",c.CustomerId));
        if(outstanding+c.AmountCentavos>policy.Limit)throw new InvalidOperationException("Approved customer credit limit exceeded");
        if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_credit_invoice WHERE branch_id=@branch AND customer_id=@customer AND normalized_reference=@reference)",r=>r.GetBoolean(0),("customer",c.CustomerId),("reference",c.Reference)))
            throw new InvalidOperationException("Duplicate credit document reference");
        var exceptionId=await CheckCustomerTermsAndOverdue(s,c.CustomerId,c.DocumentId,requesterId,c.AmountCentavos,c.BusinessDate);
        return (await Mapped(s,"ar_invoice"),exceptionId);
    }
    public Task<ErpResult> RequestReceivableAsync(PlatformWork w,RequestReceivable c,CancellationToken ct)
    {
        Scope(w,"ar_originate");c=c with{Command=NormalizeAr(c.Command)};
        if(c.SourceId==c.Command.SourceId||c.SourceId==c.Command.ApprovalId)throw new ArgumentException("Separate request source required");
        return Execute(w,"proc_ar_request",c.SourceId,c,async s=>{
            await ValidateAr(s,c.Command,s.Actor);
            var digest=ApprovalDigest(s.Branch,s.Actor,"ar_request",c.Command);
            await s.Changed("INSERT INTO erp_credit_request(branch_id,approval_id,document_id,requester_id,source_id,digest,command_json,created_at) VALUES(@branch,@approval,@doc,@actor,@source,@digest,@command,now())",
                ("approval",c.Command.ApprovalId),("doc",c.Command.DocumentId),("actor",s.Actor),("source",c.SourceId),("digest",digest),("command",JsonSerializer.Serialize(c.Command,Json)));
            return Document();
        },ct);
    }
    private static async Task RequireCreditRequest(Sql s,Guid requester,OriginateReceivable c)
    {
        var digest=ApprovalDigest(s.Branch,requester,"ar_request",c);
        var rows=await s.Read("SELECT approval_id FROM erp_credit_request WHERE branch_id=@branch AND approval_id=@approval AND document_id=@doc AND requester_id=@requester AND digest=@digest",
            r=>r.GetGuid(0),("approval",c.ApprovalId),("doc",c.DocumentId),("requester",requester),("digest",digest));
        if(rows.Count!=1)throw new UnauthorizedAccessException("Exact persisted credit request required");
    }
    public Task<List<CreditRequestRow>> CreditRequestsAsync(PlatformWork w,int limit,int offset,bool managerQueue,CancellationToken ct)
    {
        Scope(w,managerQueue?"approve_finance":"ar_originate");
        var s=new Sql(w,ct);
        var args=Page(limit,offset).Concat(new (string,object?)[]{("actor",s.Actor),("manager",managerQueue)}).ToArray();
        return s.Read("""
            SELECT q.requester_id,q.command_json,
              CASE WHEN i.document_id IS NOT NULL THEN 'originated' WHEN a.consumed_at IS NOT NULL THEN 'consumed'
                WHEN a.approval_id IS NULL THEN 'pending' WHEN a.expires_at<=now() THEN 'expired' ELSE 'approved' END,
              q.created_at,a.expires_at
            FROM erp_credit_request q
            LEFT JOIN erp_finance_approval a ON a.branch_id=q.branch_id AND a.approval_id=q.approval_id
            LEFT JOIN erp_credit_invoice i ON i.branch_id=q.branch_id AND i.document_id=q.document_id
            WHERE q.branch_id=@branch AND ((@manager AND q.requester_id<>@actor) OR (NOT @manager AND q.requester_id=@actor))
            ORDER BY q.created_at DESC,q.approval_id LIMIT @limit OFFSET @offset
            """,r=>new CreditRequestRow(r.GetGuid(0),JsonSerializer.Deserialize<OriginateReceivable>(r.GetString(1),Json)??throw new InvalidOperationException("Invalid stored credit request"),r.GetString(2),new DateTimeOffset(r.GetDateTime(3),TimeSpan.Zero),r.IsDBNull(4)?null:new DateTimeOffset(r.GetDateTime(4),TimeSpan.Zero)),args);
    }
    public async Task<CreditPolicyRow?> CreditPolicyAsync(PlatformWork w,CancellationToken ct)
    {
        Scope(w,"finance_read");
        var rows=await new Sql(w,ct).Read("SELECT enabled,max_customer_outstanding_centavos,version,policy_reference FROM erp_credit_policy WHERE branch_id=@branch",
            r=>new CreditPolicyRow(r.GetBoolean(0),r.GetInt64(1),r.GetInt64(2),r.GetString(3)));
        return rows.SingleOrDefault();
    }
    public Task<ErpResult> PublishCreditPolicyAsync(PlatformWork w,PublishCreditPolicy c,CancellationToken ct)
    {
        Scope(w,"approve_finance");
        var reference=(c.PolicyReference??"").Trim();
        if(reference.Length is <1 or >200)throw new ArgumentException("Policy reference must be 1 to 200 characters");
        if(c.MaxCustomerOutstandingCentavos<=0)throw new ArgumentException("Customer credit limit must be positive");
        c=c with{PolicyReference=reference};
        return Execute(w,"proc_credit_policy",c.SourceId,c,async s=>{
            var existing=await s.Read("SELECT version FROM erp_credit_policy WHERE branch_id=@branch FOR UPDATE",r=>r.GetInt64(0));
            long nextVersion;
            if(existing.Count==0)
            {
                if(c.ExpectedVersion is not (null or 0))throw new InvalidOperationException("Credit policy changed; refresh and retry");
                nextVersion=1;
                await s.Changed("INSERT INTO erp_credit_policy(branch_id,enabled,max_customer_outstanding_centavos,version,policy_reference,approved_by,approved_at) VALUES(@branch,@enabled,@limit,@version,@reference,@actor,clock_timestamp())",
                    ("enabled",c.Enabled),("limit",c.MaxCustomerOutstandingCentavos),("version",nextVersion),("reference",reference),("actor",s.Actor));
            }
            else
            {
                var currentVersion=existing[0];
                if(c.ExpectedVersion!=currentVersion)throw new InvalidOperationException("Credit policy changed; refresh and retry");
                nextVersion=currentVersion+1;
                await s.Changed("UPDATE erp_credit_policy SET enabled=@enabled,max_customer_outstanding_centavos=@limit,version=@version,policy_reference=@reference,approved_by=@actor,approved_at=clock_timestamp() WHERE branch_id=@branch",
                    ("enabled",c.Enabled),("limit",c.MaxCustomerOutstandingCentavos),("version",nextVersion),("reference",reference),("actor",s.Actor));
            }
            w.AppendAudit("erp_credit_policy",s.Branch.ToString("D"),c.SourceId.ToString("D"),$"credit-policy:v{nextVersion}:enabled={c.Enabled}:limit={c.MaxCustomerOutstandingCentavos}");
            return Document();
        },ct);
    }
    public Task<List<CreditInvoiceRow>> CreditInvoicesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");
        return new Sql(w,ct).Read("SELECT i.document_id,i.customer_id,i.normalized_reference,d.principal_centavos,d.outstanding_centavos,d.journal_id,i.policy_version,d.business_date FROM erp_credit_invoice i JOIN erp_open_document d ON d.branch_id=i.branch_id AND d.document_id=i.document_id WHERE i.branch_id=@branch ORDER BY d.created_at DESC,i.document_id LIMIT @limit OFFSET @offset",
            r=>new CreditInvoiceRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetGuid(5),r.GetInt64(6),Day(r,7)),Page(limit,offset));
    }

    public Task<ErpResult> ApproveReceivableAsync(PlatformWork w,ApproveReceivable c,CancellationToken ct)
    {
        Scope(w,"approve_finance");Required(c.RequesterId);
        c=c with{Command=NormalizeAr(c.Command)};
        return Execute(w,"proc_approve_ar",c.SourceId,c,async s=>{
            await RequireCreditRequest(s,c.RequesterId,c.Command);
            var (map,_)=await ValidateAr(s,c.Command,c.RequesterId);
            await IssueFinanceApproval(s,w,c.Command.ApprovalId,c.RequesterId,"ar_originate",new{Command=c.Command,Map=map});
            return Document();
        },ct);
    }
    public Task<ErpResult> OriginateReceivableAsync(PlatformWork w,OriginateReceivable c,CancellationToken ct)
    {
        Scope(w,"ar_originate");c=NormalizeAr(c);
        return Execute(w,"proc_ar_origin",c.SourceId,c,async s=>{
            await RequireCreditRequest(s,s.Actor,c);
            var (map,usedException)=await ValidateAr(s,c,s.Actor);
            var approval=await ConsumeFinanceApproval(s,c.ApprovalId,"ar_originate",new{Command=c,Map=map});
            await RequireUnusedApproval(s,c.ApprovalId);
            var journal=await Journal(s,c.SourceId,c.DocumentId,"ar_invoice",c.BusinessDate,Pair(map,c.AmountCentavos),null,c.ApprovalId,approval.Manager,c.Reason);
            await s.Changed("INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES(@branch,@id,@customer,'AR',@amount,@amount,0,@source,@journal,@day,now())",
                ("id",c.DocumentId),("customer",c.CustomerId),("amount",c.AmountCentavos),("source",c.SourceId),("journal",journal),("day",c.BusinessDate));
            await s.Changed("INSERT INTO erp_credit_invoice(branch_id,document_id,customer_id,normalized_reference,approval_id,policy_version,reason) VALUES(@branch,@id,@customer,@reference,@approval,@version,@reason)",
                ("id",c.DocumentId),("customer",c.CustomerId),("reference",c.Reference),("approval",c.ApprovalId),("version",c.ExpectedPolicyVersion),("reason",c.Reason));
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
            if(usedException is Guid exId)
                await s.Changed("INSERT INTO erp_overdue_exception_use(branch_id,exception_id,document_id,actor) VALUES(@branch,@ex,@doc,@actor)",
                    ("ex",exId),("doc",c.DocumentId),("actor",s.Actor));
#endif
            return Document(journal);
        },ct);
    }
}
