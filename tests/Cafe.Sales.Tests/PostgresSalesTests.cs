#if SALES_PLATFORM
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Cafe.Sales.Tests;

// No mocks, EnsureCreated, or schema constructed by Sales. Missing W04 migration fails the fixture.
public sealed partial class PostgresSalesTests
{
    private static Guid Id()=>Guid.NewGuid();
    private static SalesRequest Request()=>new(Id(),Id().ToString("N"));
    private static SalesRequest RecoveryRequest(Guid id)=>new(id,Id().ToString("N"));
    // Independent oracle for the existing Web JSON SHA256 protocol; no production helper call.
    private static string CanonicalHash<T>(T value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value,new JsonSerializerOptions(JsonSerializerDefaults.Web))));
    private static T Read<T>(MutationOutcome o)=>JsonSerializer.Deserialize<T>(o.Json,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string root,name,cs;
        public string ConnectionString=>cs;
        public Guid ManagerSessionId=>ManagerSession;
        public Guid Branch{get;}=Id();
        public Guid Cashier{get;}=Id();
        public Guid Manager{get;}=Id();
        public Guid Kitchen{get;}=Id();
        public Guid RecoveryObserver{get;}=Id();
        public Guid ReplacementDriver{get;}=Id();
        private Guid ObserverSession{get;}=Id();
        private Guid ReplacementSession{get;}=Id();
        private Guid CashierSession{get;}=Id();
        private Guid ManagerSession{get;}=Id();
        private Guid KitchenSession{get;}=Id();
        public Guid Drawer{get;}=Id();
        public Guid Terminal{get;}=Id();
        public Guid Variant{get;}=Id();
        public Guid Revision{get;}=Id();
        public StockKey Stock{get;}=new(Id(),Id());
        public Guid Inventory{get;}=Id();
        public Guid ReceiptControl{get;}=Id();
        public Guid Cash{get;}=Id();
        public Guid TenderControl{get;}=Id();
        public Guid Cogs{get;}=Id();
        public Guid Clearing{get;}=Id();
        public Guid Treasury{get;}=Id();
        public Guid Expense{get;}=Id();
        public Guid ShiftId{get;}=Id();
        public Guid SaleId{get;}=Id();
        public Guid ExchangeId{get;}=Id();
        public DateOnly Day{get;}=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        private Fixture(string root)
        {
            this.root=root;name="sales_test_"+Id().ToString("N");
            cs=new NpgsqlConnectionStringBuilder(root){Database=name,Pooling=false}.ConnectionString;
        }
        private CafeDbContext Db()=>new(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(cs).Options);
        public static async Task<Fixture> Create()
        {
            var f=new Fixture(Environment.GetEnvironmentVariable("CAFE_TEST_PG")??throw new InvalidOperationException("Real PostgreSQL CAFE_TEST_PG required"));
            await using(var conn=new NpgsqlConnection(f.root))
            {
                await conn.OpenAsync();await using var cmd=new NpgsqlCommand("CREATE DATABASE "+f.name,conn);await cmd.ExecuteNonQueryAsync();
            }
            try
            {
                await using var db=f.Db();await db.Database.MigrateAsync();
                db.Branches.Add(new(f.Branch));
                foreach(var (actor,session,actions) in new[]{
                    (f.Cashier,f.CashierSession,new[]{"open","confirm","cash-intent","cash-complete","electronic-confirm","blind-view","count","close","fulfill","void-intent","void-complete","void-unpaid","exchange-cancel","confirm-cart","evidence-submit","drawer-operation-intent","drawer-operation-complete","mixed-reversal-intent","mixed-reversal-complete","confirm-delivery","booking-reserve","booking-revise","booking-cancel","delivery-custody-resolve"}),
                    (f.Manager,f.ManagerSession,new[]{"approve-close","close-review","approve_void","approve-exchange-cancel","evidence-resolve","approve-cash-operation","drawer-operation-cancel","physical-recovery-review","delivery-recover","delivery-rate-publish","delivery-rate-disable","delivery-assign","booking-resource-save","delivery-custody-approve"}),
                    (f.Kitchen,f.KitchenSession,new[]{"kitchen-ack","prepare","ready","delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"}),
                    (f.RecoveryObserver,f.ObserverSession,new[]{"delivery-custody-review","drawer-recovery-review"}),
                    (f.ReplacementDriver,f.ReplacementSession,new[]{"delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"})})
                {
                    db.Members.Add(new(f.Branch,actor,true));
                    db.Sessions.Add(new(session,actor,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
                    foreach(var action in actions)db.Grants.Add(new(Id(),actor,f.Branch,"sales",action));
                }
                db.Features.Add(new(f.Branch,"sales",true));db.Features.Add(new(f.Branch,"erp",true));db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","execute"));db.Grants.Add(new(Id(),f.Manager,f.Branch,"erp","approve_finance"));
                await db.SaveChangesAsync();
                await f.Sql("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled) VALUES(@b,@d,@t,true)",("d",f.Drawer),("t",f.Terminal));
                await f.Sql("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)",("l",f.Stock.LocationId),("i",f.Stock.ItemId));
                await f.Sql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@b,@v,@r,'Coffee',10000,@l,@i,1,true)",("v",f.Variant),("r",f.Revision),("l",f.Stock.LocationId),("i",f.Stock.ItemId));
                foreach(var (account,code) in new[]{(f.Inventory,"inventory"),(f.ReceiptControl,"receipt-control"),(f.Cash,"cash"),(f.TenderControl,"tender-control"),(f.Cogs,"cogs"),(f.Clearing,"clearing"),(f.Treasury,"treasury"),(f.Expense,"expense")})
                    await f.Sql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'synthetic')",("id",account),("code",code));
                foreach(var (kind,debit,credit) in new[]{("inventory_receipt",f.Inventory,f.ReceiptControl),("tender_cash",f.Cash,f.TenderControl),("cost_of_goods",f.Cogs,f.Inventory),("tender_clearing",f.Clearing,f.TenderControl),("drawer_cash_in",f.Cash,f.Treasury),("drawer_cash_out",f.Treasury,f.Cash),("drawer_drop",f.Treasury,f.Cash),("cash_expense",f.Expense,f.Cash)})
                    await f.Sql("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,@kind,@d,@c,true)",("kind",kind),("d",debit),("c",credit));
                await f.Sql("INSERT INTO erp_period(branch_id,period_id,start_date,end_date,locked,version) VALUES(@b,@id,@start,@end,false,0)",("id",Id()),("start",f.Day.AddDays(-1)),("end",f.Day.AddDays(1)));
                await using var stockDb=f.Db();var access=new BranchAccess(stockDb);
                var scope=await access.RequireAsync(f.ManagerSession,f.Branch,"erp","execute",default)??throw new UnauthorizedAccessException();
                await new PlatformTransactions(stockDb,access).ExecuteAsync(scope,(w,ct)=>new PostgresErpTransactions().ReceiveAsync(w,new ReceiveStock(Id(),f.Stock,10,1000,0,f.Day),ct),default);
                return f;
            }
            catch{await f.DisposeAsync();throw;}
        }
        public async Task<MutationOutcome> Call(string action,Func<SalesTransactions,BranchScope,Task<MutationOutcome>> call,Guid? actor=null,Guid? branch=null,ApprovalContext? approval=null)
        {
            var a=actor??Cashier;var session=a==Cashier?CashierSession:a==Manager?ManagerSession:a==Kitchen?KitchenSession:a==RecoveryObserver?ObserverSession:ReplacementSession;
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(session,branch??Branch,"sales",action,default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();
            return await call(new SalesTransactions(new PlatformTransactions(db,access,approval),erp,access,erp),scope);
        }
        public async Task<DrawerRecoveryIntentView> ReadRecoveryIntent(Guid operation,long version)
        {
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(ObserverSession,Branch,"sales","drawer-recovery-review",default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();
            return await new SalesTransactions(new PlatformTransactions(db,access),erp,access,erp).ReadDrawerRecoveryIntentAsync(scope,ShiftId,operation,version);
        }
#if CAFE_BOOKING_STOCK
        public async Task<MutationOutcome> ConfigureLabel(PublishMenuLabel command)
        {
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(ManagerSession,Branch,"erp","catalog_write",default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();var transactions=new PlatformTransactions(db,access);
            return await new SalesTransactions(transactions,erp,access,erp).PublishMenuLabelAsync(scope,new(command.SourceId,command.SourceId.ToString("N")),command);
        }
        public async Task<MutationOutcome> ConfigureModifiers(PublishModifiers command)
        {
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(ManagerSession,Branch,"erp","catalog_write",default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();var transactions=new PlatformTransactions(db,access);
            return await new SalesTransactions(transactions,erp,access,erp).PublishModifiersAsync(scope,new(command.SourceId,command.SourceId.ToString("N")),command);
        }
        public async Task<List<ExpenseRequestRow>> Expenses()
        {
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(ManagerSession,Branch,"sales","approve-cash-operation",default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();var transactions=new PlatformTransactions(db,access);
            return await transactions.ExecuteAsync(scope,(w,t)=>new SalesTransactions(transactions,erp,access,erp).ExpenseRequestsAsync(w,50,0,t),default);
        }
        public async Task<T> Exec<T>(string feature,string action,Func<SalesTransactions,BranchScope,Task<T>> call,Guid? actor=null)
        {
            var a=actor??Cashier;var session=a==Cashier?CashierSession:a==Manager?ManagerSession:a==Kitchen?KitchenSession:a==RecoveryObserver?ObserverSession:ReplacementSession;
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(session,Branch,feature,action,default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();var transactions=new PlatformTransactions(db,access);
            return await call(new SalesTransactions(transactions,erp,access,erp),scope);
        }
        public async Task<T> ReadWork<T>(string feature,string action,Func<SalesTransactions,PlatformWork,CancellationToken,Task<T>> call,Guid? actor=null)
        {
            var a=actor??Cashier;var session=a==Cashier?CashierSession:a==Manager?ManagerSession:a==Kitchen?KitchenSession:a==RecoveryObserver?ObserverSession:ReplacementSession;
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(session,Branch,feature,action,default)??throw new UnauthorizedAccessException();
            var erp=new PostgresErpTransactions();var transactions=new PlatformTransactions(db,access);
            return await transactions.ExecuteAsync(scope,(w,t)=>call(new SalesTransactions(transactions,erp,access,erp),w,t),default);
        }
#endif
        public Task<MutationOutcome> ApproveDrawer(ApproveDrawerOperation command)=>Call("approve-cash-operation",(s,a)=>s.ApproveDrawerOperationAsync(a,Request(),command),Manager,approval:new ApprovalContext{Pending=new(command.ApprovalId,command.ShiftId,command.ShiftVersion,command.Reason,command.OperationId,command.Kind,command.AmountCentavos)});
        public async Task ApproveMixed(ReverseMixedTenders command)
        {
            await using var db=Db();var access=new BranchAccess(db);
            var scope=await access.RequireAsync(ManagerSession,Branch,"erp","approve_finance",default)??throw new UnauthorizedAccessException();
            await new PlatformTransactions(db,access).ExecuteAsync(scope,(w,t)=>new PostgresErpTransactions().ApproveMixedReversalAsync(w,new(Id(),Cashier,command),t),default);
        }
        private NpgsqlCommand Command(NpgsqlConnection conn,string sql,(string,object)[] args)
        {
            var cmd=new NpgsqlCommand(sql,conn);cmd.Parameters.AddWithValue("b",Branch);
            foreach(var (key,value) in args)cmd.Parameters.AddWithValue(key,value);return cmd;
        }
        public async Task Sql(string sql,params (string,object)[] args)
        {
            await using var conn=new NpgsqlConnection(cs);await conn.OpenAsync();await using var cmd=Command(conn,sql,args);await cmd.ExecuteNonQueryAsync();
        }
        public async Task RefuseSql(string message,string sql,params (string,object)[] args)
        {
            await using var conn=new NpgsqlConnection(cs);await conn.OpenAsync();
            await using var transaction=await conn.BeginTransactionAsync();
            await using var cmd=Command(conn,sql,args);cmd.Transaction=transaction;
            var failure=await Assert.ThrowsAsync<PostgresException>(async()=>{
                await cmd.ExecuteNonQueryAsync();
                await transaction.CommitAsync();
            });
            Assert.Equal("P0001",failure.SqlState);
            Assert.Contains(message,failure.MessageText,StringComparison.Ordinal);
        }
        public async Task<T> Scalar<T>(string sql,params (string,object)[] args)
        {
            await using var conn=new NpgsqlConnection(cs);await conn.OpenAsync();await using var cmd=Command(conn,sql,args);return (T)(await cmd.ExecuteScalarAsync()??throw new InvalidOperationException("Missing scalar"));
        }
        public Custody At(long version)=>new(ShiftId,Terminal,1,version);
        public Task<MutationOutcome> Open()=>Call("open",(s,a)=>s.OpenAsync(a,Request(),new(ShiftId,Drawer,Terminal,10000)));
        public Task<MutationOutcome> Confirm(int quantity=2,Guid? sale=null)=>Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),new(At(1),sale??SaleId,Variant,Revision,quantity)));
        public Task<MutationOutcome> Intent(long received=22000)=>Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(At(1),SaleId,1,ExchangeId,received)));
        public Task<MutationOutcome> Complete(SalesRequest request)=>Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,request,new(At(2),SaleId,1,ExchangeId)));
        public async Task<MutationOutcome> Ack()
        {
            var outbox=await Scalar<Guid>("SELECT outbox_id FROM sales_ticket WHERE branch_id=@b");
            return await Call("kitchen-ack",(s,a)=>s.AcknowledgeAsync(a,Request(),new(SaleId,2,outbox)),Kitchen);
        }
        public Task<MutationOutcome> Prepare(long version=3)=>Call("prepare",(s,a)=>s.PrepareAsync(a,Request(),new(SaleId,version)),Kitchen);
        public Task<MutationOutcome> Count(long version,long actual)=>Call("count",(s,a)=>s.CountAsync(a,Request(),new(At(version),actual)));
        public async ValueTask DisposeAsync()
        {
            await using var conn=new NpgsqlConnection(root);await conn.OpenAsync();await using var cmd=new NpgsqlCommand("DROP DATABASE "+name+" WITH (FORCE)",conn);await cmd.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task FullDayOracle_Cash_Stock_Cogs_Ticket_BlindVariance_Closure()
    {
        await using var f=await Fixture.Create();
        Assert.Equal(1L,Read<ShiftView>(await f.Open()).Epoch);
        Assert.Equal(20000L,Read<SaleView>(await f.Confirm()).TotalCentavos);
        // Server revision change cannot rewrite the historical frozen bill.
        await f.Sql("UPDATE sales_catalog SET unit_centavos=15000,revision_id=@id WHERE branch_id=@b",("id",Id()));
        Assert.Equal(2m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Prepare(1));
        var intent=Read<ExchangeView>(await f.Intent());Assert.Equal(2000L,intent.ChangeCentavos);
        var pay=Request();var original=await f.Complete(pay);Assert.False(original.Replayed);
        Assert.True((await f.Complete(pay)).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Prepare(2));
        var ack=await f.Ack();Assert.DoesNotContain("total",ack.Json,StringComparison.OrdinalIgnoreCase);
        var prep=await f.Prepare();Assert.Equal("Preparing",Read<KitchenView>(prep).State);Assert.DoesNotContain("cost",prep.Json,StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Prepare());
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,4)),f.Kitchen);
        await f.Call("fulfill",(s,a)=>s.FulfillAsync(a,Request(),new(f.SaleId,5)));
        var counted=await f.Count(3,29900);Assert.Equal("Counted",Read<ShiftView>(counted).State);
        Assert.DoesNotContain("expected",counted.Json,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("variance",counted.Json,StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,""))));
        var approval=Id();
        await f.Call("approve-close",(s,a)=>s.ApproveCloseAsync(a,Request(),new(f.ShiftId,4,approval,"Short 100")),f.Manager);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),approval,"Changed reason"))));
        Assert.Equal("Closed",Read<ShiftView>(await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),approval,"Short 100")))).State);
        Assert.Equal(30000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
        Assert.Equal(29900L,await f.Scalar<long>("SELECT actual_centavos FROM sales_count WHERE branch_id=@b"));
        Assert.Equal(f.Manager,await f.Scalar<Guid>("SELECT approved_by FROM sales_close WHERE branch_id=@b"));
        Assert.Equal(8m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(800L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(20000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        Assert.Equal(200m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cogs)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id=@b GROUP BY journal_id HAVING sum(debit_centavos)<>sum(credit_centavos)) q"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b AND \"Type\"='sales.kitchen-ticket'"));
    }

    [Fact]
    public async Task LockedPeriod_RollsBackTenderButPreservesPhysicalCashException()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();await f.Intent();
        await f.Sql("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        var r=Request();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Complete(r));
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_exchange WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='tender_cash'"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,10000));
        await f.Sql("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        await f.Complete(r);Assert.True((await f.Complete(r)).Replayed);
        await Assert.ThrowsAsync<MutationConflictException>(()=>f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,r,new(f.At(2),f.SaleId,1,Id()))));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND posting_type='tender_cash'"));
    }

    [Fact]
    public async Task PaidVoid_OriginalCustody_ApprovalBinding_FullReversal()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();await f.Intent();await f.Complete(Request());
        var approval=Id();var exchange=Id();
        await f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,Request(),new(f.SaleId,2,exchange,approval,"Wrong order")),f.Manager);
        var c=new VoidCash(f.At(3),f.SaleId,2,exchange,approval,"Wrong order");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("void-intent",(s,a)=>s.BeginVoidAsync(a,Request(),c with{Custody=c.Custody with{TerminalId=Id()}})));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("void-intent",(s,a)=>s.BeginVoidAsync(a,Request(),c with{Reason="Different"})));
        await f.Call("void-intent",(s,a)=>s.BeginVoidAsync(a,Request(),c));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Ack());
        var complete=c with{Custody=f.At(4)};var request=Request();
        Assert.Equal("Voided",Read<SaleView>(await f.Call("void-complete",(s,a)=>s.CompleteVoidAsync(a,request,complete))).State);
        Assert.True((await f.Call("void-complete",(s,a)=>s.CompleteVoidAsync(a,request,complete))).Replayed);
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT sum(direction*amount_centavos) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_reversal WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
    }

    [Fact]
    public async Task ConcurrentOpen_LastStock_AndBranchDenial()
    {
        await using var f=await Fixture.Create();
        static async Task<bool> Attempt(Func<Task<MutationOutcome>> call)
        {
            try{await call();return true;}catch(InvalidOperationException){return false;}
            catch(PostgresException e)when(e.SqlState is "40001" or "23505" or "40P01"){return false;}
        }
        var open=await Task.WhenAll(Attempt(f.Open),Attempt(f.Open));Assert.Single(open,x=>x);
        var sale2=Id();var reserve=await Task.WhenAll(Attempt(()=>f.Confirm(10)),Attempt(()=>f.Confirm(10,sale2)));Assert.Single(reserve,x=>x);
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),new(f.At(1),Id(),f.Variant,f.Revision,1)),branch:Id()));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(1,10000));
    }

    [Fact]
    public async Task NoExchangeSupervisorCancellation_ThenUnpaidVoid_AllowsClose()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();await f.Intent();
        var approval=Id();await f.Call("approve-exchange-cancel",(s,a)=>s.ApproveExchangeCancelAsync(a,Request(),new(f.ShiftId,f.SaleId,f.ExchangeId,approval,"No cash exchanged","NoExchangeOccurred","SHIFT-CASH-WITNESS-1")),f.Manager);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("exchange-cancel",(s,a)=>s.CancelExchangeAsync(a,Request(),new(f.At(2),f.SaleId,f.ExchangeId,approval,"No cash exchanged","CashReturned","SHIFT-CASH-WITNESS-1"))));
        await f.Call("exchange-cancel",(s,a)=>s.CancelExchangeAsync(a,Request(),new(f.At(2),f.SaleId,f.ExchangeId,approval,"No cash exchanged","NoExchangeOccurred","SHIFT-CASH-WITNESS-1")));
        var unpaid=Id();await f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,Request(),new(f.SaleId,1,Guid.Empty,unpaid,"Cancelled")),f.Manager);
        await f.Call("void-unpaid",(s,a)=>s.VoidUnpaidAsync(a,Request(),new(f.At(3),f.SaleId,1,unpaid,"Cancelled")));
        Assert.Equal("Cancelled",await f.Scalar<string>("SELECT state FROM sales_exchange WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Count(3,10000);
        Assert.Equal("Closed",Read<ShiftView>(await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"")))).State);
    }
    [Fact]
    public async Task CountVersusNewOrder_OnlyOneCanCommit()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();await f.Intent();await f.Complete(Request());await f.Ack();await f.Prepare();
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,4)),f.Kitchen);
        await f.Call("fulfill",(s,a)=>s.FulfillAsync(a,Request(),new(f.SaleId,5)));
        static async Task<bool> Attempt(Func<Task<MutationOutcome>> call)
        {
            try{await call();return true;}catch(InvalidOperationException){return false;}
            catch(PostgresException e)when(e.SqlState is "40001" or "23505" or "40P01"){return false;}
        }
        var order=Id();
        var results=await Task.WhenAll(
            Attempt(()=>f.Count(3,30000)),
            Attempt(()=>f.Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),new(f.At(3),order,f.Variant,f.Revision,1)))));
        Assert.Single(results,x=>x);
        Assert.Equal(results[0]?"Counted":"Open",await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b"));
        Assert.Equal(results[0]?1L:2L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
    }

    [Fact]
#if CAFE_BOOKING_STOCK
    public async Task Booking_stock_commitment_blocks_competing_sale_and_cancellation_releases_exactly_once()
    {
        await using var f=await Fixture.Create();await f.Open();
        await f.Sql("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','menu.read')""",("id",Id()),("actor",f.Cashier));
        var resource=Id();await f.Call("booking-resource-save",(s,a)=>s.SaveBookingResourceAsync(a,Request(),new(resource,null,"Coffee cart","CoffeeCart",10,true)),f.Manager);
        var booking=Id();var start=DateTimeOffset.UtcNow.AddDays(2);
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),new(booking,resource,0,"CoffeeCart","Customer","555",start,start.AddHours(1),2,"Event venue","No deposit")));
        var request=Request();var command=new CommitBookingStock(request.SourceId,booking,1,Id(),f.Variant,f.Revision,8);
        await f.Call("booking-reserve",(s,a)=>s.CommitBookingStockAsync(a,request,command));
        Assert.True((await f.Call("booking-reserve",(s,a)=>s.CommitBookingStockAsync(a,request,command))).Replayed);
        Assert.Equal(8m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Confirm(3));
        var revise=new ReviseBooking(booking,2,resource,0,"CoffeeCart","Customer","555",start.AddHours(1),start.AddHours(2),2,"Elsewhere","Revise");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-revise",(s,a)=>s.ReviseBookingAsync(a,Request(),revise)));
        var cancel=Request();
        await f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,cancel,new(booking,2,"Customer cancellation")));
        Assert.True((await f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,cancel,new(booking,2,"Customer cancellation")))).Replayed);
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1000L,await f.Scalar<long>("SELECT value_centavos FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_booking_stock_release WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
    }

    [Fact]
#endif
    public async Task Fractional_recipe_checkout_requires_real_custody_and_reserves_thirty_grams()
    {
        await using var f=await Fixture.Create();await f.Open();
        var ingredient=Id();var recipe=Id();var variant=Id();var revision=Id();
        await f.Sql("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Bar',true,0); INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Beans','g',true,0)",("l",f.Stock.LocationId),("i",ingredient));
        await f.Sql("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,100,0,0,1000,0)",("l",f.Stock.LocationId),("i",ingredient));
        var lines=JsonSerializer.Serialize(new[]{new{itemId=ingredient,quantity=3m}});
        await f.Sql("INSERT INTO erp_recipe_version(branch_id,recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,source_id,actor,created_at) VALUES(@b,@r,@r,'Fractional',0.3,0.3,@lines,@r,@actor,now())",("r",recipe),("lines",lines),("actor",f.Manager));
        await f.Sql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Espresso',1000,@l,@i,1,true,@recipe)",("v",variant),("r",revision),("l",f.Stock.LocationId),("i",f.Stock.ItemId),("recipe",recipe));
        var command=new ConfirmOrder(f.At(1),f.SaleId,variant,revision,3);
        // Wave02c's quantity probes omitted these fields and failed before recipe validation.
        var missing=command with{Custody=new(f.ShiftId,f.Terminal,0,0)};
        var refusal=await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),missing)));
        Assert.Contains("custody",refusal.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),command with{Quantity=1})));
        var request=Request();var confirmed=await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,request,command));
        Assert.Equal(3000L,Read<SaleView>(confirmed).TotalCentavos);
        Assert.True((await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,request,command))).Replayed);
        Assert.Equal(30m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",ingredient)));
        await f.Intent(3000);await f.Complete(Request());await f.Ack();await f.Prepare();
        Assert.Equal(70m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",ingredient)));
        Assert.Equal(300m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cogs)));
    }

    [Fact]
    public async Task RecipeCart_AggregatesSharedIngredient_FreezesPriceAndConsumesOriginalRecipe()
    {
        await using var f=await Fixture.Create();await f.Open();
        var recipe=Id();var ingredient=Id();var variant=Id();var revision=Id();
        await f.Sql("INSERT INTO erp_location(branch_id,location_id,name,active,version) VALUES(@b,@l,'Kitchen',true,0)",("l",f.Stock.LocationId));
        await f.Sql("INSERT INTO erp_item(branch_id,item_id,name,base_unit,active,version) VALUES(@b,@i,'Coffee','each',true,0),(@b,@i2,'Milk','ml',true,0)",("i",f.Stock.ItemId),("i2",ingredient));
        await f.Sql("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,20,0,0,400,0)",("l",f.Stock.LocationId),("i",ingredient));
        var lines=JsonSerializer.Serialize(new[]{new{itemId=f.Stock.ItemId,quantity=2m},new{itemId=ingredient,quantity=3m}});
        await f.Sql("INSERT INTO erp_recipe_version(branch_id,recipe_id,version_id,description,min_sale_increment,yield_qty,lines_json,source_id,actor,created_at) VALUES(@b,@r,@r,'Latte',1,1,@lines,@r,@actor,now())",("r",recipe),("lines",lines),("actor",f.Manager));
        await f.Sql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled,recipe_version_id) VALUES(@b,@v,@r,'Latte',15000,@l,@i,1,true,@recipe)",("v",variant),("r",revision),("l",f.Stock.LocationId),("i",f.Stock.ItemId),("recipe",recipe));
        var stale=new ConfirmCart(f.At(1),Id(),new[]{new CartLine(variant,Id(),1)});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),stale)));
        var shortage=new ConfirmCart(f.At(1),Id(),new[]{new CartLine(variant,revision,6),new CartLine(f.Variant,f.Revision,1)});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),shortage)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        var cart=new ConfirmCart(f.At(1),f.SaleId,new[]{new CartLine(variant,revision,2),new CartLine(f.Variant,f.Revision,1),new CartLine(f.Variant,f.Revision,1)});
        var confirmed=Read<SaleView>(await f.Call("confirm-cart",(s,a)=>s.ConfirmCartAsync(a,Request(),cart)));
        Assert.Equal(50000L,confirmed.TotalCentavos);
        Assert.Equal(6m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",f.Stock.ItemId)));
        Assert.Equal(6m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",ingredient)));
        Assert.Equal(2,await f.Scalar<int>("SELECT jsonb_array_length(bill_snapshot->'lines') FROM sales_order WHERE branch_id=@b"));
        await f.Sql("UPDATE sales_catalog SET unit_centavos=20000,revision_id=@r WHERE branch_id=@b AND variant_id=@v",("r",Id()),("v",variant));
        await f.Intent(50000);await f.Complete(Request());await f.Ack();await f.Prepare();
        Assert.Equal(4m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",f.Stock.ItemId)));
        Assert.Equal(14m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b AND item_id=@i",("i",ingredient)));
        Assert.Equal(720m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cogs)));
    }

    [Fact]
    public async Task MixedTender_IndependentReview_OnlyFullPaymentCreatesTicket()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();
        var tender=Id();var request=Request();
        var command=new SubmitEvidence(f.At(1),f.SaleId,1,tender,"gcash","proof-001",7000);
        var pending=Read<TenderView>(await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,request,command)));
        Assert.False(pending.FullyPaid);Assert.Equal(0L,pending.PaidCentavos);
        Assert.True((await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,request,command))).Replayed);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(f.At(1),f.SaleId,2,f.ExchangeId,20000))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,Request(),new(f.SaleId,2,tender,true,"Verified"))));
        var resolved=Read<TenderView>(await f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,Request(),new(f.SaleId,2,tender,true,"Verified provider evidence")),f.Manager));
        Assert.False(resolved.FullyPaid);Assert.Equal(7000L,resolved.PaidCentavos);Assert.Equal(13000L,resolved.RemainingCentavos);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Prepare(3));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,Request(),new(f.At(1),f.SaleId,3,Id(),"GCASH","new-proof",13001))));
        var intent=Read<ExchangeView>(await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(f.At(1),f.SaleId,3,f.ExchangeId,15000))));
        Assert.Equal(13000L,intent.AppliedCentavos);Assert.Equal(2000L,intent.ChangeCentavos);
        var complete=Request();var pay=new CompleteCash(f.At(2),f.SaleId,3,f.ExchangeId);
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,complete,pay));
        Assert.True((await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,complete,pay))).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        Assert.Equal(13000L,await f.Scalar<long>("SELECT amount_centavos FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(7000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Clearing)));
        Assert.Equal(13000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,Request(),new(f.SaleId,4,Id(),Id(),"Unsupported mixed reversal")),f.Manager));
        var outbox=await f.Scalar<Guid>("SELECT outbox_id FROM sales_ticket WHERE branch_id=@b");
        await f.Call("kitchen-ack",(s,a)=>s.AcknowledgeAsync(a,Request(),new(f.SaleId,4,outbox)),f.Kitchen);
        await f.Prepare(5);
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,6)),f.Kitchen);
        await f.Call("fulfill",(s,a)=>s.FulfillAsync(a,Request(),new(f.SaleId,7)));
        await f.Count(3,23000);
        Assert.Equal(23000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
    }

    [Fact]
    public async Task DrawerDrop_ApprovalExactAmount_PendingFencesCount_ReplayAndClose()
    {
        await using var f=await Fixture.Create();await f.Open();
        var operation=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,operation,"Drop",3000,approval,"Vault transfer"));
        var begin=new BeginDrawerOperation(f.At(1),operation,"Drop",3000,approval,"Vault transfer");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),begin with{AmountCentavos=3001})));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),begin));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,7000));
        var complete=Request();
        await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,complete,new(f.At(2),operation)));
        Assert.True((await f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,complete,new(f.At(2),operation)))).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND movement_type='Drop'"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id AND posting_type='drawer_drop'",("id",operation)));
        await f.Count(3,7000);
        Assert.Equal(7000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
        Assert.Equal("Closed",Read<ShiftView>(await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"")))).State);
    }

    [Fact]
    public async Task ExpenseCompletion_LockedPeriodRollsBackPhysicalLedgerAndJournal_ThenSameIdentityRecovers()
    {
        await using var f=await Fixture.Create();await f.Open();
        var operation=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,operation,"Expense",250,approval,"Approved supplies"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),operation,"Expense",250,approval,"Approved supplies")));
        await f.Sql("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        var request=Request();
        Task<MutationOutcome> Complete()=>f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,request,new(f.At(2),operation)));
        await Assert.ThrowsAsync<InvalidOperationException>(Complete);
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id",("id",operation)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",operation)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,9750));
        await f.Sql("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        var result=Read<DrawerOperationView>(await Complete());Assert.Equal("Applied",result.State);Assert.NotNull(result.JournalId);
        Assert.True((await Complete()).Replayed);
        Assert.Equal(250m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Expense)));
        await f.Count(3,9750);
        Assert.Equal(9750L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
    }

    [Fact]
    public async Task MixedRefund_AllOriginalTenders_AtomicReversalAndReservationRelease()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();
        var clearing=Id();
        await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,Request(),new(f.At(1),f.SaleId,1,clearing,"GCASH","mixed-refund-original",7000)));
        await f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,Request(),new(f.SaleId,2,clearing,true,"Verified original")),f.Manager);
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(f.At(1),f.SaleId,3,f.ExchangeId,13000)));
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,Request(),new(f.At(2),f.SaleId,3,f.ExchangeId)));
        var cashJournal=await f.Scalar<Guid>("SELECT journal_id FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",f.ExchangeId));
        var clearingJournal=await f.Scalar<Guid>("SELECT journal_id FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",clearing));
        var command=new ReverseMixedTenders(Id(),f.SaleId,4,Id(),new[]{new TenderReversalLine(f.ExchangeId,cashJournal,13000,Id(),Id(),null),new TenderReversalLine(clearing,clearingJournal,7000,Id(),null,"refund-proof-01")},"Cancel mixed order",f.Day);
        await f.ApproveMixed(command);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("mixed-reversal-intent",(s,a)=>s.BeginMixedRefundAsync(a,Request(),new(f.At(3),command with{Reason="Changed"}))));
        await f.Call("mixed-reversal-intent",(s,a)=>s.BeginMixedRefundAsync(a,Request(),new(f.At(3),command)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Prepare(4));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(4,10000));
        var complete=Request();
        Task<MutationOutcome> Finish()=>f.Call("mixed-reversal-complete",(s,a)=>s.CompleteMixedRefundAsync(a,complete,new(f.At(4),command)));
        await f.Sql("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(Finish);
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_mixed_intent WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_reversal WHERE branch_id=@b"));
        Assert.Equal(2m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Sql("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        var result=Read<MixedRefundView>(await Finish());
        Assert.Equal(13000L,result.CashCentavos);Assert.Equal(7000L,result.ClearingCentavos);Assert.Equal(2,result.JournalIds!.Count);
        Assert.True((await Finish()).Replayed);
        Assert.Equal("Voided",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM sales_reversal WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal(10m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Count(5,10000);
        Assert.Equal(10000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
    }

    [Fact]
    public async Task PartiallyPaidClearingAbandonment_NoFictitiousCashOrKitchenTicket()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();
        var tender=Id();
        await f.Call("evidence-submit",(s,a)=>s.SubmitEvidenceAsync(a,Request(),new(f.At(1),f.SaleId,1,tender,"MAYA","partial-original",7000)));
        await f.Call("evidence-resolve",(s,a)=>s.ResolveEvidenceAsync(a,Request(),new(f.SaleId,2,tender,true,"Verified original")),f.Manager);
        var journal=await f.Scalar<Guid>("SELECT journal_id FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",tender));
        var command=new ReverseMixedTenders(Id(),f.SaleId,3,Id(),new[]{new TenderReversalLine(tender,journal,7000,Id(),null,"partial-refund-01")},"Abandoned",f.Day);
        await f.ApproveMixed(command);
        await f.Call("mixed-reversal-intent",(s,a)=>s.BeginMixedRefundAsync(a,Request(),new(f.At(1),command)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(f.At(2),f.SaleId,3,f.ExchangeId,13000))));
        var result=Read<MixedRefundView>(await f.Call("mixed-reversal-complete",(s,a)=>s.CompleteMixedRefundAsync(a,Request(),new(f.At(2),command))));
        Assert.Equal(0L,result.CashCentavos);Assert.Equal(7000L,result.ClearingCentavos);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_exchange WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
        await f.Count(3,10000);
        Assert.Equal(10000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Delivery_FrozenFee_ActualDispatchAndDeliveryRequired()
    {
        await using var f=await Fixture.Create();await f.Open();
        var rate=Id();
        await f.Call("delivery-rate-publish",(s,a)=>s.PublishDeliveryRateAsync(a,Request(),new(rate,"Local delivery",1500)),f.Manager);
        var command=new ConfirmDelivery(f.At(1),f.SaleId,new[]{new CartLine(f.Variant,f.Revision,2)},rate,"Synthetic recipient","555-0100","Synthetic address");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,Request(),command with{RateRevisionId=Id()})));
        var confirmed=Read<SaleView>(await f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,Request(),command)));
        Assert.Equal(21500L,confirmed.TotalCentavos);
        await f.Call("delivery-rate-disable",(s,a)=>s.DisableDeliveryRateAsync(a,Request(),new(rate)),f.Manager);
        Assert.Equal(1500L,await f.Scalar<long>("SELECT (bill_snapshot->'delivery'->>'feeCentavos')::bigint FROM sales_order WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("delivery-assign",(s,a)=>s.AssignDeliveryAsync(a,Request(),new(f.SaleId,1,f.Kitchen)),f.Manager));
        await f.Intent(21500);await f.Complete(Request());await f.Ack();await f.Prepare();
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,4)),f.Kitchen);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("fulfill",(s,a)=>s.FulfillAsync(a,Request(),new(f.SaleId,5))));
        var assigned=Read<DeliveryView>(await f.Call("delivery-assign",(s,a)=>s.AssignDeliveryAsync(a,Request(),new(f.SaleId,1,f.Kitchen)),f.Manager));
        Assert.Equal("Assigned",assigned.State);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,Request(),new(f.SaleId,2,5,"Not dispatched")),f.Kitchen));
        await f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,Request(),new(f.SaleId,2,5,"Dispatched")),f.Kitchen);
        var request=Request();var step=new DeliveryStep(f.SaleId,3,5,"Recipient handoff");
        Assert.Equal("Delivered",Read<DeliveryView>(await f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,request,step),f.Kitchen)).State);
        Assert.True((await f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,request,step),f.Kitchen)).Replayed);
        Assert.Equal("Fulfilled",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(21500L,await f.Scalar<long>("SELECT amount_centavos FROM sales_cash_movement WHERE branch_id=@b"));
        await f.Count(3,31500);
    }

    [Fact]
    public async Task Delivery_ZeroFeeAndApprovedUnpaidVoid_ReleaseAndCancel()
    {
        await using var f=await Fixture.Create();await f.Open();
        var rate=Id();await f.Call("delivery-rate-publish",(s,a)=>s.PublishDeliveryRateAsync(a,Request(),new(rate,"Free",0)),f.Manager);
        var result=Read<SaleView>(await f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,Request(),new(f.At(1),f.SaleId,new[]{new CartLine(f.Variant,f.Revision,1)},rate,"Recipient","555","Address"))));
        Assert.Equal(10000L,result.TotalCentavos);
        var approval=Id();
        await f.Call("approve_void",(s,a)=>s.ApproveVoidAsync(a,Request(),new(f.SaleId,1,Guid.Empty,approval,"Cancel unpaid")),f.Manager);
        await f.Call("void-unpaid",(s,a)=>s.VoidUnpaidAsync(a,Request(),new(f.At(1),f.SaleId,1,approval,"Cancel unpaid")));
        Assert.Equal("Cancelled",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal(0m,await f.Scalar<decimal>("SELECT reserved FROM erp_stock_balance WHERE branch_id=@b"));
    }

    [Fact]
    public async Task BookingCalendar_EventAndCoffeeCart_ExclusiveCapacityAndCancellation()
    {
        await using var f=await Fixture.Create();
        var venue=Id();var cart=Id();var room=Id();
        foreach(var (id,kind) in new[]{(venue,"Event"),(cart,"CoffeeCart"),(room,"Booking")})
            await f.Call("booking-resource-save",(s,a)=>s.SaveBookingResourceAsync(a,Request(),new(id,null,kind,kind,30,true)),f.Manager);
        var start=DateTimeOffset.UtcNow.AddDays(2);var end=start.AddHours(3);
        var booking=new ReserveBooking(Id(),venue,0,"Event","Synthetic customer","555",start,end,20,"Venue","No deposit");
        var request=Request();
        Assert.Equal("Reserved",Read<BookingView>(await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,request,booking))).State);
        Assert.True((await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,request,booking))).Replayed);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),booking with{BookingId=Id(),StartsAt=start.AddHours(1)})));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),booking with{BookingId=Id(),ResourceId=cart,Kind="CoffeeCart",Headcount=31})));
        var cartBooking=booking with{BookingId=Id(),ResourceId=cart,Kind="CoffeeCart"};
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),cartBooking));
        var roomBooking=booking with{BookingId=Id(),ResourceId=room,Kind="Booking"};
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),roomBooking));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("booking-resource-save",(s,a)=>s.SaveBookingResourceAsync(a,Request(),new(venue,0,"Venue","Event",10,true)),f.Manager));
        var revision=new ReviseBooking(booking.BookingId,1,venue,0,"Event",booking.CustomerName,booking.Contact,start.AddDays(1),end.AddDays(1),20,"Venue","Revised");
        Assert.Equal(2L,Read<BookingView>(await f.Call("booking-revise",(s,a)=>s.ReviseBookingAsync(a,Request(),revision))).Version);
        await f.Call("booking-reserve",(s,a)=>s.ReserveBookingAsync(a,Request(),booking with{BookingId=Id()}));
        await f.Call("booking-cancel",(s,a)=>s.CancelBookingAsync(a,Request(),new(booking.BookingId,2,"Customer cancellation")));
        Assert.Equal("Cancelled",await f.Scalar<string>("SELECT state FROM sales_booking WHERE branch_id=@b AND booking_id=@id",("id",booking.BookingId)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_tender WHERE branch_id=@b"));
    }

    [Fact]
    public async Task MixedRefund_NullReversal_RejectsWithoutMutation()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();
        // JSON is the untrusted boundary: a missing/null nested command can arrive
        // despite the non-nullable DTO declaration. Do not use null suppression.
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach(var payload in new[]{
            JsonSerializer.Serialize(new{custody=f.At(1),reversal=(object?)null},json),
            JsonSerializer.Serialize(new{custody=f.At(1)},json)})
        {
            var command=JsonSerializer.Deserialize<MixedRefund>(payload,json)??throw new InvalidOperationException("Malformed test payload");
            await Assert.ThrowsAsync<ArgumentException>(()=>f.Call("mixed-reversal-intent",(svc,a)=>svc.BeginMixedRefundAsync(a,Request(),command)));
            await Assert.ThrowsAsync<ArgumentException>(()=>f.Call("mixed-reversal-complete",(svc,a)=>svc.CompleteMixedRefundAsync(a,Request(),command)));
        }
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_mixed_intent WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_reversal WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT version FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b"));
    }

    [Fact]
    public async Task FailedDelivery_IndependentRecovery_EligibleDriverAndNoFinancialChange()
    {
        await using var f=await Fixture.Create();await f.Open();
        var rate=Id();await f.Call("delivery-rate-publish",(s,a)=>s.PublishDeliveryRateAsync(a,Request(),new(rate,"Local",1500)),f.Manager);
        await f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,Request(),new(f.At(1),f.SaleId,new[]{new CartLine(f.Variant,f.Revision,2)},rate,"Recipient","555","Address")));
        await f.Intent(21500);await f.Complete(Request());await f.Ack();await f.Prepare();
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,4)),f.Kitchen);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-assign",(s,a)=>s.AssignDeliveryAsync(a,Request(),new(f.SaleId,1,f.Cashier)),f.Manager));
        await f.Call("delivery-assign",(s,a)=>s.AssignDeliveryAsync(a,Request(),new(f.SaleId,1,f.Kitchen)),f.Manager);
        await f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,Request(),new(f.SaleId,2,5,"Dispatched")),f.Kitchen);
        await f.Call("delivery-fail",(s,a)=>s.FailDeliveryAsync(a,Request(),new(f.SaleId,3,5,"Recipient absent")),f.Kitchen);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(3,31500));
        var journals=await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b");
        var cmd=new RecoverDelivery(f.SaleId,4,5,f.Kitchen,"Returned original goods","RETURN-001");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,Request(),cmd),f.Kitchen));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,Request(),cmd with{AssigneeId=f.Cashier}),f.Manager));
        var request=Request();
        Assert.Equal("Assigned",Read<DeliveryView>(await f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,request,cmd),f.Manager)).State);
        Assert.True((await f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,request,cmd),f.Manager)).Replayed);
        Assert.Equal(journals,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(8m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
        Assert.Equal("Ready",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b"));
        await f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,Request(),new(f.SaleId,5,5,"Retry")),f.Kitchen);
        await f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,Request(),new(f.SaleId,6,5,"Handoff")),f.Kitchen);
        await f.Count(3,31500);
        Assert.Equal(journals,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
    }

    [Fact]
    public async Task PhysicalIntent_PreflightAndIndependentUnknownReview_NoPayoutOrLedgerEffect()
    {
        await using var f=await Fixture.Create();await f.Open();
        var operation=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,operation,"Expense",250,approval,"Approved supplies"));
        var cmd=new BeginDrawerOperation(f.At(1),operation,"Expense",250,approval,"Approved supplies");
        await f.Sql("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),cmd)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_drawer_operation WHERE branch_id=@b"));
        await f.Sql("UPDATE erp_period SET locked=false WHERE branch_id=@b");
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),cmd));
        var review=new ReviewPhysicalRecovery(f.ShiftId,2,operation,"Drawer","Unknown",null,"CASE-001","Physical outcome not verified");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("physical-recovery-review",(s,a)=>s.ReviewPhysicalRecoveryAsync(a,Request(),review)));
        var request=Request();
        Assert.Equal("Pending",Read<PhysicalRecoveryView>(await f.Call("physical-recovery-review",(s,a)=>s.ReviewPhysicalRecoveryAsync(a,request,review),f.Manager)).State);
        Assert.True((await f.Call("physical-recovery-review",(s,a)=>s.ReviewPhysicalRecoveryAsync(a,request,review),f.Manager)).Replayed);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,9750));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id",("id",operation)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",operation)));
    }

    private static async Task PrepareRevokedDispatch(Fixture f)
    {
        await f.Open();
        var rate=Id();await f.Call("delivery-rate-publish",(s,a)=>s.PublishDeliveryRateAsync(a,Request(),new(rate,"Local",1500)),f.Manager);
        await f.Call("confirm-delivery",(s,a)=>s.ConfirmDeliveryAsync(a,Request(),new(f.At(1),f.SaleId,new[]{new CartLine(f.Variant,f.Revision,2)},rate,"Recipient","555","Address")));
        await f.Intent(21500);await f.Complete(Request());await f.Ack();await f.Prepare();
        await f.Call("ready",(s,a)=>s.ReadyAsync(a,Request(),new(f.SaleId,4)),f.Kitchen);
        await f.Call("delivery-assign",(s,a)=>s.AssignDeliveryAsync(a,Request(),new(f.SaleId,1,f.Kitchen)),f.Manager);
        await f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,Request(),new(f.SaleId,2,5,"Dispatched")),f.Kitchen);
        await f.Sql("UPDATE branch_members SET \"Enabled\"=false WHERE \"BranchId\"=@b AND \"ActorId\"=@actor",("actor",f.Kitchen));
    }
    private static ReviewDispatchedCustody DispatchReviewCommand(Fixture f,string observation)
        =>new(Id(),f.SaleId,3,5,f.Kitchen,observation,"RETURN-CASE-16","Independent original goods custody review");
    private static async Task<DispatchCustodyReviewView> ObserveDispatch(Fixture f,ReviewDispatchedCustody c)
        =>Read<DispatchCustodyReviewView>(await f.Call("delivery-custody-review",(s,a)=>s.ReviewDispatchedCustodyAsync(a,RecoveryRequest(c.ReviewId),c),f.RecoveryObserver));
    private static ResolveRevokedDispatch Resolution(Fixture f,DispatchCustodyReviewView review)
        =>new(Id(),f.SaleId,3,5,f.Kitchen,review.ReviewId,review.EvidenceDigest,Id());
    private static Task<MutationOutcome> ApproveDispatch(Fixture f,ResolveRevokedDispatch c,Guid? executor=null)
        =>f.Call("delivery-custody-approve",(s,a)=>s.ApproveRevokedDispatchAsync(a,RecoveryRequest(c.RecoveryApprovalId),new(c.RecoveryApprovalId,executor??f.Cashier,c)),f.Manager);
    private static Task<MutationOutcome> ResolveDispatch(Fixture f,ResolveRevokedDispatch c,SalesRequest r)
        =>f.Call("delivery-custody-resolve",(s,a)=>s.ResolveRevokedDispatchAsync(a,r,c),f.Cashier);

    [Fact]
    public async Task RF01_CoherentSameTransactionReviewForgery_WrongDigestResultOrVersionRollsBack()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var initialReceipts=await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b");
        var initialAudits=await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b");
        foreach(var mode in new[]{"receipt-digest","result","version"})
        {
            var actual=DispatchReviewCommand(f,"ReturnedOriginalSuitable");
            var raw=mode=="version"?actual with{SaleVersion=4}:actual;
            var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var commandJson=JsonSerializer.Serialize(raw,json);
            var commandDigest=CanonicalHash(raw);
            var evidence=new{branch=f.Branch,observer=f.RecoveryObserver,command=raw};
            var evidenceJson=JsonSerializer.Serialize(evidence,json);var evidenceDigest=CanonicalHash(evidence);
            var resultJson=JsonSerializer.Serialize(new DispatchCustodyReviewView(actual.ReviewId,f.SaleId,3,
                mode=="result"?"Unknown":"ReturnedOriginalSuitable",evidenceDigest),json);
            var receiptDigest=mode=="receipt-digest"?new string('F',64):commandDigest;
            var expected=mode switch{
                "receipt-digest"=>"RF01 exact same-transaction digest result receipt and audit required",
                "result"=>"RF01 canonical result mismatch",
                _=>"RF01 dispatch review canonical lineage mismatch"};
            // All 02400-required review, receipt and domain audit identities are present and current.
            // The canonical proof is also present. Exactly the tested content differs.
            await f.RefuseSql(expected,"""
                INSERT INTO sales_delivery_recovery_review(branch_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,created_at)
                VALUES(@b,@review,@sale,3,5,@driver,@observer,'ReturnedOriginalSuitable',@reference,@reason,@evidence_digest,now());
                INSERT INTO mutation_receipts("BranchId","Operation","Key","Digest","Result","ActorId","Resource","SourceId")
                VALUES(@b,'sales.delivery-custody-review.delivery-custody-review',@key,@receipt_digest,@result,@observer,@sale::text,@review);
                INSERT INTO audit_entries("Id","ActorId","BranchId","Feature","Action","Entity","EntityId","Reason","Correlation","OccurredAt")
                VALUES(@audit,@observer,@b,'sales','delivery-custody-review','sales.delivery-custody-review',@sale::text,'Authoritative transition',@review::text,now()),
                      (@mutation_audit,@observer,@b,'sales','delivery-custody-review','mutation',@sale::text,@receipt_digest,@key,now());
                INSERT INTO platform_recovery_proof(branch_id,action,source_id,actor_id,session_id,resource,key,command_json,command_digest,evidence_json,result_json)
                SELECT @b,'delivery-custody-review',@review,@observer,s."Id",@sale::text,@key,@command,@command_digest,@evidence,@result
                FROM sessions s WHERE s."ActorId"=@observer AND NOT s."Revoked"
                """,("review",actual.ReviewId),("sale",f.SaleId),("driver",f.Kitchen),("observer",f.RecoveryObserver),
                ("reference",actual.EvidenceReference),("reason",actual.Reason),("evidence_digest",evidenceDigest),
                ("key",Id().ToString("N")),("receipt_digest",receiptDigest),("result",resultJson),("audit",Id()),("mutation_audit",Id()),
                ("command",commandJson),("command_digest",commandDigest),("evidence",evidenceJson));
            Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_review WHERE branch_id=@b"));
            Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM platform_recovery_proof WHERE branch_id=@b"));
            Assert.Equal(initialReceipts,await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b"));
            Assert.Equal(initialAudits,await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b"));
            Assert.Equal("Dispatched",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
        }
        var legitimate=await ObserveDispatch(f,DispatchReviewCommand(f,"ReturnedOriginalSuitable"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM platform_recovery_proof WHERE branch_id=@b AND source_id=@id",("id",legitimate.ReviewId)));
    }

    [Fact]
    public async Task SR06_RevokedDispatchedDriver_UnknownAndDisputedRemainFenced()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var journals=await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b");
        await f.RefuseSql("Revoked driver requires supervised recovery",
            "UPDATE sales_delivery SET state='Failed',version=version+1,reason='Unapproved' WHERE branch_id=@b AND sale_id=@sale",("sale",f.SaleId));
        await f.RefuseSql("Recovery review requires same-transaction receipt and audit","""
            INSERT INTO sales_delivery_recovery_review(branch_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,observer_id,observation,evidence_reference,reason,evidence_digest,created_at)
            VALUES(@b,@id,@sale,3,5,@driver,@observer,'ReturnedOriginalSuitable','FORGED','Missing receipt',@digest,now())
            """,("id",Id()),("sale",f.SaleId),("driver",f.Kitchen),("observer",f.RecoveryObserver),("digest",new string('A',64)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_review WHERE branch_id=@b"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-fail",(s,a)=>s.FailDeliveryAsync(a,Request(),new(f.SaleId,3,5,"Failure")),f.Kitchen));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,Request(),new(f.SaleId,3,5,"Delivery")),f.Kitchen));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,Request(),new(f.SaleId,3,5,f.ReplacementDriver,"Retry","RETURN-CASE-16")),f.Manager));
        foreach(var observation in new[]{"Unknown","Disputed"})
        {
            var review=await ObserveDispatch(f,DispatchReviewCommand(f,observation));
            Assert.Equal(observation,review.Observation);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>ApproveDispatch(f,Resolution(f,review)));
        }
        var subsequent=await ObserveDispatch(f,DispatchReviewCommand(f,"ReturnedOriginalSuitable"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ApproveDispatch(f,Resolution(f,subsequent)));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_review WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal("Dispatched",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal("Ready",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(3,31500));
        Assert.Equal(journals,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(8m,await f.Scalar<decimal>("SELECT quantity FROM erp_stock_balance WHERE branch_id=@b"));
    }
    [Fact]
    public async Task SR07_IndependentReturnedGoods_ResolveReplayRetry_ExactFinancialLineage()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var journalRows=await f.Scalar<string>("SELECT string_agg(to_jsonb(j)::text,';' ORDER BY journal_id) FROM erp_journal j WHERE branch_id=@b");
        var lines=await f.Scalar<string>("SELECT string_agg(to_jsonb(l)::text,';' ORDER BY journal_id,line_no) FROM erp_journal_line l WHERE branch_id=@b");
        var stock=await f.Scalar<string>("SELECT to_jsonb(b)::text FROM erp_stock_balance b WHERE branch_id=@b");
        var tenders=await f.Scalar<string>("SELECT string_agg(to_jsonb(t)::text,';' ORDER BY tender_id) FROM sales_tender t WHERE branch_id=@b");
        var movements=await f.Scalar<string>("SELECT string_agg(to_jsonb(m)::text,';' ORDER BY movement_id) FROM sales_cash_movement m WHERE branch_id=@b");
        var reviewCommand=DispatchReviewCommand(f,"ReturnedOriginalSuitable");
        var review=await ObserveDispatch(f,reviewCommand);
        var reviewDigest=CanonicalHash(new{branch=f.Branch,observer=f.RecoveryObserver,command=reviewCommand});
        Assert.Equal(reviewDigest,review.EvidenceDigest);
        Assert.Equal(reviewDigest,await f.Scalar<string>("SELECT evidence_digest FROM sales_delivery_recovery_review WHERE branch_id=@b AND review_id=@id",("id",review.ReviewId)));
        Assert.Equal(CanonicalHash(reviewCommand),await f.Scalar<string>("""
            SELECT "Digest" FROM mutation_receipts WHERE "BranchId"=@b AND "SourceId"=@id AND "Operation"='sales.delivery-custody-review.delivery-custody-review'
            """,("id",review.ReviewId)));
        Assert.False(await f.Scalar<bool>("SELECT platform_recovery_receipt(@b,@actor,@id,@sale,'delivery-custody-review')",("actor",f.RecoveryObserver),("id",review.ReviewId),("sale",f.SaleId)));
        var c=Resolution(f,review);await ApproveDispatch(f,c);
        Assert.Equal(CanonicalHash(new{branch=f.Branch,executor=f.Cashier,command=c}),
            await f.Scalar<string>("SELECT command_digest FROM sales_delivery_recovery_approval WHERE branch_id=@b AND approval_id=@id",("id",c.RecoveryApprovalId)));
        Assert.False(await f.Scalar<bool>("SELECT platform_recovery_receipt(@b,@actor,@id,@sale,'delivery-custody-approve')",("actor",f.Manager),("id",c.RecoveryApprovalId),("sale",f.SaleId)));
        await f.RefuseSql("Recovery approval consumed without exact resolution",
            "UPDATE sales_delivery_recovery_approval SET consumed_at=now() WHERE branch_id=@b AND approval_id=@approval",("approval",c.RecoveryApprovalId));
        await f.RefuseSql("Recovery resolution requires exact current consumed approval","""
            INSERT INTO sales_delivery_recovery_resolution(branch_id,resolution_id,approval_id,review_id,sale_id,delivery_version,sale_version,original_assignee_id,executor_id,created_at)
            VALUES(@b,@resolution,@approval,@review,@sale,3,5,@driver,@executor,now())
            """,("resolution",c.ResolutionId),("approval",c.RecoveryApprovalId),("review",c.ReviewId),("sale",f.SaleId),("driver",f.Kitchen),("executor",f.Cashier));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal("Dispatched",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
        var request=RecoveryRequest(c.ResolutionId);var result=Read<ResolveDispatchResult>(await ResolveDispatch(f,c,request));
        Assert.Equal("Failed",result.State);Assert.Equal(4L,result.DeliveryVersion);
        var receiptDigest=CanonicalHash(c);
        Assert.Equal(receiptDigest,await f.Scalar<string>("""
            SELECT "Digest" FROM mutation_receipts WHERE "BranchId"=@b AND "SourceId"=@id AND "Operation"='sales.delivery-custody-resolve.delivery-custody-resolve'
            """,("id",c.ResolutionId)));
        var storedResult=await f.Scalar<string>("""
            SELECT "Result" FROM mutation_receipts WHERE "BranchId"=@b AND "SourceId"=@id AND "Operation"='sales.delivery-custody-resolve.delivery-custody-resolve'
            """,("id",c.ResolutionId));
        Assert.Equal(new ResolveDispatchResult(c.ResolutionId,f.SaleId,4,5,"Failed"),
            JsonSerializer.Deserialize<ResolveDispatchResult>(storedResult,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        using(var payload=JsonDocument.Parse(storedResult))
            Assert.Equal(5,payload.RootElement.EnumerateObject().Count());
        Assert.True(await f.Scalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM sales_delivery_recovery_resolution x
              JOIN sales_delivery_recovery_approval a ON a.branch_id=x.branch_id AND a.approval_id=x.approval_id
              JOIN mutation_receipts r ON r."BranchId"=x.branch_id AND r."SourceId"=x.resolution_id
              JOIN audit_entries e ON e."BranchId"=x.branch_id AND e."ActorId"=x.executor_id
              JOIN outbox o ON o."BranchId"=x.branch_id AND o."Type"='sales.delivery-failed'
              WHERE x.branch_id=@b AND x.resolution_id=@id AND a.consumed_xid=x.created_xid AND r.recovery_xid=x.created_xid
                AND r."ActorId"=x.executor_id AND r."Digest"=@digest AND e.recovery_xid=x.created_xid
                AND e."Feature"='sales' AND e."Action"='delivery-custody-resolve' AND e."Entity"='mutation' AND e."Reason"=@digest
                AND e."Correlation"=@key AND e."EntityId"=@sale::text AND o.recovery_xid=x.created_xid
                AND o."Payload"::jsonb->>'resolutionId'=@id::text AND o."Payload"::jsonb->>'saleId'=@sale::text
                AND o."Payload"::jsonb->>'state'='Failed')
            """,("id",c.ResolutionId),("digest",receiptDigest),("key",request.Key),("sale",f.SaleId)));
        Assert.False(await f.Scalar<bool>("SELECT platform_recovery_receipt(@b,@actor,@id,@sale,'delivery-custody-resolve')",("actor",f.Cashier),("id",c.ResolutionId),("sale",f.SaleId)));
        Assert.True((await ResolveDispatch(f,c,request)).Replayed);
        // D23: the three independent recovery commands must have distinct outer xids.
        Assert.Equal(3L,await f.Scalar<long>("""
            SELECT count(DISTINCT created_xid::text) FROM platform_recovery_proof
            WHERE branch_id=@b AND ((action='delivery-custody-review' AND source_id=@review)
              OR (action='delivery-custody-approve' AND source_id=@approval)
              OR (action='delivery-custody-resolve' AND source_id=@resolution))
            """,("review",c.ReviewId),("approval",c.RecoveryApprovalId),("resolution",c.ResolutionId)));
        await f.Sql("""
            INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','delivery-custody-resolve')
            """,("id",Id()),("actor",f.ReplacementDriver));
        await Assert.ThrowsAsync<MutationConflictException>(()=>f.Call("delivery-custody-resolve",(s,a)=>s.ResolveRevokedDispatchAsync(a,request,c),f.ReplacementDriver));
        await Assert.ThrowsAsync<MutationConflictException>(()=>ResolveDispatch(f,c,RecoveryRequest(c.ResolutionId)));
        await Assert.ThrowsAsync<MutationConflictException>(()=>ResolveDispatch(f,c with{EvidenceDigest=new string('0',64)},request));
        Assert.Equal(f.Kitchen,await f.Scalar<Guid>("SELECT assignee_id FROM sales_delivery WHERE branch_id=@b"));
        await f.RefuseSql("Recovery evidence immutable","UPDATE sales_delivery_recovery_review SET reason='Rewritten' WHERE branch_id=@b AND review_id=@review",("review",c.ReviewId));
        await f.RefuseSql("Recovery resolution immutable","DELETE FROM sales_delivery_recovery_resolution WHERE branch_id=@b AND resolution_id=@resolution",("resolution",c.ResolutionId));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal(f.Cashier,await f.Scalar<Guid>("SELECT executor_id FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(3,31500));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,Request(),new(f.SaleId,4,5,f.ReplacementDriver,"Retry","OTHER-RETURN")),f.Manager));
        await f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,Request(),new(f.SaleId,4,5,f.ReplacementDriver,"Retry","RETURN-CASE-16")),f.Manager);
        await f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,Request(),new(f.SaleId,5,5,"Retry")),f.ReplacementDriver);
        await f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,Request(),new(f.SaleId,6,5,"Delivered")),f.ReplacementDriver);
        await f.Count(3,31500);
        Assert.Equal(journalRows,await f.Scalar<string>("SELECT string_agg(to_jsonb(j)::text,';' ORDER BY journal_id) FROM erp_journal j WHERE branch_id=@b"));
        Assert.Equal(lines,await f.Scalar<string>("SELECT string_agg(to_jsonb(l)::text,';' ORDER BY journal_id,line_no) FROM erp_journal_line l WHERE branch_id=@b"));
        Assert.Equal(stock,await f.Scalar<string>("SELECT to_jsonb(b)::text FROM erp_stock_balance b WHERE branch_id=@b"));
        Assert.Equal(1500L,await f.Scalar<long>("SELECT fee_centavos FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal(tenders,await f.Scalar<string>("SELECT string_agg(to_jsonb(t)::text,';' ORDER BY tender_id) FROM sales_tender t WHERE branch_id=@b"));
        Assert.Equal(movements,await f.Scalar<string>("SELECT string_agg(to_jsonb(m)::text,';' ORDER BY movement_id) FROM sales_cash_movement m WHERE branch_id=@b"));
        await f.Sql("UPDATE branch_members SET \"Enabled\"=false WHERE \"BranchId\"=@b AND \"ActorId\"=@actor",("actor",f.Cashier));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ResolveDispatch(f,c,request));
    }
    [Fact]
    public async Task SR08_RevokedDriver_StaleWrongEvidenceAndRevokedApprovalRefused()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var raw=DispatchReviewCommand(f,"ReturnedOriginalSuitable");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ObserveDispatch(f,raw with{DeliveryVersion=2}));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-custody-review",(s,a)=>s.ReviewDispatchedCustodyAsync(a,RecoveryRequest(raw.ReviewId),raw),f.RecoveryObserver,Id()));
        var review=await ObserveDispatch(f,raw);var c=Resolution(f,review);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ApproveDispatch(f,c with{EvidenceDigest=new string('0',64)}));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ApproveDispatch(f,c,f.RecoveryObserver));
        await ApproveDispatch(f,c);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ResolveDispatch(f,c with{SaleVersion=4},RecoveryRequest(c.ResolutionId)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ResolveDispatch(f,c with{EvidenceDigest=new string('0',64)},RecoveryRequest(c.ResolutionId)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ResolveDispatch(f,c with{RecoveryApprovalId=Id()},RecoveryRequest(c.ResolutionId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-custody-resolve",(s,a)=>s.ResolveRevokedDispatchAsync(a,RecoveryRequest(c.ResolutionId),c),f.Cashier,Id()));
        await f.Sql("""
            INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@id,@actor,@b,'sales','delivery-custody-resolve')
            """,("id",Id()),("actor",f.ReplacementDriver));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-custody-resolve",(s,a)=>s.ResolveRevokedDispatchAsync(a,RecoveryRequest(c.ResolutionId),c),f.ReplacementDriver));
        await f.Sql("UPDATE branch_members SET \"Enabled\"=false WHERE \"BranchId\"=@b AND \"ActorId\"=@actor",("actor",f.Manager));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ResolveDispatch(f,c,RecoveryRequest(c.ResolutionId)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        Assert.Equal("Dispatched",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
    }
    [Fact]
    public async Task D24_SupervisedDeliveryContinuation_ExactCommandLineageAndNegativeMatrix()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var review=await ObserveDispatch(f,DispatchReviewCommand(f,"ReturnedOriginalSuitable"));
        var resolution=Resolution(f,review);await ApproveDispatch(f,resolution);
        await ResolveDispatch(f,resolution,RecoveryRequest(resolution.ResolutionId));
        var financial=await FinancialStamp();
        var originalOrder=await f.Scalar<string>("SELECT to_jsonb(o)::text FROM sales_order o WHERE branch_id=@b");
        var c=new RecoverDelivery(f.SaleId,4,5,f.ReplacementDriver,"Retry","RETURN-CASE-16");
        var request=Request();
        Task<MutationOutcome> Recover(RecoverDelivery cmd,SalesRequest req,Guid? actor=null,Guid? branch=null)
            =>f.Call("delivery-recover",(s,a)=>s.RecoverDeliveryAsync(a,req,cmd),actor??f.Manager,branch);
        async Task<string> FinancialStamp()=>await f.Scalar<string>("""
            SELECT jsonb_build_array(
              (SELECT jsonb_agg(to_jsonb(j) ORDER BY journal_id) FROM erp_journal j WHERE branch_id=@b),
              (SELECT jsonb_agg(to_jsonb(l) ORDER BY journal_id,line_no) FROM erp_journal_line l WHERE branch_id=@b),
              (SELECT jsonb_agg(to_jsonb(t) ORDER BY tender_id) FROM sales_tender t WHERE branch_id=@b),
              (SELECT jsonb_agg(to_jsonb(m) ORDER BY movement_id) FROM sales_cash_movement m WHERE branch_id=@b),
              (SELECT jsonb_agg(to_jsonb(b) ORDER BY location_id,item_id) FROM erp_stock_balance b WHERE branch_id=@b)
            )::text
            """);
        async Task<string> BusinessStamp()=>await f.Scalar<string>("""
            SELECT jsonb_build_array(
              (SELECT to_jsonb(d) FROM sales_delivery d WHERE branch_id=@b),
              (SELECT to_jsonb(o) FROM sales_order o WHERE branch_id=@b),
              (SELECT count(*) FROM mutation_receipts WHERE "BranchId"=@b),
              (SELECT count(*) FROM audit_entries WHERE "BranchId"=@b),
              (SELECT count(*) FROM outbox WHERE "BranchId"=@b),
              (SELECT last_sequence FROM branch_sequences WHERE branch_id=@b),
              (SELECT count(*) FROM platform_recovery_proof WHERE branch_id=@b)
            )::text
            """);
        var initial=await BusinessStamp();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Recover(c with{SaleVersion=4},request));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Recover(c with{Version=3},request));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Recover(c with{ReturnEvidenceReference="OTHER"},request));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Recover(c with{AssigneeId=f.Kitchen},request));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Recover(c,request,f.Cashier));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Recover(c,request,f.Manager,Id()));
        Assert.Equal(initial,await BusinessStamp());

        async Task CheckCommand<T>(string action,string eventType,string state,Guid actor,SalesRequest req,T cmd,
            Func<Task<MutationOutcome>> call,int auditDelta)
        {
            var seq=await f.Scalar<long>("SELECT last_sequence FROM branch_sequences WHERE branch_id=@b");
            var receipts=await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b");
            var audits=await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b");
            var outbox=await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b");
            var result=await call();Assert.False(result.Replayed);
            var digest=CanonicalHash(cmd);
            Assert.Equal(receipts+1,await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b"));
            Assert.Equal(audits+auditDelta,await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b"));
            Assert.Equal(outbox+1,await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b"));
            Assert.Equal(seq+1,await f.Scalar<long>("SELECT last_sequence FROM branch_sequences WHERE branch_id=@b"));
            Assert.Equal(1L,await f.Scalar<long>("""
                SELECT count(*) FROM mutation_receipts WHERE "BranchId"=@b AND "Operation"=@op
                  AND "Key"=@key AND "SourceId"=@source AND "ActorId"=@actor AND "Resource"=@resource
                  AND "Digest"=@digest AND "Result"=@result
                """,("op",$"sales.{action}.{action}"),("key",req.Key),("source",req.SourceId),("actor",actor),
                ("resource",f.SaleId.ToString("D")),("digest",digest),("result",result.Json)));
            Assert.Equal(1L,await f.Scalar<long>("""
                SELECT count(*) FROM audit_entries WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='sales'
                  AND "Action"=@action AND "Entity"='mutation' AND "EntityId"=@resource
                  AND "Reason"=@digest AND "Correlation"=@key
                """,("actor",actor),("action",action),("resource",f.SaleId.ToString("D")),("digest",digest),("key",req.Key)));
            Assert.Equal(1L,await f.Scalar<long>("""
                SELECT count(*) FROM audit_entries WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='sales'
                  AND "Action"=@action AND "Entity"=@entity AND "EntityId"=@resource
                  AND "Reason"='Authoritative transition' AND "Correlation"=@source
                """,("actor",actor),("action",action),("entity","sales."+action),("resource",f.SaleId.ToString("D")),("source",req.SourceId.ToString("D"))));
            if(action=="delivery-recover")
                Assert.Equal(1L,await f.Scalar<long>("""
                    SELECT count(*) FROM audit_entries WHERE "BranchId"=@b AND "ActorId"=@actor AND "Feature"='sales'
                      AND "Action"=@action AND "Entity"='sales.delivery-recovery' AND "EntityId"=@resource AND "Correlation"=@source
                      AND "Reason"::jsonb=jsonb_build_object('previousAssignee',@old::uuid,'newAssignee',@new::uuid,'previousVersion',4,
                        'reason','Retry','returnEvidenceReference','RETURN-CASE-16')
                    """,("actor",actor),("action",action),("resource",f.SaleId.ToString("D")),("source",req.SourceId.ToString("D")),("old",f.Kitchen),("new",f.ReplacementDriver)));
            Assert.Equal(1L,await f.Scalar<long>("""
                SELECT count(*) FROM outbox WHERE "BranchId"=@b AND "Sequence"=@sequence AND "Type"=@event
                  AND "Payload"::jsonb=jsonb_build_object('saleId',@sale::uuid,'state',@state)
                """,("sequence",seq+1),("event",eventType),("sale",f.SaleId),("state",state)));
            Assert.Equal(financial,await FinancialStamp());
            var after=await BusinessStamp();
            var replay=await call();Assert.True(replay.Replayed);Assert.Equal(result.Json,replay.Json);
            Assert.Equal(after,await BusinessStamp());
        }

        await CheckCommand("delivery-recover","sales.delivery-reassigned","Assigned",f.Manager,request,c,()=>Recover(c,request),3);
        Assert.Equal(originalOrder,await f.Scalar<string>("SELECT to_jsonb(o)::text FROM sales_order o WHERE branch_id=@b"));
        var assigned=await BusinessStamp();
        await Assert.ThrowsAsync<MutationConflictException>(()=>Recover(c,request with{Key=Id().ToString("N")}));
        await Assert.ThrowsAsync<MutationConflictException>(()=>Recover(c with{Reason="Different envelope"},request));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Recover(c,Request()));
        Assert.Equal(assigned,await BusinessStamp());
        await f.Sql("UPDATE sessions SET \"Revoked\"=true WHERE \"ActorId\"=@actor",("actor",f.Manager));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Recover(c,request));
        Assert.Equal(assigned,await BusinessStamp());
        var dispatch=new DeliveryStep(f.SaleId,5,5,"Dispatched");var dispatchRequest=Request();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,dispatchRequest,dispatch),f.Kitchen));
        await CheckCommand("delivery-dispatch","sales.delivery-dispatched","Dispatched",f.ReplacementDriver,dispatchRequest,dispatch,
            ()=>f.Call("delivery-dispatch",(s,a)=>s.DispatchDeliveryAsync(a,dispatchRequest,dispatch),f.ReplacementDriver),2);
        Assert.Equal(originalOrder,await f.Scalar<string>("SELECT to_jsonb(o)::text FROM sales_order o WHERE branch_id=@b"));
        var deliver=new DeliveryStep(f.SaleId,6,5,"Delivered");var deliverRequest=Request();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,deliverRequest,deliver),f.Kitchen));
        await CheckCommand("delivery-deliver","sales.delivery-delivered","Delivered",f.ReplacementDriver,deliverRequest,deliver,
            ()=>f.Call("delivery-deliver",(s,a)=>s.DeliverAsync(a,deliverRequest,deliver),f.ReplacementDriver),2);
        Assert.Equal("Fulfilled",await f.Scalar<string>("SELECT state FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(6L,await f.Scalar<long>("SELECT version FROM sales_order WHERE branch_id=@b"));
        Assert.Equal(7L,await f.Scalar<long>("SELECT version FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM platform_recovery_proof WHERE branch_id=@b"));
    }

    [Fact]
    public async Task D23_RevokedCurrentExecutorSession_ExactRecoveryReplayIsDenied()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var review=await ObserveDispatch(f,DispatchReviewCommand(f,"ReturnedOriginalSuitable"));
        var command=Resolution(f,review);await ApproveDispatch(f,command);
        var request=RecoveryRequest(command.ResolutionId);
        var first=await ResolveDispatch(f,command,request);
        Assert.False(first.Replayed);
        Assert.True((await ResolveDispatch(f,command,request)).Replayed);
        var receipts=await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b");
        var audits=await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b");
        var outbox=await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b");
        await f.Sql("UPDATE sessions SET \"Revoked\"=true WHERE \"ActorId\"=@actor",("actor",f.Cashier));
        Assert.True(await f.Scalar<bool>("SELECT \"Enabled\" FROM branch_members WHERE \"BranchId\"=@b AND \"ActorId\"=@actor",("actor",f.Cashier)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ResolveDispatch(f,command,request));
        Assert.Equal(receipts,await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b"));
        Assert.Equal(audits,await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b"));
        Assert.Equal(outbox,await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        Assert.Equal("Failed",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
    }

    [Fact]
    public async Task D23_NewUnknownObservationInvalidatesPreviouslyApprovedDispatchRecovery()
    {
        await using var f=await Fixture.Create();await PrepareRevokedDispatch(f);
        var review=await ObserveDispatch(f,DispatchReviewCommand(f,"ReturnedOriginalSuitable"));
        var command=Resolution(f,review);await ApproveDispatch(f,command);
        // A separate committed observation supersedes the formerly favorable evidence.
        var later=await ObserveDispatch(f,DispatchReviewCommand(f,"Unknown"));
        Assert.Equal("Unknown",later.Observation);
        var receipts=await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b");
        var audits=await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b");
        var outbox=await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b");
        var journals=await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ResolveDispatch(f,command,RecoveryRequest(command.ResolutionId)));
        Assert.Equal(receipts,await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b"));
        Assert.Equal(audits,await f.Scalar<long>("SELECT count(*) FROM audit_entries WHERE \"BranchId\"=@b"));
        Assert.Equal(outbox,await f.Scalar<long>("SELECT count(*) FROM outbox WHERE \"BranchId\"=@b"));
        Assert.Equal(journals,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_resolution WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_delivery_recovery_approval WHERE branch_id=@b AND consumed_at IS NOT NULL"));
        Assert.Equal("Dispatched",await f.Scalar<string>("SELECT state FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal(3L,await f.Scalar<long>("SELECT version FROM sales_delivery WHERE branch_id=@b"));
        Assert.Equal(5L,await f.Scalar<long>("SELECT version FROM sales_order WHERE branch_id=@b"));
    }

    [Fact]
    public async Task DrawerRecovery_ExactAppliedEvidence_AfterOriginalApprovalRevoked_StillPending()
    {
        await using var f=await Fixture.Create();await f.Open();
        var operation=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,operation,"Expense",250,approval,"Supplies"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),operation,"Expense",250,approval,"Supplies")));
        await f.Sql("UPDATE branch_members SET \"Enabled\"=false WHERE \"BranchId\"=@b AND \"ActorId\"=@actor",("actor",f.Manager));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,Request(),new(f.At(2),operation))));
        var intent=await f.ReadRecoveryIntent(operation,2);
        Assert.Equal("Out",intent.Direction);Assert.Equal(250L,intent.AmountCentavos);Assert.Equal(f.Cashier,intent.OriginalActorId);
        var pendingHash=CanonicalHash(new{Id=operation,Shift=f.ShiftId,Epoch=1L,Actor=f.Cashier,Terminal=f.Terminal,Kind="Expense",Amount=250L,Reason="Supplies",Approval=approval,State="Pending"});
        Assert.Equal(pendingHash,intent.IntentDigest);
        var approvalHash=CanonicalHash(new{action="cash-operation",Id=f.ShiftId,Epoch=1L,Version=1L,Cashier=f.Cashier,Terminal=f.Terminal,operation,kind="Expense",amount=250L,reason="Supplies"});
        Assert.Equal(approvalHash,await f.Scalar<string>("SELECT request_digest FROM sales_approval WHERE branch_id=@b AND approval_id=@id",("id",approval)));
        Assert.NotEqual(approvalHash,pendingHash);
        Assert.NotEqual(pendingHash,CanonicalHash(new{Id=operation,Shift=f.ShiftId,Epoch=1L,Actor=f.Cashier,Terminal=f.Terminal,Kind="Expense",Amount=250L,Reason="Supplies",Approval=approval,State="Applied"}));
        var c=new ReviewDrawerEffect(Id(),operation,f.ShiftId,2,intent.IntentDigest,"Applied","Out",250,null,"DRAWER-16","Independent evidence");
        var request=RecoveryRequest(c.ReviewId);
        var result=Read<DrawerEffectReviewView>(await f.Call("drawer-recovery-review",(s,a)=>s.ReviewDrawerEffectAsync(a,request,c),f.RecoveryObserver));
        Assert.Equal("Pending",result.State);
        Assert.Equal(CanonicalHash(new{branch=f.Branch,observer=f.RecoveryObserver,intent,command=c}),result.EvidenceDigest);
        Assert.Equal(result.EvidenceDigest,await f.Scalar<string>("SELECT evidence_digest FROM sales_drawer_recovery_review WHERE branch_id=@b AND review_id=@id",("id",c.ReviewId)));
        Assert.True((await f.Call("drawer-recovery-review",(s,a)=>s.ReviewDrawerEffectAsync(a,request,c),f.RecoveryObserver)).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_drawer_recovery_review WHERE branch_id=@b AND observed_centavos=250 AND observed_direction='Out' AND observed_effect_at IS NULL"));
        // A 02500-only deployment must not turn this legacy observation into
        // settlement merely because new named permissions were assigned.
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM pg_class WHERE relnamespace='public'::regnamespace AND relname='platform_historical_fence'"));
        await f.Sql("""
            INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action")
            VALUES(@id,@approver,@b,'sales','drawer-recovery-approve'),(@id2,@executor,@b,'sales','drawer-recovery-resolve')
            """,("id",Id()),("id2",Id()),("approver",f.ReplacementDriver),("executor",f.Kitchen));
        var dedicated=new HistoricalDrawerRecoveryCommand(operation,c.ReviewId,Id(),Id(),f.Kitchen,2,new string('A',64),new string('B',64));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("drawer-recovery-approve",(s,a)=>{
            Assert.Equal(f.ReplacementDriver,a.ActorId);
            return s.ApproveHistoricalDrawerAsync(a,RecoveryRequest(dedicated.ApprovalId),dedicated);
        },f.ReplacementDriver));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("drawer-recovery-resolve",(s,a)=>{
            Assert.Equal(f.Kitchen,a.ActorId);
            return s.ResolveHistoricalDrawerAsync(a,RecoveryRequest(dedicated.ResolutionId),dedicated);
        },f.Kitchen));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM mutation_receipts WHERE \"BranchId\"=@b AND \"Operation\" IN ('sales.drawer-recovery-approve.drawer-recovery-approve','sales.drawer-recovery-resolve.drawer-recovery-resolve')"));
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_drawer_operation WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",operation)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,9750));
    }
    [Fact]
    public async Task DrawerRecovery_WrongDigestDirectionAmount_UnknownEvidenceNeverSettles()
    {
        await using var f=await Fixture.Create();await f.Open();
        var operation=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,operation,"CashIn",250,approval,"Float"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),operation,"CashIn",250,approval,"Float")));
        var intent=await f.ReadRecoveryIntent(operation,2);
        Assert.Equal("In",intent.Direction);
        var c=new ReviewDrawerEffect(Id(),operation,f.ShiftId,2,intent.IntentDigest,"Applied","In",250,null,"DRAWER-IN","Independent evidence");
        foreach(var bad in new[]{c with{IntentDigest=new string('0',64)},c with{ObservedDirection="Out"},c with{ObservedCentavos=251},c with{ExpectedShiftVersion=1}})
            await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("drawer-recovery-review",(s,a)=>s.ReviewDrawerEffectAsync(a,RecoveryRequest(bad.ReviewId),bad),f.RecoveryObserver));
        await f.Sql("UPDATE erp_period SET locked=true WHERE branch_id=@b");
        var unknown=c with{Observation="Unknown",ObservedDirection=null,ObservedCentavos=null};
        Assert.Equal("Pending",Read<DrawerEffectReviewView>(await f.Call("drawer-recovery-review",(s,a)=>s.ReviewDrawerEffectAsync(a,RecoveryRequest(unknown.ReviewId),unknown),f.RecoveryObserver)).State);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_drawer_recovery_review WHERE branch_id=@b AND observed_centavos IS NULL AND observed_direction IS NULL"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",operation)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,10000));
    }


    [Theory]
    [InlineData("CashIn","drawer_cash_in",1)]
    [InlineData("CashOut","drawer_cash_out",-1)]
    [InlineData("Drop","drawer_drop",-1)]
    [InlineData("Expense","cash_expense",-1)]
    public async Task D27_OrdinaryDrawer_AllKinds_LostResponseAndExactClose(string kind,string posting,int direction)
    {
        await using var f=await Fixture.Create();await f.Open();
        var op=Id();var approval=Id();const long amount=250;
        await f.ApproveDrawer(new(f.ShiftId,1,op,kind,amount,approval,"Verified ordinary movement"));
        var begin=new BeginDrawerOperation(f.At(1),op,kind,amount,approval,"Verified ordinary movement");
        var intent=Request();
        Task<MutationOutcome> Begin(SalesRequest request,BeginDrawerOperation c)=>f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,request,c));
        var initial=await Begin(intent,begin);
        Assert.False(initial.Replayed);
        var intentReplay=await Begin(intent,begin);
        Assert.True(intentReplay.Replayed);Assert.Equal(initial.Json,intentReplay.Json);
        await Assert.ThrowsAsync<MutationConflictException>(()=>Begin(intent,begin with{AmountCentavos=251}));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,10000));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(2),null,""))));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        var complete=Request();
        Task<MutationOutcome> Finish(SalesRequest request)=>f.Call("drawer-operation-complete",(s,a)=>s.CompleteDrawerOperationAsync(a,request,new(f.At(2),op)));
        var first=await Finish(complete);var result=Read<DrawerOperationView>(first);
        Assert.False(first.Replayed);Assert.Equal("Applied",result.State);Assert.Equal(3L,result.ShiftVersion);Assert.NotNull(result.JournalId);
        var replay=await Finish(complete);Assert.True(replay.Replayed);Assert.Equal(first.Json,replay.Json);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Finish(Request()));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b AND source_id=@id AND movement_id=@id AND actor_id=@actor AND amount_centavos=@amount AND direction=@sign AND movement_type=@kind",("id",op),("actor",f.Cashier),("amount",amount),("sign",(short)direction),("kind",kind)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id AND subject_id=@id AND journal_id=@journal AND approval_id=@approval AND actor=@actor AND approved_by=@manager AND posting_type=@posting AND business_date=@day",("id",op),("journal",result.JournalId!.Value),("approval",approval),("actor",f.Cashier),("manager",f.Manager),("posting",posting),("day",f.Day)));
        Assert.Equal(2L,await f.Scalar<long>("SELECT count(*) FROM erp_journal_line WHERE branch_id=@b AND journal_id=@id",("id",result.JournalId.Value)));
        Assert.Equal(amount,(long)await f.Scalar<decimal>("SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=@b AND journal_id=@id",("id",result.JournalId.Value)));
        Assert.Equal(amount,(long)await f.Scalar<decimal>("SELECT sum(credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND journal_id=@id",("id",result.JournalId.Value)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_approval WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NOT NULL",("id",approval)));
        var expected=10000+direction*amount;
        await f.Count(3,expected);
        Assert.Equal(expected,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
        Assert.Equal("Closed",Read<ShiftView>(await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"")))).State);
    }

    [Fact]
    public async Task D27_ReviewedDrawer_CannotCancelUncertainOrApplied_ExplicitZeroEffectCanClose()
    {
        await using var f=await Fixture.Create();await f.Open();
        var op=Id();var approval=Id();
        await f.ApproveDrawer(new(f.ShiftId,1,op,"Expense",250,approval,"Supplies"));
        await f.Call("drawer-operation-intent",(s,a)=>s.BeginDrawerOperationAsync(a,Request(),new(f.At(1),op,"Expense",250,approval,"Supplies")));
        var intent=await f.ReadRecoveryIntent(op,2);
        var review=new ReviewDrawerEffect(Id(),op,f.ShiftId,2,intent.IntentDigest,"Unknown",null,null,null,"D27-EVIDENCE","Independent observation");
        Task<MutationOutcome> Observe(ReviewDrawerEffect c)=>f.Call("drawer-recovery-review",(s,a)=>s.ReviewDrawerEffectAsync(a,RecoveryRequest(c.ReviewId),c),f.RecoveryObserver);
        var cancel=new CancelDrawerOperation(f.ShiftId,2,op,"Verified fully returned");
        Task<MutationOutcome> Cancel(SalesRequest request)=>f.Call("drawer-operation-cancel",(s,a)=>s.CancelDrawerOperationAsync(a,request,cancel),f.Manager);
        await Observe(review);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Cancel(Request()));
        var applied=review with{ReviewId=Id(),Observation="Applied",ObservedDirection="Out",ObservedCentavos=250};
        await Observe(applied);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Cancel(Request()));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Count(2,9750));
        Assert.Equal("Pending",await f.Scalar<string>("SELECT state FROM sales_drawer_operation WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",op)));
        var noEffect=review with{ReviewId=Id(),Observation="NoEffect",ObservedCentavos=0,EvidenceReference="D27-VERIFIED-RETURN",Reason="Independently verified full physical return"};
        await Observe(noEffect);
        var req=Request();var cancelled=await Cancel(req);
        Assert.Equal("Cancelled",Read<DrawerOperationView>(cancelled).State);
        var replay=await Cancel(req);Assert.True(replay.Replayed);Assert.Equal(cancelled.Json,replay.Json);
        Assert.Equal(3L,await f.Scalar<long>("SELECT count(*) FROM sales_drawer_recovery_review WHERE branch_id=@b AND operation_id=@id",("id",op)));
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_drawer_recovery_review WHERE branch_id=@b AND operation_id=@id AND observation='Applied' AND observed_centavos=250",("id",op)));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b AND source_event_id=@id",("id",op)));
        await f.Count(3,10000);
        Assert.Equal(10000L,await f.Scalar<long>("SELECT expected_centavos FROM sales_count WHERE branch_id=@b"));
        Assert.Equal("Closed",Read<ShiftView>(await f.Call("close",(s,a)=>s.CloseAsync(a,Request(),new(f.At(4),null,"")))).State);
    }

    [Fact]
    public async Task DirectElectronicCheckout_WithoutRoutineManager_PreservesGuardsAndReceiptRecord()
    {
        await using var f=await Fixture.Create();await f.Open();await f.Confirm();
        var t1=Id();var r1=Request();
        // Requires explicit merchant evidence verification checkbox
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,Request(),new(f.At(1),f.SaleId,1,t1,"GCASH","GC-DIR-1",7000,false))));
        // Unauthorized role cannot confirm electronic payment
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,Request(),new(f.At(1),f.SaleId,1,t1,"GCASH","GC-DIR-1",7000,true)),f.Kitchen));
        // Partial electronic tender confirms immediately without manager, creates no ticket or receipt yet
        var cmd1=new ConfirmElectronic(f.At(1),f.SaleId,1,t1,"gcash","gc-dir-1",7000,true);
        var part=Read<TenderView>(await f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,r1,cmd1)));
        Assert.Equal("Confirmed",part.State);Assert.False(part.FullyPaid);Assert.Equal(7000L,part.PaidCentavos);Assert.Equal(13000L,part.RemainingCentavos);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b"));
        // Exact replay is idempotent
        Assert.True((await f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,r1,cmd1))).Replayed);
        // Duplicate transaction reference on same channel rejected even across orders
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,Request(),new(f.At(1),f.SaleId,2,Id(),"GCASH","GC-DIR-1",1000,true))));
        // Complete remaining ₱130 in Cash -> creates 1 kitchen ticket cleanly
        await f.Call("cash-intent",(s,a)=>s.BeginCashAsync(a,Request(),new(f.At(1),f.SaleId,2,f.ExchangeId,15000)));
        var cashReq=Request();var cashCmd=new CompleteCash(f.At(2),f.SaleId,2,f.ExchangeId);
        await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,cashReq,cashCmd));
        Assert.True((await f.Call("cash-complete",(s,a)=>s.CompleteCashAsync(a,cashReq,cashCmd))).Replayed);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b AND sale_id=@s",("s",f.SaleId)));
        // Full direct Maya checkout on a second customer order without any manager action
        var sale2=Id();
        await f.Call("confirm",(s,a)=>s.ConfirmAsync(a,Request(),new(f.At(3),sale2,f.Variant,f.Revision,1)));
        var full=Read<TenderView>(await f.Call("electronic-confirm",(s,a)=>s.ConfirmElectronicAsync(a,Request(),new(f.At(3),sale2,1,Id(),"MAYA","MAYA-DIRECT-02",10000,true))));
        Assert.True(full.FullyPaid);Assert.Equal(0L,full.RemainingCentavos);
        Assert.Equal(1L,await f.Scalar<long>("SELECT count(*) FROM sales_ticket WHERE branch_id=@b AND sale_id=@s",("s",sale2)));
        Assert.Equal(17000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Clearing)));
        Assert.Equal(13000m,await f.Scalar<decimal>("SELECT sum(debit_centavos-credit_centavos) FROM erp_journal_line WHERE branch_id=@b AND account_id=@id",("id",f.Cash)));
    }

}
#endif
