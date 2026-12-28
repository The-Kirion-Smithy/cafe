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
public sealed partial class PostgresErpTests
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
        public Guid Payable {get;}=Id();
        public Guid Receivable {get;}=Id();
        public Guid Supplier {get;}=Id();
        public Guid Customer {get;}=Id();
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
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"sales","approve-cash-operation"));
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","approve_finance"));
                db.Grants.Add(new(Id(),f.Actor,f.Branch,"erp","approve_finance"));
                db.Grants.Add(new(Id(),f.Actor,f.Branch,"erp","ar_originate"));
                db.Grants.Add(new(Id(),f.Actor,f.Branch,"sales","drawer-operation-complete"));
                db.Grants.Add(new(Id(),f.Actor,f.Branch,"sales","mixed-reversal-complete"));
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","approve_return"));
                db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","approve_purchase"));
                foreach(var action in new[]{"purchase_request","purchase_order","purchase_receive","ap_invoice","settle_document","approve_purchase","stock_read","stock_setup","stock_manage","catalog_read","catalog_write","party_read","party_write","procurement_read","finance_read","journal_read"})
                    db.Grants.Add(new(Id(),f.Actor,f.Branch,"erp",action));
                db.Grants.Add(new(Id(),f.Actor,f.Branch,"sales","menu_read"));
                db.Sessions.Add(new(f.Session,f.Actor,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
                db.Sessions.Add(new(f.ManagerSession,f.Manager,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
                foreach(var feature in new[]{"erp","sales"})
                {
                    db.Features.Add(new(f.Branch,feature,true));
                    db.Grants.Add(new(Id(),f.Actor,f.Branch,feature,"execute"));
                }
                await db.SaveChangesAsync();
                await f.Run("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)",("l",f.Key.LocationId),("i",f.Key.ItemId));
                foreach(var (account,code) in new[]{(f.Inventory,"inventory"),(f.ReceiptControl,"receipt-control"),(f.Cogs,"cogs"),(f.Cash,"cash"),(f.TenderControl,"tender-control"),(f.Payable,"ap"),(f.Receivable,"ar")})
                    await f.Run("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'synthetic')",("id",account),("code",code));
                foreach(var (kind,debit,credit) in new[]{("inventory_receipt",f.Inventory,f.ReceiptControl),("cost_of_goods",f.Cogs,f.Inventory),("tender_cash",f.Cash,f.TenderControl),("ap_invoice",f.ReceiptControl,f.Payable),("ap_payment",f.Payable,f.Cash),("ar_collection",f.Cash,f.Receivable)})
                    await f.Run("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,@kind,@d,@c,true)",("kind",kind),("d",debit),("c",credit));
                await f.Run("INSERT INTO erp_period(branch_id,period_id,start_date,end_date,locked,version) VALUES(@b,@id,DATE '2026-11-01',DATE '2026-11-30',false,0)",("id",Id()));
                await f.Run("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled) VALUES(@b,@d,@t,true)",("d",f.Drawer),("t",f.Terminal));
                await f.Run("INSERT INTO sales_shift(branch_id,shift_id,drawer_id,terminal_id,cashier_id,business_date,opened_at,version,custody_epoch,state,opening_centavos) VALUES(@b,@s,@d,@t,@a,DATE '2026-11-30',now(),1,1,'Open',0)",("s",f.Shift),("d",f.Drawer),("t",f.Terminal),("a",f.Actor));
                return f;
            }
            catch {await f.DisposeAsync();throw;}
        }
        public async Task<T> Tx<T>(string feature,Func<PlatformWork,CancellationToken,Task<T>> action,string permission="execute",Guid? session=null)
        {
            await using var db=Db();
            var access=new BranchAccess(db);
            var scope=await access.RequireAsync(session??Session,Branch,feature,permission,default) ?? throw new UnauthorizedAccessException();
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
        public async Task SeedParties()
        {
            await Run("INSERT INTO erp_party(branch_id,party_id,name,supplier,customer,active) VALUES(@b,@s,'Synthetic supplier',true,false,true),(@b,@c,'Synthetic customer',false,true,true)",("s",Supplier),("c",Customer));
        }
        public Task<ErpResult> Request(PurchaseRequest c)=>Tx("erp",(w,t)=>Service.CreateRequestAsync(w,c,t),"purchase_request");
        public Task<ErpResult> Approve(ApprovePurchaseRequest c,bool self=false)=>Tx("erp",(w,t)=>Service.ApproveRequestAsync(w,c,t),"approve_purchase",self?Session:ManagerSession);
        public Task<ErpResult> Order(CreatePurchaseOrder c)=>Tx("erp",(w,t)=>Service.CreateOrderAsync(w,c,t),"purchase_order");
        public Task<ErpResult> ReceivePo(ReceivePurchaseOrder c)=>Tx("erp",(w,t)=>Service.ReceiveOrderAsync(w,c,t),"purchase_receive");
        public Task<ErpResult> Invoice(MatchSupplierInvoice c)=>Tx("erp",(w,t)=>Service.MatchInvoiceAsync(w,c,t),"ap_invoice");
        public Task<ErpResult> Allocate(AllocateSettlement c)=>Tx("erp",(w,t)=>Service.AllocateAsync(w,c,t),"settle_document");
        // Only a synthetic existing AR opening document; no credit origination API is introduced.
        public Task<Guid> SeedExistingAr(long amount)=>Tx("erp",async(w,ct)=>{
            var doc=Id();var journal=Id();var source=Id();
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal(branch_id,journal_id,period_id,source_event_id,subject_id,posting_type,business_date,actor,created_at,reason) SELECT {Branch},{journal},period_id,{source},{doc},'ar_invoice',DATE '2026-11-30',{Actor},now(),'synthetic existing AR' FROM erp_period WHERE branch_id={Branch}",ct);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_journal_line(branch_id,journal_id,line_no,account_id,debit_centavos,credit_centavos) VALUES({Branch},{journal},1,{Receivable},{amount},0),({Branch},{journal},2,{TenderControl},0,{amount})",ct);
            await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO erp_open_document(branch_id,document_id,party_id,kind,principal_centavos,outstanding_centavos,version,source_id,journal_id,business_date,created_at) VALUES({Branch},{doc},{Customer},'AR',{amount},{amount},0,{source},{journal},DATE '2026-11-30',now())",ct);
            return doc;
        });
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
    public async Task Cash_reversal_requires_persisted_approval_and_current_manager_session()
    {
        await using var f=await Fixture.Create();
        var sale=Id();var tender=await f.Post(new(Id(),sale,TenderPosting.Cash,900,Day));
        var reversal=new ReverseTender(Id(),tender.JournalId!.Value,sale,900,Id(),f.Manager,"void",Day);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Reverse(reversal,false));
        await f.Run("UPDATE sessions SET \"Revoked\"=true WHERE \"Id\"=@id",("id",f.ManagerSession));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Reverse(reversal));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_approval WHERE branch_id=@b"));
        Assert.Equal(900m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
    }

    [Fact]
    public async Task Procurement_partial_receipts_invoice_matching_and_ap_reconcile()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var pr=new PurchaseRequest(Id(),Id(),f.Supplier,f.Key,3,110);
        await f.Request(pr);
        var po=new CreatePurchaseOrder(Id(),Id(),pr.RequestId,1,100);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Order(po));
        var approval=new ApprovePurchaseRequest(Id(),pr.RequestId,0);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Approve(approval,true));
        await f.Approve(approval);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Order(po with {AgreedTotalCentavos=111}));
        await f.Order(po);
        var first=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,1,0,0,Day);
        var last=new ReceivePurchaseOrder(Id(),Id(),po.OrderId,2,1,1,Day);
        Assert.Equal(33L,(await f.ReceivePo(first)).CostCentavos);
        Assert.Equal(67L,(await f.ReceivePo(last)).CostCentavos);
        Assert.Equal(67L,(await f.ReceivePo(last)).CostCentavos);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.ReceivePo(last with {SourceId=Id(),ReceiptId=Id(),ExpectedOrderVersion=2,ExpectedStockVersion=2}));
        var one=new MatchSupplierInvoice(Id(),Id(),first.ReceiptId,f.Supplier," rr-01 ",33,Day);
        var two=new MatchSupplierInvoice(Id(),Id(),last.ReceiptId,f.Supplier,"RR-02",67,Day);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Invoice(one with {SupplierId=f.Customer}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Invoice(one with {AmountCentavos=34}));
        var invoiced=await f.Invoice(one);
        Assert.Equal(invoiced.JournalId,(await f.Invoice(one with {SupplierReference="RR-01"})).JournalId);
        var duplicate=await Assert.ThrowsAsync<PostgresException>(()=>f.Invoice(two with {SupplierReference="rr-01"}));
        Assert.Equal("23505",duplicate.SqlState);
        await f.Invoice(two);
        var pay=new AllocateSettlement(Id(),Id(),two.InvoiceId,f.Supplier,SettlementKind.PayablePayment,40,0,Day);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Allocate(pay with {PartyId=f.Customer}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Allocate(pay with {AmountCentavos=68}));
        await f.Allocate(pay);
        await f.Allocate(pay with {SourceId=Id(),AllocationId=Id(),AmountCentavos=27,ExpectedVersion=1});
        Assert.Equal(3m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(100L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(100m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Inventory)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.ReceiptControl)));
        Assert.Equal(-33m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Payable)));
        Assert.Equal(33m,await f.Scalar<decimal>("SELECT sum(outstanding_centavos) FROM erp_open_document WHERE branch_id=@b AND kind='AP'"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_receiving_report WHERE branch_id=@b"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_supplier_invoice WHERE branch_id=@b"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_settlement_allocation WHERE branch_id=@b"));
        var invoices=await f.Tx("erp",(w,t)=>f.Service.InvoicesAsync(w,50,0,t),"finance_read");
        var paidInvoice=Assert.Single(invoices,x=>x.InvoiceId==two.InvoiceId);
        Assert.Equal(last.ReceiptId,paidInvoice.ReceiptId);
        Assert.Equal("RR-02",paidInvoice.Reference);
        Assert.Equal(0L,paidInvoice.OutstandingCentavos);
        var immutable=await Assert.ThrowsAsync<PostgresException>(()=>f.Run("UPDATE erp_receiving_report SET cost_centavos=cost_centavos WHERE branch_id=@b"));
        Assert.Equal("P0001",immutable.SqlState);
    }

    [Fact]
    public async Task Existing_ar_concurrent_collection_and_control_account_budget()
    {
        await using var f=await Fixture.Create();await f.SeedParties();
        var doc=await f.SeedExistingAr(100);
        var allocation=new AllocateSettlement(Id(),Id(),doc,f.Customer,SettlementKind.ReceivableCollection,70,0,Day);
        await f.Run("UPDATE erp_posting_map SET credit_account_id=@account WHERE branch_id=@b AND posting_type='ar_collection'",("account",f.Inventory));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Allocate(allocation));
        await f.Run("UPDATE erp_posting_map SET credit_account_id=@account WHERE branch_id=@b AND posting_type='ar_collection'",("account",f.Receivable));
        async Task<bool> Attempt(AllocateSettlement c)
        {
            try{await f.Allocate(c);return true;}
            catch(InvalidOperationException){return false;}
            catch(PostgresException e) when(e.SqlState is "40001" or "23505" or "40P01"){return false;}
        }
        var results=await Task.WhenAll(Attempt(allocation),Attempt(allocation with {SourceId=Id(),AllocationId=Id()}));
        Assert.Single(results,x=>x);
        Assert.Equal(30L,await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id",("id",doc)));
        Assert.Equal(30m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Receivable)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_settlement_allocation WHERE branch_id=@b"));
        var inconsistent=await Assert.ThrowsAsync<PostgresException>(()=>f.Run("UPDATE erp_open_document SET outstanding_centavos=0,version=version+1 WHERE branch_id=@b AND document_id=@id",("id",doc)));
        Assert.Equal("P0001",inconsistent.SqlState);
        Assert.Equal(30L,await f.Scalar<long>("SELECT outstanding_centavos FROM erp_open_document WHERE branch_id=@b AND document_id=@id",("id",doc)));
    }

    [Fact]
    public async Task Persisted_catalog_revision_changes_do_not_rewrite_reserved_demand()
    {
        await using var f=await Fixture.Create();
        await f.Receive(new(Id(),f.Key,10,1000,0,Day));
        var variant=Id();var version=Id();
        await f.Run("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@b,@variant,@revision,'Synthetic packaged item',100,@location,@item,2,true)",
            ("variant",variant),("revision",version),("location",f.Key.LocationId),("item",f.Key.ItemId));
        var frozenUnits=await f.Scalar<decimal>("SELECT units_per_item FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND revision_id=@revision AND enabled",("id",variant),("revision",version));
        var reserve=new ReserveStock(Id(),Id(),version,new[]{new StockDemand(f.Key,frozenUnits,1)});
        await f.Reserve(reserve);
        await f.Run("UPDATE sales_catalog SET revision_id=@revision,units_per_item=9,enabled=false WHERE branch_id=@b AND variant_id=@id",("revision",Id()),("id",variant));
        Assert.Equal(version,await f.Scalar<Guid>("SELECT snapshot_id FROM erp_reservation_order WHERE branch_id=@b AND order_id=@id",("id",reserve.OrderId)));
        var prep=await f.Consume(new(Id(),reserve.OrderId,Day));
        Assert.Equal(200L,prep.CostCentavos);
        Assert.Equal(-2m,Assert.Single(prep.Effects).QuantityDelta);
        Assert.Equal(8m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(800L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Posting_and_period_close_serialize_with_no_late_journal()
    {
        await using var f=await Fixture.Create();
        var posted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var post=f.Tx("sales",async(w,ct)=>{
            var result=await f.Service.PostAsync(w,new(Id(),Id(),TenderPosting.Cash,250,Day),ct);
            posted.SetResult(true);
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
            return result;
        });
        Task? close=null;
        try
        {
            await posted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            close=f.Run("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        }
        finally {release.TrySetResult(true);}
        await post;
        if(close is null) throw new InvalidOperationException("Period close not started");
        await close.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await f.Scalar<bool>("SELECT locked FROM erp_period WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Post(new(Id(),Id(),TenderPosting.Cash,1,Day)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Owner_creates_named_stock_and_catalog_then_cashier_discovers_actual_menu()
    {
        await using var f=await Fixture.Create();
        var location=new SaveLocation(Id(),Id(),"Main bar",true,null);
        var item=new SaveItem(Id(),Id(),"Bottled water","each",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveLocationAsync(w,location,t),"stock_setup");
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item,t),"stock_setup");
        var stock=new CreateStockKey(Id(),new(location.LocationId,item.ItemId));
        await f.Tx("erp",(w,t)=>f.Service.CreateStockKeyAsync(w,stock,t),"stock_setup");
        await f.Tx("erp",(w,t)=>f.Service.CreateStockKeyAsync(w,stock,t),"stock_setup");
        await f.Receive(new(Id(),stock.Key,12,600,0,Day));
        var revision=Id();
        var variant=new SaveCatalogVariant(revision,Id(),null,revision,"Bottled water",2500,stock.Key,1,true);
        await f.Tx("erp",(w,t)=>f.Service.SaveCatalogAsync(w,variant,t),"catalog_write");
        var menu=await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read");
        var row=Assert.Single(menu);
        Assert.Equal(variant.VariantId,row.VariantId);
        Assert.Equal(2500L,row.UnitCentavos);
        Assert.True(row.Available);
        var balances=await f.Tx("erp",(w,t)=>f.Service.StockAsync(w,100,0,t),"stock_read");
        var created=Assert.Single(balances,x=>x.ItemId==item.ItemId);
        Assert.Equal(12m,created.Available);
        Assert.Equal(600L,created.ValueCentavos);
        var revision2=Id();
        await f.Tx("erp",(w,t)=>f.Service.SaveCatalogAsync(w,variant with{SourceId=revision2,RevisionId=revision2,ExpectedRevisionId=revision,Enabled=false},t),"catalog_write");
        Assert.Empty(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        var stale=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveCatalogAsync(w,variant with{SourceId=stale,RevisionId=stale,ExpectedRevisionId=revision},t),"catalog_write"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item with{SourceId=Id(),ExpectedVersion=0,Active=false},t),"stock_setup"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_catalog WHERE branch_id=@b"));
        Assert.Equal(revision2,await f.Scalar<Guid>("SELECT revision_id FROM sales_catalog WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Named_recipe_publication_is_exact_immutable_and_separate_from_sellable_menu()
    {
        await using var f=await Fixture.Create();
        var item=new SaveItem(Id(),Id(),"Coffee beans","g",true,null);
        await f.Tx("erp",(w,t)=>f.Service.SaveItemAsync(w,item,t),"stock_setup");
        var source=Id();
        var recipe=new PublishRecipe(source,Id(),source,"Coffee base",1,3,new[]{new RecipeIngredient(item.ItemId,1),new RecipeIngredient(item.ItemId,1),new RecipeIngredient(item.ItemId,1)});
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        await f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe,t),"catalog_write");
        var published=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.RecipesAsync(w,50,0,t),"catalog_read"));
        Assert.Equal(new RecipeIngredient(item.ItemId,3),Assert.Single(published.Ingredients));
        var bad=Id();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.PublishRecipeAsync(w,recipe with{SourceId=bad,VersionId=bad,Ingredients=new[]{new RecipeIngredient(item.ItemId,1)}},t),"catalog_write"));
        Assert.Empty(await f.Tx("sales",(w,t)=>f.Service.MenuAsync(w,50,0,t),"menu_read"));
        var denied=await Assert.ThrowsAsync<PostgresException>(()=>f.Run("UPDATE erp_recipe_version SET description='changed' WHERE branch_id=@b"));
        Assert.Equal("P0001",denied.SqlState);
    }

    [Fact]
    public async Task Party_edit_and_financial_projection_require_scope_and_preserve_history()
    {
        await using var f=await Fixture.Create();
        var create=new SaveParty(Id(),Id(),"Supplier A",true,false,true,null);
        await f.Tx("erp",(w,t)=>f.Service.SavePartyAsync(w,create,t),"party_write");
        var prior=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.PartiesAsync(w,50,0,t),"party_read"));
        var update=create with{SourceId=Id(),Name="Supplier renamed",Expected=prior};
        await f.Tx("erp",(w,t)=>f.Service.SavePartyAsync(w,update,t),"party_write");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SavePartyAsync(w,update with{SourceId=Id(),Name="Stale rename"},t),"party_write"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("sales",(w,t)=>f.Service.PartiesAsync(w,50,0,t)));
        var receipt=await f.Receive(new(Id(),f.Key,2,600,0,Day));
        var journals=await f.Tx("erp",(w,t)=>f.Service.JournalsAsync(w,50,0,t),"journal_read");
        Assert.Equal(receipt.JournalId,Assert.Single(journals).JournalId);
        var journal=await f.Tx("erp",(w,t)=>f.Service.JournalDetailAsync(w,receipt.JournalId!.Value,t),"journal_read");
        Assert.Equal(600L,journal.Lines.Sum(x=>x.DebitCentavos));
        Assert.Equal(600L,journal.Lines.Sum(x=>x.CreditCentavos));
        var accounts=await f.Tx("erp",(w,t)=>f.Service.AccountsAsync(w,50,0,t),"journal_read");
        Assert.Equal("inventory",Assert.Single(accounts,x=>x.AccountId==f.Inventory).Code);
        Assert.Empty(await f.Tx("erp",(w,t)=>f.Service.DocumentsAsync(w,50,0,t),"finance_read"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.JournalDetailAsync(w,Id(),t),"journal_read"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>f.Tx("erp",(w,t)=>f.Service.JournalsAsync(w,101,0,t),"journal_read"));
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
