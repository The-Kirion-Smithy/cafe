using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cafe.Api.Modules.Erp;

// No connection ownership, SaveChanges, transaction creation, commit or rollback.
// Every statement uses the actual caller-owned EF transaction.
public sealed partial class PostgresErpTransactions : IErpTransactions, IErpProcurement, IErpFinance
{
    private sealed record Balance(StockBalance Stock, decimal Allocated, long Version);
    private sealed record Reservation(StockKey Key, decimal Quantity);
    private sealed record Original(StockKey Key, decimal Quantity, long Cost, Guid? Journal, Guid Subject, Guid Source);
    private sealed record Mapping(Guid Debit, Guid Credit);
    private sealed record Header(string Kind, Guid Subject, Guid? Reversal);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyList<StockEffect> Empty = Array.Empty<StockEffect>();
    private static Guid Required(Guid value) => value == Guid.Empty ? throw new ArgumentException("Missing identity") : value;
    private static void Key(StockKey key) { ArgumentNullException.ThrowIfNull(key); Required(key.LocationId); Required(key.ItemId); }
    private static decimal Quantity(decimal value)
    {
        StockRules.Positive(value);
        return decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
    private static void Version(long value) { if (value < 0) throw new ArgumentOutOfRangeException(nameof(value)); }

    private sealed class Sql(PlatformWork work, CancellationToken ct)
    {
        public Guid Branch { get; } = Required(work.Scope.BranchId);
        public Guid Actor { get; } = Required(work.Scope.ActorId);
        public IBranchAccess Access { get; } = new BranchAccess(work.Db);
        public CancellationToken Token => ct;
        private DbCommand Command(string statement, (string Name, object? Value)[] args)
        {
            var transaction = work.Db.Database.CurrentTransaction ?? throw new InvalidOperationException("ERP requires caller transaction");
            var c = work.Db.Database.GetDbConnection().CreateCommand();
            c.Transaction = transaction.GetDbTransaction();
            c.CommandText = statement;
            foreach (var (name, value) in args.Prepend(("branch", (object?)Branch)))
            {
                var p = c.CreateParameter(); p.ParameterName = name;
                if (value is null) { p.DbType = DbType.Guid; p.Value = DBNull.Value; }
                else if (value is DateOnly day) { p.DbType = DbType.Date; p.Value = day.ToDateTime(TimeOnly.MinValue); }
                else p.Value = value;
                c.Parameters.Add(p);
            }
            return c;
        }
        public async Task<int> Run(string statement, params (string, object?)[] args)
        {
            await using var c = Command(statement, args);
            return await c.ExecuteNonQueryAsync(ct);
        }
        public async Task<List<T>> Read<T>(string statement, Func<DbDataReader,T> map, params (string, object?)[] args)
        {
            await using var c = Command(statement, args);
            await using var reader = await c.ExecuteReaderAsync(ct);
            var result = new List<T>();
            while (await reader.ReadAsync(ct)) result.Add(map(reader));
            return result;
        }
        public async Task<T> One<T>(string statement, Func<DbDataReader,T> map, params (string, object?)[] args)
        {
            var rows = await Read(statement, map, args);
            if (rows.Count != 1) throw new InvalidOperationException("Missing or ambiguous ERP resource");
            return rows[0];
        }
        public async Task Changed(string statement, params (string, object?)[] args)
        {
            if (await Run(statement,args) != 1) throw new InvalidOperationException("ERP version or state conflict");
        }
    }

    private static Task<ErpResult> Execute<T>(PlatformWork work, string operation, Guid source, T command,
        Func<Sql,Task<ErpResult>> action, CancellationToken ct)
        =>ExecuteResult(work,operation,source,command,action,r=>r.PostingDisposition,ct);

    private static async Task<TResult> ExecuteResult<T,TResult>(PlatformWork work,string operation,Guid source,T command,
        Func<Sql,Task<TResult>> action,Func<TResult,string> describe,CancellationToken ct) where TResult:class
    {
        Required(source); Required(work.Scope.SessionId);
        if (work.Scope.Feature != ((operation is "receive" or "return") || operation.StartsWith("proc_",StringComparison.Ordinal) ? "erp" : "sales")) throw new UnauthorizedAccessException();
        var sql = new Sql(work,ct);
        // W04 dispatch 03 locks the authoritative branch row before business work.
        // Reuse that row lock, not a competing advisory lock. Retry serializable conflicts outside.
        await sql.One("SELECT \"Id\" FROM branches WHERE \"Id\"=@branch FOR UPDATE",r=>r.GetGuid(0));
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { actor = sql.Actor, branch = sql.Branch, feature = work.Scope.Feature, action = work.Scope.Action, operation, command }, Json)));
        var prior = await sql.Read("SELECT operation,digest,result FROM erp_operation_receipt WHERE branch_id=@branch AND source_event_id=@source",
            x => (Operation:x.GetString(0), Digest:x.GetString(1), Result:x.GetString(2)),("source",source));
        if (prior.Count != 0)
        {
            if (prior.Count != 1 || prior[0].Operation != operation || prior[0].Digest != digest) throw new InvalidOperationException("ERP semantic replay conflict");
            return JsonSerializer.Deserialize<TResult>(prior[0].Result,Json) ?? throw new InvalidOperationException("Invalid ERP receipt");
        }
        var result = await action(sql);
        await sql.Changed("INSERT INTO erp_operation_receipt(branch_id,operation,source_event_id,digest,result,actor,created_at) VALUES(@branch,@op,@source,@digest,@result,@actor,now())",
            ("op",operation),("source",source),("digest",digest),("result",JsonSerializer.Serialize(result,Json)),("actor",sql.Actor));
        work.AppendAudit("erp."+operation,source.ToString(),"ERP "+describe(result)+"; caller transaction",source.ToString());
        // Caller emits the combined business outbox after all ERP effects; no standalone success event.
        return result;
    }

    private static Task<Balance> Load(Sql s, StockKey key) => s.One(
        "SELECT quantity,reserved,allocated,value_centavos,version FROM erp_stock_balance WHERE branch_id=@branch AND location_id=@location AND item_id=@item FOR UPDATE",
        r => new Balance(new(r.GetDecimal(0),r.GetDecimal(1),r.GetInt64(3)),r.GetDecimal(2),r.GetInt64(4)),
        ("location",key.LocationId),("item",key.ItemId));
    private static void Expect(Balance b,long expected)
    {
        Version(expected);
        if (b.Version != expected) throw new InvalidOperationException("Stock version conflict");
    }
    private static async Task<StockEffect> Move(Sql s, StockKey key, Balance old, StockBalance next, Guid source,
        string kind, Guid subject, Guid? original, Guid? journal, Guid? approval=null, Guid? approver=null, string reason="")
    {
        if (!StockRules.Representable(next.OnHand) || !StockRules.Representable(next.Reserved) || next.OnHand < old.Allocated + next.Reserved)
            throw new InvalidOperationException("Allocated stock or quantity bound violated");
        var version = checked(old.Version + 1);
        var effect = new StockEffect(Guid.NewGuid(),key,next.OnHand-old.Stock.OnHand,next.Reserved-old.Stock.Reserved,
            checked(next.ValueCentavos-old.Stock.ValueCentavos),version);
        if (effect.ValueDeltaCentavos != 0 && journal is null) throw new InvalidOperationException("Missing monetary journal");
        if (effect.ValueDeltaCentavos == 0) journal = null;
        string disposition = effect.PostingDisposition;
        // Preserve approved reason separately in the same immutable movement text.
        reason = disposition + (string.IsNullOrEmpty(reason) ? "" : ": " + reason);
        await s.Changed("UPDATE erp_stock_balance SET quantity=@q,reserved=@r,value_centavos=@v,version=@next WHERE branch_id=@branch AND location_id=@location AND item_id=@item AND version=@old",
            ("q",next.OnHand),("r",next.Reserved),("v",next.ValueCentavos),("next",version),("old",old.Version),("location",key.LocationId),("item",key.ItemId));
        await s.Changed("INSERT INTO erp_stock_movement(branch_id,movement_id,location_id,item_id,event_source,subject_id,effect_kind,quantity_delta,reserved_delta,value_delta_centavos,resulting_version,original_movement_id,journal_id,approval_id,approved_by,reason,actor,occurred_at) VALUES(@branch,@id,@location,@item,@source,@subject,@kind,@q,@r,@v,@version,@original,@journal,@approval,@approver,@reason,@actor,now())",
            ("id",effect.MovementId),("location",key.LocationId),("item",key.ItemId),("source",source),("subject",subject),("kind",kind),
            ("q",effect.QuantityDelta),("r",effect.ReservedDelta),("v",effect.ValueDeltaCentavos),("version",version),("original",original),("journal",journal),("approval",approval),("approver",approver),("reason",reason),("actor",s.Actor));
        return effect;
    }

    // The calling Sales/ERP approval workflow still binds the durable approval to the exact
    // operation, actor, expiry and payload. This check independently denies unqualified managers.
    private static async Task RequireUnusedApproval(Sql s,Guid approval)
    {
        var used=await s.One("SELECT EXISTS (SELECT 1 FROM erp_journal WHERE branch_id=@branch AND approval_id=@approval UNION ALL SELECT 1 FROM erp_stock_movement WHERE branch_id=@branch AND approval_id=@approval)",r=>r.GetBoolean(0),("approval",approval));
        if(used) throw new InvalidOperationException("Approval effect already consumed");
    }

    private static async Task RequireReturnApprover(Sql s,Guid approver,Guid approval)
    {
        // ERP return issuance remains gated pending W04's dedicated persisted approval registry.
        // Internal diagnostic work still requires a live manager session and effective grant.
        var named=await s.One("SELECT EXISTS (SELECT 1 FROM named_users WHERE \"Id\" IN (@actor,@manager))",r=>r.GetBoolean(0),("actor",s.Actor),("manager",approver));
        if(named) throw new UnauthorizedAccessException("Named stock return is disabled pending persisted ERP approval issuance");
        var sessions=await s.Read("SELECT \"Id\" FROM sessions WHERE \"ActorId\"=@actor AND NOT \"Revoked\" AND \"ExpiresAt\">now()",r=>r.GetGuid(0),("actor",approver));
        bool allowed=false;
        foreach(var session in sessions)
        {
            var scope=await s.Access.RequireAsync(session,s.Branch,"erp","approve_return",s.Token);
            if(scope?.ActorId==approver){allowed=true;break;}
        }
        if(!allowed) throw new UnauthorizedAccessException("Current scoped manager session and grant required");
        await RequireUnusedApproval(s,approval);
    }

    private static async Task RequireCashApproval(Sql s,ReverseTender command)
    {
        // W01 validates the complete request digest, custody and amount and consumes approval
        // immediately before calling ERP in this SAME transaction. Reject invented approval IDs,
        // stale prior-transaction consumption, wrong sale/requester/manager or revoked session.
        var rows=await s.Read("SELECT approved_session_id FROM sales_approval WHERE branch_id=@branch AND approval_id=@approval AND sale_id=@sale AND action='void' AND requested_by=@actor AND approved_by=@manager AND consumed_at=transaction_timestamp() AND xmin=pg_current_xact_id()::xid AND expires_at>transaction_timestamp() FOR UPDATE",
            r=>r.GetGuid(0),("approval",command.ApprovalId),("sale",command.SaleId),("actor",s.Actor),("manager",command.ApproverId));
        if(rows.Count!=1) throw new UnauthorizedAccessException("Same-transaction scoped cash approval required");
        var scope=await s.Access.RequireAsync(rows[0],s.Branch,"sales","approve_void",s.Token);
        if(scope?.ActorId!=command.ApproverId) throw new UnauthorizedAccessException("Manager session or effective grant revoked");
        await RequireUnusedApproval(s,command.ApprovalId);
    }

    private static Task<Mapping> Mapped(Sql s,string kind) => s.One(
        "SELECT debit_account_id,credit_account_id FROM erp_posting_map WHERE branch_id=@branch AND posting_type=@kind AND policy_approved FOR SHARE",
        r=>new Mapping(r.GetGuid(0),r.GetGuid(1)),("kind",kind));
    private static async Task<Guid> Journal(Sql s, Guid source, Guid subject, string kind, DateOnly date,
        IReadOnlyList<JournalLine> lines, Guid? original=null, Guid? approval=null, Guid? approver=null, string reason="")
    {
        var period = await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE",
            r=>r.GetGuid(0),("day",date));
        var frozen = JournalRules.Validate(lines,true);
        foreach (var account in frozen.Select(x=>x.AccountId).Distinct().OrderBy(x=>x))
            await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",account));
        var id=Guid.NewGuid();
        await s.Changed("INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at,reversal_of,approval_id,approved_by,reason) VALUES(@branch,@id,@period,@source,@subject,@kind,@day,@actor,now(),@original,@approval,@approver,@reason)",
            ("id",id),("period",period),("source",source),("subject",subject),("kind",kind),("day",date),("actor",s.Actor),("original",original),("approval",approval),("approver",approver),("reason",reason));
        int n=0;
        foreach(var line in frozen)
            await s.Changed("INSERT INTO erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos) VALUES(@branch,@id,@n,@account,@debit,@credit)",
                ("id",id),("n",++n),("account",line.AccountId),("debit",line.DebitCentavos),("credit",line.CreditCentavos));
        return id;
    }
    private static IReadOnlyList<JournalLine> Pair(Mapping map,long amount)
    {
        if (map.Debit==map.Credit || amount<=0) throw new InvalidOperationException("Invalid posting mapping or amount");
        return new[] {new JournalLine(map.Debit,amount,0),new JournalLine(map.Credit,0,amount)};
    }
    private static async Task<Guid?> Automatic(Sql s,Guid source,Guid subject,string kind,DateOnly day,long amount)
    {
        var map=await Mapped(s,kind);
        if (amount==0)
        {
            await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE",r=>r.GetGuid(0),("day",day));
            foreach(var account in new[]{map.Debit,map.Credit}.OrderBy(x=>x))
                await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active FOR SHARE",r=>r.GetGuid(0),("id",account));
            return null;
        }
        return await Journal(s,source,subject,kind,day,Pair(map,amount));
    }
    private static Task<List<JournalLine>> Lines(Sql s,Guid journal) => s.Read(
        "SELECT account_id,debit_centavos,credit_centavos FROM erp_journal_line WHERE branch_id=@branch AND journal_id=@id ORDER BY line_no",
        r=>new JournalLine(r.GetGuid(0),r.GetInt64(1),r.GetInt64(2)),("id",journal));

    public Task<ErpResult> ReceiveAsync(PlatformWork work,ReceiveStock c,CancellationToken ct)
    {
        Key(c.Key); Version(c.ExpectedVersion); c=c with {Quantity=Quantity(c.Quantity)};
        if(c.CostCentavos<0) throw new ArgumentOutOfRangeException(nameof(c));
        return Execute(work,"receive",c.SourceId,c,async s=>{
            var b=await Load(s,c.Key); Expect(b,c.ExpectedVersion);
            var next=StockRules.Receive(b.Stock,c.Quantity,c.CostCentavos);
            var j=await Automatic(s,c.SourceId,c.SourceId,"inventory_receipt",c.BusinessDate,c.CostCentavos);
            return new(new[]{await Move(s,c.Key,b,next,c.SourceId,"receive",c.SourceId,null,j)},j,c.CostCentavos);
        },ct);
    }

    public Task<ErpResult> ReserveAsync(PlatformWork work,ReserveStock c,CancellationToken ct)
    {
        Required(c.OrderId); Required(c.SnapshotId);
        var demands=c.Demand.Select(x=>{Key(x.Key);Version(x.ExpectedVersion);return x with {Quantity=Quantity(x.Quantity)};})
            .GroupBy(x=>x.Key).Select(g=>{
                var versions=g.Select(x=>x.ExpectedVersion).Distinct().ToArray();
                if(versions.Length!=1) throw new InvalidOperationException("Conflicting expected versions for stock key");
                return new StockDemand(g.Key,Quantity(g.Sum(x=>x.Quantity)),versions[0]);
            }).OrderBy(x=>x.Key.LocationId).ThenBy(x=>x.Key.ItemId).ToArray();
        if((demands.Length==0)!=c.NoStockService) throw new InvalidOperationException("Frozen demand or explicit all-service snapshot required");
        c=c with {Demand=demands};
        return Execute(work,"reserve",c.SourceId,c,async s=>{
            var changes=new List<(StockDemand Demand,Balance Old,StockBalance Next)>();
            foreach(var d in demands)
            {
                var b=await Load(s,d.Key); Expect(b,d.ExpectedVersion);
                if(d.Quantity>b.Stock.OnHand-b.Stock.Reserved-b.Allocated) throw new InvalidOperationException("Insufficient unallocated stock");
                changes.Add((d,b,StockRules.Reserve(b.Stock,d.Quantity)));
            }
            await s.Changed("INSERT INTO erp_reservation_order(branch_id,order_id,snapshot_id,confirmation_source,state) VALUES(@branch,@order,@snapshot,@source,'reserved')",
                ("order",c.OrderId),("snapshot",c.SnapshotId),("source",c.SourceId));
            var effects=new List<StockEffect>();
            foreach(var (d,b,next) in changes)
            {
                await s.Changed("INSERT INTO erp_stock_reservation(branch_id,order_id,location_id,item_id,quantity,consumed,released) VALUES(@branch,@order,@location,@item,@q,0,0)",
                    ("order",c.OrderId),("location",d.Key.LocationId),("item",d.Key.ItemId),("q",d.Quantity));
                effects.Add(await Move(s,d.Key,b,next,c.SourceId,"reserve",c.OrderId,null,null));
            }
            return new(effects,null,0);
        },ct);
    }

    public Task<ErpResult> ConsumeAsync(PlatformWork w,FinishReservation c,CancellationToken ct)=>Finish(w,c,true,ct);
    public Task<ErpResult> ReleaseAsync(PlatformWork w,FinishReservation c,CancellationToken ct)=>Finish(w,c,false,ct);
    private static Task<ErpResult> Finish(PlatformWork w,FinishReservation c,bool consume,CancellationToken ct)
    {
        Required(c.OrderId);
        string kind=consume?"consume":"release";
        return Execute(w,kind,c.SourceId,c,async s=>{
            var reservation=await s.One("SELECT state,confirmation_source FROM erp_reservation_order WHERE branch_id=@branch AND order_id=@order FOR UPDATE",r=>(State:r.GetString(0),Source:r.GetGuid(1)),("order",c.OrderId));
            if(reservation.State!="reserved") throw new InvalidOperationException("Reservation already closed");
            var rows=await s.Read("SELECT location_id,item_id,quantity FROM erp_stock_reservation WHERE branch_id=@branch AND order_id=@order ORDER BY location_id,item_id FOR UPDATE",
                r=>new Reservation(new(r.GetGuid(0),r.GetGuid(1)),r.GetDecimal(2)),("order",c.OrderId));
            if(rows.Count==0)
            {
                var receipt=await s.One("SELECT result FROM erp_operation_receipt WHERE branch_id=@branch AND operation='reserve' AND source_event_id=@source",r=>r.GetString(0),("source",reservation.Source));
                var prior=JsonSerializer.Deserialize<ErpResult>(receipt,Json);
                if(prior is null || prior.Effects.Count!=0 || prior.JournalId is not null)
                    throw new InvalidOperationException("Missing reservation lines");
                await s.Changed("UPDATE erp_reservation_order SET state=@state WHERE branch_id=@branch AND order_id=@order AND state='reserved'",("state",consume?"consumed":"released"),("order",c.OrderId));
                return new(Empty,null,0);
            }
            var changes=new List<(Reservation Row,Balance Old,StockBalance Next,long Cost)>();
            long cost=0;
            foreach(var row in rows.OrderBy(x=>x.Key.LocationId).ThenBy(x=>x.Key.ItemId))
            {
                var b=await Load(s,row.Key);
                var result=consume?StockRules.ConsumeReserved(b.Stock,row.Quantity):new Consumption(StockRules.Release(b.Stock,row.Quantity),0);
                cost=checked(cost+result.CostCentavos); changes.Add((row,b,result.Balance,result.CostCentavos));
            }
            Guid? j=consume?await Automatic(s,c.SourceId,c.OrderId,"cost_of_goods",c.BusinessDate,cost):null;
            var effects=new List<StockEffect>();
            foreach(var (row,b,next,_) in changes)
            {
                await s.Changed("UPDATE erp_stock_reservation SET consumed=@consumed,released=@released WHERE branch_id=@branch AND order_id=@order AND location_id=@location AND item_id=@item AND consumed=0 AND released=0",
                    ("consumed",consume?row.Quantity:0m),("released",consume?0m:row.Quantity),("order",c.OrderId),("location",row.Key.LocationId),("item",row.Key.ItemId));
                effects.Add(await Move(s,row.Key,b,next,c.SourceId,kind,c.OrderId,null,j));
            }
            await s.Changed("UPDATE erp_reservation_order SET state=@state WHERE branch_id=@branch AND order_id=@order AND state='reserved'",("state",consume?"consumed":"released"),("order",c.OrderId));
            return new(effects,j,cost);
        },ct);
    }

    public Task<ErpResult> ReturnAsync(PlatformWork w,ReturnStock c,CancellationToken ct)
    {
        Required(c.OriginalMovementId);Version(c.ExpectedVersion);Required(c.ApprovalId);Required(c.ApproverId);
        if(c.ApproverId==w.Scope.ActorId || string.IsNullOrWhiteSpace(c.Reason)) throw new UnauthorizedAccessException("Independent return approval required");
        c=c with {ApprovedQuantity=Quantity(c.ApprovedQuantity),Reason=c.Reason.Trim()};
        return Execute(w,"return",c.SourceId,c,async s=>{
            await RequireReturnApprover(s,c.ApproverId,c.ApprovalId);
            var original=await s.One("SELECT location_id,item_id,-quantity_delta,-value_delta_centavos,journal_id,subject_id,event_source FROM erp_stock_movement WHERE branch_id=@branch AND movement_id=@id AND effect_kind='consume' FOR UPDATE",
                r=>new Original(new(r.GetGuid(0),r.GetGuid(1)),r.GetDecimal(2),r.GetInt64(3),r.IsDBNull(4)?null:r.GetGuid(4),r.GetGuid(5),r.GetGuid(6)),("id",c.OriginalMovementId));
            if(c.ApprovedQuantity!=original.Quantity) throw new InvalidOperationException("Only full original movement return enabled");
            if((await s.Read("SELECT movement_id FROM erp_stock_movement WHERE branch_id=@branch AND (original_movement_id=@id OR approval_id=@approval) AND effect_kind='return'",r=>r.GetGuid(0),("id",c.OriginalMovementId),("approval",c.ApprovalId))).Count!=0)
                throw new InvalidOperationException("Original movement already returned");
            var b=await Load(s,original.Key);Expect(b,c.ExpectedVersion);
            var next=StockRules.ReturnConsumed(b.Stock,original.Quantity,original.Cost);
            Guid? journal=null;
            if(original.Cost==0)
                await Automatic(s,c.SourceId,c.OriginalMovementId,"cost_of_goods",c.BusinessDate,0);
            if(original.Cost>0)
            {
                if(original.Journal is not Guid old) throw new InvalidOperationException("Missing original cost journal");
                var h=await s.One("SELECT posting_type,subject_id,source_event_id FROM erp_journal WHERE branch_id=@branch AND journal_id=@id FOR UPDATE",r=>(Kind:r.GetString(0),Subject:r.GetGuid(1),Source:r.GetGuid(2)),("id",old));
                if(h.Kind!="cost_of_goods" || h.Subject!=original.Subject || h.Source!=original.Source) throw new InvalidOperationException("Original cost journal lineage mismatch");
                var lines=await Lines(s,old);
                JournalRules.Validate(lines,true);
                if(lines.Count!=2 || lines.Sum(x=>x.DebitCentavos)<original.Cost) throw new InvalidOperationException("Invalid original cost mapping");
                var priorCost=await s.One("SELECT COALESCE(sum(r.value_delta_centavos),0) FROM erp_stock_movement r JOIN erp_stock_movement o ON o.branch_id=r.branch_id AND o.movement_id=r.original_movement_id WHERE r.branch_id=@branch AND r.effect_kind='return' AND o.journal_id=@id",r=>r.GetDecimal(0),("id",old));
                if(priorCost+original.Cost>lines.Sum(x=>x.DebitCentavos)) throw new InvalidOperationException("Historical journal return budget exceeded");
                var debit=lines.Single(x=>x.CreditCentavos>0).AccountId;
                var credit=lines.Single(x=>x.DebitCentavos>0).AccountId;
                journal=await Journal(s,c.SourceId,c.OriginalMovementId,"stock_return",c.BusinessDate,Pair(new(debit,credit),original.Cost));
            }
            return new(new[]{await Move(s,original.Key,b,next,c.SourceId,"return",c.OriginalMovementId,c.OriginalMovementId,journal,c.ApprovalId,c.ApproverId,c.Reason)},journal,original.Cost);
        },ct);
    }

    public Task<ErpResult> PostAsync(PlatformWork w,PostTender c,CancellationToken ct)
    {
        Required(c.SaleId);
        if(c.AmountCentavos<=0) throw new ArgumentOutOfRangeException(nameof(c));
        string kind=c.Kind switch {TenderPosting.Cash=>"tender_cash",TenderPosting.ManualClearing=>"tender_clearing",_=>throw new ArgumentOutOfRangeException(nameof(c))};
        return Execute(w,"post_tender",c.SourceId,c,async s=>new(Empty,
            await Journal(s,c.SourceId,c.SaleId,kind,c.BusinessDate,Pair(await Mapped(s,kind),c.AmountCentavos)),0),ct);
    }

    public Task<ErpResult> ReverseAsync(PlatformWork w,ReverseTender c,CancellationToken ct)
    {
        Required(c.OriginalJournalId);Required(c.SaleId);Required(c.ApprovalId);Required(c.ApproverId);
        if(c.ApprovedAmountCentavos<=0) throw new ArgumentOutOfRangeException(nameof(c));
        if(c.ApproverId==w.Scope.ActorId || string.IsNullOrWhiteSpace(c.Reason)) throw new UnauthorizedAccessException("Independent approval required");
        c=c with {Reason=c.Reason.Trim()};
        return Execute(w,"reverse_tender",c.SourceId,c,async s=>{
            await RequireCashApproval(s,c);
            var h=await s.One("SELECT posting_type,subject_id,reversal_of FROM erp_journal WHERE branch_id=@branch AND journal_id=@id FOR UPDATE",
                r=>new Header(r.GetString(0),r.GetGuid(1),r.IsDBNull(2)?null:r.GetGuid(2)),("id",c.OriginalJournalId));
            if(h.Kind!="tender_cash" || h.Reversal is not null || h.Subject!=c.SaleId) throw new InvalidOperationException("Only original cash tender full reversal enabled");
            if((await s.Read("SELECT journal_id FROM erp_journal WHERE branch_id=@branch AND (reversal_of=@id OR approval_id=@approval)",r=>r.GetGuid(0),("id",c.OriginalJournalId),("approval",c.ApprovalId))).Count!=0)
                throw new InvalidOperationException("Reversal or approval already used");
            var reversed=JournalRules.Reverse(await Lines(s,c.OriginalJournalId),true);
            if(reversed.Sum(x=>x.DebitCentavos)!=c.ApprovedAmountCentavos) throw new InvalidOperationException("Partial or mismatched reversal budget");
            var j=await Journal(s,c.SourceId,h.Subject,"tender_reversal",c.BusinessDate,reversed,c.OriginalJournalId,c.ApprovalId,c.ApproverId,c.Reason);
            return new(Empty,j,0);
        },ct);
    }
}
