#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Cafe.Erp.Tests;

// Requires W04's actual migrated schema, not EnsureCreated or mocked storage.
// Each test uses a fresh PostgreSQL schema and authenticated synthetic branch.
public sealed class PostgresErpTests
{
    private static Guid Id()=>Guid.NewGuid();
    private static readonly DateOnly Day=new(2026,11,30);
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string root;
        private readonly string schema;
        private readonly string connection;
        public Guid Branch {get;}=Id();
        public Guid Actor {get;}=Id();
        public Guid Session {get;}=Id();
        public Guid Manager {get;}=Id();
        public Guid ManagerSession {get;}=Id();
        public Guid Drawer {get;}=Id();
        public Guid Terminal {get;}=Id();
        public Guid Shift {get;}=Id();
        public StockKey Key {get;}=new(Id(),Id());
        public Guid Inventory {get;}=Id();
        public Guid ReceiptControl {get;}=Id();
        public Guid Cogs {get;}=Id();
        public Guid Cash {get;}=Id();
        public Guid TenderControl {get;}=Id();
        public PostgresErpTransactions Service {get;}=new();
        private Fixture(string root)
        {
            this.root=root;
            schema="erp_test_"+Id().ToString("N");
            connection=new NpgsqlConnectionStringBuilder(root){SearchPath=schema+",public",Pooling=false}.ConnectionString;
        }
        public CafeDbContext Db()=>new(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(connection,o=>o.MigrationsHistoryTable("__EFMigrationsHistory",schema)).Options);
        public static async Task<Fixture> Create()
        {
            var f=new Fixture(Environment.GetEnvironmentVariable("CAFE_TEST_PG") ??
                throw new InvalidOperationException("Real PostgreSQL CAFE_TEST_PG required"));
            await using(var c=new NpgsqlConnection(f.root))
            {
                await c.OpenAsync();
                await using var cmd=new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA public; CREATE SCHEMA "+f.schema,c);
                await cmd.ExecuteNonQueryAsync();
            }
            try
            {
                await using var db=f.Db();
                await db.Database.MigrateAsync();
                db.Branches.Add(new(f.Branch));
                db.Members.Add(new(f.Branch,f.Actor,true));
                db.Members.Add(new(f.Branch,f.Manager,true));
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"sales","approve_void"));
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","approve_return"));
                db.Sessions.Add(new(f.Session,f.Actor,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
                db.Sessions.Add(new(f.ManagerSession,f.Manager,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
                foreach(var feature in new[]{"erp","sales"})
                {
                    db.Features.Add(new(f.Branch,feature,true));
                    db.Grants.Add(new(Id(),f.Actor,f.Branch,feature,"execute"));
                }
                await db.SaveChangesAsync();
                await f.Run("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)",("l",f.Key.LocationId),("i",f.Key.ItemId));
                foreach(var (account,code) in new[]{(f.Inventory,"inventory"),(f.ReceiptControl,"receipt-control"),(f.Cogs,"cogs"),(f.Cash,"cash"),(f.TenderControl,"tender-control")})
                    await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'synthetic')",("id",account),("code",code));
                foreach(var (kind,debit,credit) in new[]{("inventory_receipt",f.Inventory,f.ReceiptControl),("cost_of_goods",f.Cogs,f.Inventory),("tender_cash",f.Cash,f.TenderControl)})
                    await f.Run("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,@kind,@d,@c,true)",("kind",kind),("d",debit),("c",credit));
                await f.Run("INSERT INTO erp_period(branch_id,period_id,start_date,end_date,locked,version) VALUES(@b,@id,DATE '2026-11-01',DATE '2026-11-30',false,0)",("id",Id()));
                await f.Run("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled) VALUES(@b,@d,@t,true)",("d",f.Drawer),("t",f.Terminal));
                await f.Run("INSERT INTO sales_shift(branch_id,shift_id,drawer_id,terminal_id,cashier_id,business_date,opened_at,version,custody_epoch,state,opening_centavos) VALUES(@b,@s,@d,@t,@a,DATE '2026-11-30',now(),1,1,'Open',0)",("s",f.Shift),("d",f.Drawer),("t",f.Terminal),("a",f.Actor));
                return f;
            }
            catch {await f.DisposeAsync();throw;}
        }
        public async Task<T> Tx<T>(string feature,Func<PlatformWork,CancellationToken,Task<T>> action)
        {
            await using var db=Db();
            var access=new BranchAccess(db);
            var scope=await access.RequireAsync(Session,Branch,feature,"execute",default) ?? throw new UnauthorizedAccessException();
            return await new PlatformTransactions(db,access).ExecuteAsync(scope,action,default);
        }
        private NpgsqlCommand Command(NpgsqlConnection c,string sql,(string,object)[] args)
        {
            var cmd=new NpgsqlCommand(sql,c);cmd.Parameters.AddWithValue("b",Branch);
            foreach(var (k,v) in args)cmd.Parameters.AddWithValue(k,v);
            return cmd;
        }
        public async Task Run(string sql,params (string,object)[] args)
        {
            await using var c=new NpgsqlConnection(connection);await c.OpenAsync();
            await using var cmd=Command(c,sql,args);await cmd.ExecuteNonQueryAsync();
        }
        public async Task<T> Scalar<T>(string sql,params (string,object)[] args)
        {
            await using var c=new NpgsqlConnection(connection);await c.OpenAsync();
            await using var cmd=Command(c,sql,args);
            return (T)(await cmd.ExecuteScalarAsync() ?? throw new InvalidOperationException("No scalar"));
        }
        public Task<ErpResult> Receive(ReceiveStock c)=>Tx("erp",(w,ct)=>Service.ReceiveAsync(w,c,ct));
        public Task<ErpResult> Reserve(ReserveStock c)=>Tx("sales",(w,ct)=>Service.ReserveAsync(w,c,ct));
        public Task<ErpResult> Consume(FinishReservation c)=>Tx("sales",(w,ct)=>Service.ConsumeAsync(w,c,ct));
        public Task<ErpResult> Release(FinishReservation c)=>Tx("sales",(w,ct)=>Service.ReleaseAsync(w,c,ct));
        public Task<ErpResult> Post(PostTender c)=>Tx("sales",(w,ct)=>Service.PostAsync(w,c,ct));
        // Synthetic relational approval fixture, not a substitute for the Sales approval workflow.
        // Seed a valid scoped approval only for the fixture manager; consume in the caller transaction.
        public Task<ErpResult> Reverse(ReverseTender c,bool prepareApproval=true)=>Tx("sales",async(w,ct)=>{
            if(prepareApproval && c.ApproverId==Manager)
            {
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot) VALUES({Branch},{c.SaleId},{Shift},'Confirmed',1,'{{}}'::jsonb) ON CONFLICT DO NOTHING",ct);
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_approval(branch_id,approval_id,shift_id,sale_id,action,request_digest,requested_by,approved_by,approved_session_id,expires_at) VALUES({Branch},{c.ApprovalId},{Shift},{c.SaleId},'void',repeat('a',64),{Actor},{Manager},{ManagerSession},now()+interval '10 minutes') ON CONFLICT DO NOTHING",ct);
                await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_approval SET consumed_at=now() WHERE branch_id={Branch} AND approval_id={c.ApprovalId} AND consumed_at IS NULL",ct);
            }
            return await Service.ReverseAsync(w,c,ct);
        });
        public Task<ErpResult> Return(ReturnStock c)=>Tx("erp",(w,ct)=>Service.ReturnAsync(w,c,ct));
        public ReserveStock Demand(decimal q,long version)=>new(Id(),Id(),Id(),new[]{new StockDemand(Key,q,version)});
        public async ValueTask DisposeAsync()
        {
            await using var c=new NpgsqlConnection(root);await c.OpenAsync();
            await using var cmd=new NpgsqlCommand("DROP SCHEMA IF EXISTS "+schema+" CASCADE",c);await cmd.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task Receipt_reserve_tender_consume_return_and_reverse_reconcile()
    {
        await using var f=await Fixture.Create();
        var receipt=new ReceiveStock(Id(),f.Key,10,1000,0,Day);
        var first=await f.Receive(receipt);
        await f.Receive(new(Id(),f.Key,10,2000,1,Day));
        var reserve=f.Demand(3,2);await f.Reserve(reserve);
        var tender=await f.Post(new(Id(),reserve.OrderId,TenderPosting.Cash,5000,Day));
        var prep=new FinishReservation(Id(),reserve.OrderId,Day);
        var consumed=await f.Consume(prep);
        Assert.Equal(450L,consumed.CostCentavos);
        Assert.Equal(17m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2550L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(consumed.Effects[0],(await f.Consume(prep)).Effects[0]);
        await f.Return(new(Id(),consumed.Effects[0].MovementId,3,4,Id(),f.Manager,"physical return",Day));
        await f.Reverse(new(Id(),tender.JournalId!.Value,reserve.OrderId,5000,Id(),f.Manager,"full cash reversal",Day));
        Assert.Equal(first.Effects[0],(await f.Receive(receipt)).Effects[0]);
        Assert.Equal(20m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(3000L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(3000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Inventory)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id=@b GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) x"));
        Assert.Equal(7L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
        Assert.Equal(6L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(5L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Shortage_and_fault_roll_back_all_effects_and_receipt()
    {
        await using var f=await Fixture.Create();
        var receipt=new ReceiveStock(Id(),f.Key,2,200,0,Day);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx<int>("erp",async(w,ct)=>{
            await f.Service.ReceiveAsync(w,receipt,ct);
            await w.AppendEventAsync("test","{}",ct);
            throw new InvalidOperationException("synthetic post-effect fault");
        }));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Receive(receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reserve(f.Demand(3,1)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_reservation_order WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Source_conflict_closed_period_and_reversal_budget_refuse()
    {
        await using var f=await Fixture.Create();
        var receipt=new ReceiveStock(Id(),f.Key,3,300,0,Day);await f.Receive(receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Receive(receipt with {CostCentavos=301}));
        var sale=Id();var tender=await f.Post(new(Id(),sale,TenderPosting.Cash,600,Day));
        var rev=new ReverseTender(Id(),tender.JournalId!.Value,sale,599,Id(),f.Manager,"full only",Day);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reverse(rev));
        await f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reverse(rev with {ApprovedAmountCentavos=600}));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        await f.Run("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        var valid=rev with {ApprovedAmountCentavos=600};
        var posted=await f.Reverse(valid);
        Assert.Equal(posted.JournalId,(await f.Reverse(valid)).JournalId);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reverse(valid with {SourceId=Id(),ApprovalId=Id()}));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        await Assert.ThrowsAsync<PostgresException>(()=>f.Run("UPDATE erp_journal_line SET debit_centavos=debit_centavos WHERE branch_id=@b"));
        await Assert.ThrowsAsync<PostgresException>(()=>f.Run("INSERT INTO erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos) VALUES(@b,@j,99,@a,1,0)",("j",posted.JournalId!.Value),("a",f.Cash)));
    }

    [Fact]
    public async Task Concurrent_last_stock_and_consume_release_have_one_winner()
    {
        await using var f=await Fixture.Create();
        await f.Receive(new(Id(),f.Key,1,100,0,Day));
        var one=f.Demand(1,1);var two=f.Demand(1,1);
        static async Task<bool> Attempt(Func<Task<ErpResult>> operation)
        {
            try{await operation();return true;}
            catch(InvalidOperationException){return false;}
            catch(PostgresException e) when(e.SqlState is "40001" or "23505" or "40P01"){return false;}
        }
        var winners=await Task.WhenAll(Attempt(()=>f.Reserve(one)),Attempt(()=>f.Reserve(two)));
        Assert.Single(winners,x=>x);
        var order=winners[0]?one.OrderId:two.OrderId;
        var finish=await Task.WhenAll(Attempt(()=>f.Consume(new(Id(),order,Day))),Attempt(()=>f.Release(new(Id(),order,Day))));
        Assert.Single(finish,x=>x);
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(finish[0]?0m:1m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Historical_return_uses_original_cost_and_rejects_partial_or_second_return()
    {
        await using var f=await Fixture.Create();
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var reserve=f.Demand(2,1);await f.Reserve(reserve);
        var consumed=await f.Consume(new(Id(),reserve.OrderId,Day));
        Assert.Equal(200L,consumed.CostCentavos);
        await f.Receive(new(Id(),f.Key,2,1000,3,Day));
        var ret=new ReturnStock(Id(),consumed.Effects[0].MovementId,1,4,Id(),f.Manager,"return inspected",Day);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Return(ret));
        var full=ret with {ApprovedQuantity=2};
        var returned=await f.Return(full);
        Assert.Equal(200L,returned.CostCentavos);
        Assert.Equal(returned.Effects[0],(await f.Return(full)).Effects[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Return(full with {SourceId=Id(),ApprovalId=Id(),ExpectedVersion=5}));
        Assert.Equal(12m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2000L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(2000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Inventory)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b AND effect_kind='return'"));
    }

    [Fact]
    public async Task Concurrent_identical_source_converges_on_one_persisted_effect()
    {
        await using var f=await Fixture.Create();
        var command=new ReceiveStock(Id(),f.Key,1,99,0,Day);
        async Task<ErpResult> Attempt()
        {
            for(int n=0;;n++)
            {
                try{return await f.Receive(command);}
                catch(PostgresException e) when(n<3 && e.SqlState is ("40001" or "23505" or "40P01")) { }
            }
        }
        var results=await Task.WhenAll(Attempt(),Attempt());
        Assert.Equal(results[0].Effects[0],results[1].Effects[0]);
        Assert.Equal(results[0].JournalId,results[1].JournalId);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
        Assert.Equal(99L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Zero_value_movements_have_explicit_disposition_and_no_fabricated_journal()
    {
        await using var f=await Fixture.Create();
        var zero=new ReceiveStock(Id(),f.Key,1,0,0,Day);
        var free=await f.Receive(zero);
        Assert.Null(free.JournalId);
        Assert.Equal("zero_value_no_journal",free.PostingDisposition);
        Assert.Equal(free.Effects[0],(await f.Receive(zero)).Effects[0]);
        var order=f.Demand(1,1);await f.Reserve(order);
        var prep=await f.Consume(new(Id(),order.OrderId,Day));
        Assert.Null(prep.JournalId);
        var returned=await f.Return(new(Id(),prep.Effects[0].MovementId,1,3,Id(),f.Manager,"free return",Day));
        Assert.Equal("zero_value_no_journal",returned.PostingDisposition);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b AND reason LIKE 'zero_value_no_journal%' AND journal_id IS NULL"));
        await f.Receive(new(Id(),f.Key,5,3,4,Day));
        long sum=0;
        for(int n=0;n<6;n++)
        {
            var demand=f.Demand(1,5+n*2);await f.Reserve(demand);
            var issue=await f.Consume(new(Id(),demand.OrderId,Day));
            sum=checked(sum+issue.CostCentavos);
            if(issue.CostCentavos==0) Assert.Equal("zero_value_no_journal",issue.PostingDisposition);
        }
        Assert.Equal(3L,sum);
        Assert.Equal(0L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Inventory)));
    }

    [Fact]
    public async Task Quantity_overflow_and_canonical_reservation_replay_preserve_rows()
    {
        await using var f=await Fixture.Create();
        var receipt=new ReceiveStock(Id(),f.Key,StockRules.MaxQuantity,1,0,Day);
        await f.Receive(receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Receive(new(Id(),f.Key,0.000001m,1,1,Day)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>f.Receive(new(Id(),f.Key,0.0000001m,1,1,Day)));
        Assert.Equal(StockRules.MaxQuantity,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        var demand=new ReserveStock(Id(),Id(),Id(),new[]{new StockDemand(f.Key,1,1),new StockDemand(f.Key,2,1)});
        var first=await f.Reserve(demand);
        Assert.Equal(first.Effects[0],(await f.Reserve(demand with {Demand=new[]{new StockDemand(f.Key,3,1)}})).Effects[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reserve(demand with {SnapshotId=Id()}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reserve(demand with {SourceId=Id(),OrderId=Id(),Demand=new[]{new StockDemand(f.Key,1,1),new StockDemand(f.Key,2,2)}}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Release(new(demand.SourceId,demand.OrderId,Day)));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
        Assert.Equal(3m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Concurrent_full_reversal_and_unqualified_manager_are_refused()
    {
        await using var f=await Fixture.Create();
        var sale=Id();var original=await f.Post(new(Id(),sale,TenderPosting.Cash,500,Day));
        var request=new ReverseTender(Id(),original.JournalId!.Value,sale,500,Id(),Id(),"void",Day);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Reverse(request));
        var valid=request with {ApproverId=f.Manager};
        async Task<bool> Attempt(ReverseTender command)
        {
            try {await f.Reverse(command);return true;}
            catch(InvalidOperationException){return false;}
            catch(PostgresException e) when(e.SqlState is "40001" or "23505" or "40P01"){return false;}
        }
        var wins=await Task.WhenAll(Attempt(valid),Attempt(valid with {SourceId=Id(),ApprovalId=Id()}));
        Assert.Single(wins,x=>x);
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
    }

    [Fact]
    public async Task Explicit_service_snapshot_closes_without_phantom_stock_or_journal()
    {
        await using var f=await Fixture.Create();
        var order=new ReserveStock(Id(),Id(),Id(),Array.Empty<StockDemand>());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reserve(order));
        var service=order with {NoStockService=true};
        Assert.Empty((await f.Reserve(service)).Effects);
        var prep=new FinishReservation(Id(),order.OrderId,Day);
        Assert.Empty((await f.Consume(prep)).Effects);
        Assert.Empty((await f.Consume(prep)).Effects);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Release(new(Id(),order.OrderId,Day)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Wrong_branch_key_or_feature_and_allocated_stock_fail_closed()
    {
        await using var f=await Fixture.Create();
        await f.Receive(new(Id(),f.Key,5,500,0,Day));
        await f.Run("UPDATE erp_stock_balance SET allocated=4 WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Reserve(f.Demand(2,1)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Receive(new(Id(),new(Id(),Id()),1,100,0,Day)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("sales",(w,ct)=>f.Service.ReceiveAsync(w,new(Id(),f.Key,1,100,1,Day),ct)));
        await using var db=f.Db();
        Assert.Null(await new BranchAccess(db).RequireAsync(f.Session,Id(),"sales","execute",default));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_stock_movement WHERE branch_id=@b"));
    }
}
#endif
