#if SALES_PLATFORM
using System.Security.Cryptography;
using System.Text.Json;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Cafe.Api.Modules.Sales.Domain;
using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Forge.OperationalLifecycle;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Cafe.Sales.Tests;

/// <summary>
/// Real PostgreSQL conformance suite verifying FORGE Operational Lifecycle Engine adoption
/// (LC-01 through LC-11) and unmodified upstream library provenance (967f80736c4bdb0f6ac9b40c80fac667c9f3a77f).
/// </summary>
public sealed class PostgresForgeLifecycleConformanceTests
{
    private static Guid Id() => Guid.NewGuid();
    private static SalesRequest Req() => new(Id(), Id().ToString("N"));
    private static T Read<T>(MutationOutcome o) => JsonSerializer.Deserialize<T>(o.Json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private sealed class LifecycleFixture : IAsyncDisposable
    {
        private readonly string _root, _name, _cs;
        public Guid Branch { get; } = Id();
        public Guid Cashier { get; } = Id();
        public Guid Manager { get; } = Id();
        public Guid Kitchen { get; } = Id();
        public Guid DualRoleOwner { get; } = Id();
        private Guid CashierSession { get; } = Id();
        public Guid ManagerSession { get; } = Id();
        private Guid KitchenSession { get; } = Id();
        private Guid DualRoleOwnerSession { get; } = Id();
        public Guid Drawer { get; } = Id();
        public Guid Terminal { get; } = Id();
        public Guid Variant { get; } = Id();
        public Guid Revision { get; } = Id();
        public StockKey Stock { get; } = new(Id(), Id());
        public DateOnly Day { get; } = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));

        private LifecycleFixture(string root)
        {
            _root = root;
            _name = "forge_lc_" + Id().ToString("N");
            _cs = new NpgsqlConnectionStringBuilder(root) { Database = _name, Pooling = false }.ConnectionString;
        }

        public CafeDbContext Db() => new(new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(_cs).Options);

        public static async Task<LifecycleFixture> CreateAsync()
        {
            var root = Environment.GetEnvironmentVariable("CAFE_TEST_PG")
                ?? throw new InvalidOperationException("Real PostgreSQL CAFE_TEST_PG required");
            var f = new LifecycleFixture(root);
            await using (var conn = new NpgsqlConnection(f._root))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("CREATE DATABASE " + f._name, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            try
            {
                await using var db = f.Db();
                await db.Database.MigrateAsync();
                db.Branches.Add(new(f.Branch));
                foreach (var (actor, session, actions) in new[]
                {
                    (f.Cashier, f.CashierSession, new[] { "shift.read", "open", "confirm", "confirm-cart", "cash-intent", "cash-complete", "evidence-submit", "drawer-operation-complete", "blind-view", "count", "close", "fulfill" }),
                    (f.Manager, f.ManagerSession, new[] { "shift.read", "close-review", "approve-close", "approve-cash-operation", "report.read" }),
                    (f.Kitchen, f.KitchenSession, new[] { "kitchen-ack", "prepare", "ready" }),
                    (f.DualRoleOwner, f.DualRoleOwnerSession, new[] { "shift.read", "open", "count", "close", "close-review", "approve-close" })
                })
                {
                    db.Members.Add(new(f.Branch, actor, true));
                    db.Sessions.Add(new(session, actor, SessionTokens.Digest(SessionTokens.Generate()), DateTimeOffset.UtcNow.AddHours(1), false));
                    foreach (var action in actions)
                        db.Grants.Add(new(Id(), actor, f.Branch, "sales", action));
                }
                db.Features.Add(new(f.Branch, "sales", true));
                db.Features.Add(new(f.Branch, "erp", true));
                db.Grants.Add(new(Id(), f.Manager, f.Branch, "erp", "execute"));
                db.Grants.Add(new(Id(), f.Manager, f.Branch, "erp", "approve_finance"));
                await db.SaveChangesAsync();

                await f.ExecSql("INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled,label) VALUES(@b,@d,@t,true,'Main Counter #1')", ("d", f.Drawer), ("t", f.Terminal));
                await f.ExecSql("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@b,@l,@i,0,0,0,0,0)", ("l", f.Stock.LocationId), ("i", f.Stock.ItemId));
                await f.ExecSql("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@b,@v,@r,'Iced Latte',15000,@l,@i,1,true)", ("v", f.Variant), ("r", f.Revision), ("l", f.Stock.LocationId), ("i", f.Stock.ItemId));

                var inv = Id(); var rcpt = Id(); var cash = Id(); var tc = Id(); var cogs = Id();
                foreach (var (acc, code) in new[] { (inv, "inv"), (rcpt, "rcpt"), (cash, "cash"), (tc, "tc"), (cogs, "cogs") })
                    await f.ExecSql("INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES(@b,@id,@code,true,'synthetic')", ("id", acc), ("code", code));
                foreach (var (kind, d, c) in new[] { ("inventory_receipt", inv, rcpt), ("tender_cash", cash, tc), ("cost_of_goods", cogs, inv) })
                    await f.ExecSql("INSERT INTO erp_posting_map(branch_id,posting_type,debit_account_id,credit_account_id,policy_approved) VALUES(@b,@kind,@d,@c,true)", ("kind", kind), ("d", d), ("c", c));
                await f.ExecSql("INSERT INTO erp_period(branch_id,period_id,start_date,end_date,locked,version) VALUES(@b,@id,@start,@end,false,0)", ("id", Id()), ("start", f.Day.AddDays(-1)), ("end", f.Day.AddDays(1)));

                await using var stockDb = f.Db();
                var access = new BranchAccess(stockDb);
                var scope = await access.RequireAsync(f.ManagerSession, f.Branch, "erp", "execute", default) ?? throw new UnauthorizedAccessException();
                await new PlatformTransactions(stockDb, access).ExecuteAsync(scope, (w, ct) => new PostgresErpTransactions().ReceiveAsync(w, new ReceiveStock(Id(), f.Stock, 50, 5000, 0, f.Day), ct), default);
                return f;
            }
            catch
            {
                await f.DisposeAsync();
                throw;
            }
        }

        public async Task ExecSql(string sql, params (string, object?)[] args)
        {
            await using var conn = new NpgsqlConnection(_cs);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("b", Branch);
            foreach (var (k, v) in args)
                cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<long> ScalarLong(string sql, params (string, object?)[] args)
        {
            await using var conn = new NpgsqlConnection(_cs);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("b", Branch);
            foreach (var (k, v) in args)
                cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        public async Task<Guid> ScalarGuid(string sql, params (string, object?)[] args)
        {
            await using var conn = new NpgsqlConnection(_cs);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("b", Branch);
            foreach (var (k, v) in args)
                cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            return (Guid)(await cmd.ExecuteScalarAsync())!;
        }

        public async Task<MutationOutcome> Call(string action, Func<SalesTransactions, BranchScope, Task<MutationOutcome>> fn, Guid? actor = null, ApprovalContext? approval = null)
        {
            var a = actor ?? Cashier;
            var session = a == Cashier ? CashierSession : a == Manager ? ManagerSession : a == Kitchen ? KitchenSession : DualRoleOwnerSession;
            await using var db = Db();
            var access = new BranchAccess(db);
            var scope = await access.RequireAsync(session, Branch, "sales", action, default) ?? throw new UnauthorizedAccessException();
            var erp = new PostgresErpTransactions();
            return await fn(new SalesTransactions(new PlatformTransactions(db, access, approval), erp, access, erp), scope);
        }

        public async Task<CafeShiftLifecycleResponse> Snapshot(Guid? actor = null)
        {
            var a = actor ?? Cashier;
            var session = a == Cashier ? CashierSession : a == Manager ? ManagerSession : a == Kitchen ? KitchenSession : DualRoleOwnerSession;
            await using var db = Db();
            var access = new BranchAccess(db);
            var scope = await access.RequireAsync(session, Branch, "sales", "shift.read", default) ?? throw new UnauthorizedAccessException();
            var canOperate = await IamPolicy.HasGrantAsync(db, a, Branch, "sales", "open", default);
            var canSupervise = await IamPolicy.HasGrantAsync(db, a, Branch, "sales", "approve-close", default);
            var erp = new PostgresErpTransactions();
            var tx = new PlatformTransactions(db, access);
            var svc = new SalesTransactions(tx, erp, access, erp);
            return await tx.ExecuteAsync(scope, (w, ct) => svc.ReadShiftLifecycleAsync(w, Terminal, canOperate, canSupervise, ct), default);
        }

        public async ValueTask DisposeAsync()
        {
            await using var conn = new NpgsqlConnection(_root);
            await conn.OpenAsync();
            await using var drop = new NpgsqlCommand("DROP DATABASE IF EXISTS " + _name + " WITH (FORCE)", conn);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public void Vendored_forge_lifecycle_libraries_match_exact_sha256_provenance()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "vendor", "forge-operational-lifecycle")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var vendorRoot = Path.Combine(dir!.FullName, "vendor", "forge-operational-lifecycle");
        var provenancePath = Path.Combine(vendorRoot, "PROVENANCE.json");
        Assert.True(File.Exists(provenancePath));

        using var doc = JsonDocument.Parse(File.ReadAllText(provenancePath));
        Assert.Equal("967f80736c4bdb0f6ac9b40c80fac667c9f3a77f", doc.RootElement.GetProperty("sourceCommitSha").GetString());
        Assert.True(doc.RootElement.GetProperty("unmodified").GetBoolean());

        foreach (var entry in doc.RootElement.GetProperty("files").EnumerateArray())
        {
            var rel = entry.GetProperty("vendoredPath").GetString()!;
            var expectedSha = entry.GetProperty("sha256").GetString()!;
            var full = Path.Combine(vendorRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Missing vendored file: {rel}");
            var actualSha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(full)));
            Assert.Equal(expectedSha, actualSha);
        }
    }

    [Fact]
    public async Task LC01_to_LC10_Full_balanced_lifecycle_from_closed_to_closed_with_pause_blind_barrier_and_relock()
    {
        await using var f = await LifecycleFixture.CreateAsync();

        // LC-01: CLOSED snapshot locks counter & denies transaction with zero writes
        var closedSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Closed, closedSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Locked, closedSnap.Snapshot.OperationalSurface);
        Assert.Contains(PosShiftAction.OpenShift, closedSnap.Snapshot.AllowedActions);
        Assert.Contains("CREATE_ORDER", closedSnap.Snapshot.BlockedOperations.Keys);
        Assert.Null(closedSnap.Custody);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(new Custody(Id(), f.Terminal, 1, 1), Id(), f.Variant, f.Revision, 1))));
        Assert.Equal(0L, await f.ScalarLong("SELECT count(*) FROM sales_order WHERE branch_id=@b"));

        // LC-02: Negative opening float fails validation and keeps shift CLOSED
        var badShiftId = Id();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(badShiftId, f.Drawer, f.Terminal, -100))));
        Assert.Equal(PosShiftState.Closed, (await f.Snapshot()).Snapshot.CurrentState);

        // LC-03: Valid open + exact idempotency replay
        var shiftId = Id();
        var openReq = Req();
        var openCmd = new OpenDrawer(shiftId, f.Drawer, f.Terminal, 10000);
        var openRes1 = await f.Call("open", (s, a) => s.OpenAsync(a, openReq, openCmd));
        var openRes2 = await f.Call("open", (s, a) => s.OpenAsync(a, openReq, openCmd));
        Assert.False(openRes1.Replayed);
        Assert.True(openRes2.Replayed);
        Assert.Equal(1L, await f.ScalarLong("SELECT count(*) FROM sales_shift WHERE branch_id=@b AND shift_id=@id", ("id", shiftId)));

        var activeSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Active, activeSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Unlocked, activeSnap.Snapshot.OperationalSurface);
        Assert.Null(activeSnap.Snapshot.Data.ExpectedCashCentavos);
        Assert.Null(activeSnap.Snapshot.Data.CashVarianceCentavos);
        var c1 = new Custody(shiftId, f.Terminal, activeSnap.Custody!.Epoch, activeSnap.Custody.Version);

        // LC-04: Pause locks counter; transactions blocked; Resume unlocks counter
        var pauseRes = await f.Call("open", (s, a) => s.PauseShiftAsync(a, Req(), new PauseShiftCommand(c1, "Lunch break")));
        var pausedView = Read<ShiftView>(pauseRes);
        Assert.Equal("Paused", pausedView.State);
        var pausedSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Paused, pausedSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Locked, pausedSnap.Snapshot.OperationalSurface);
        Assert.Equal("Lunch break", pausedSnap.Snapshot.Data.PauseReason);
        Assert.Null(pausedSnap.Snapshot.Data.ExpectedCashCentavos);
        var cPaused = new Custody(shiftId, f.Terminal, pausedView.Epoch, pausedView.Version);

        var blockedEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(cPaused, Id(), f.Variant, f.Revision, 1))));
        Assert.Contains("paused", blockedEx.Message, StringComparison.OrdinalIgnoreCase);

        var resumeRes = await f.Call("open", (s, a) => s.ResumeShiftAsync(a, Req(), new ResumeShiftCommand(cPaused)));
        var resumedView = Read<ShiftView>(resumeRes);
        Assert.Equal("Open", resumedView.State);

        // Process a real cash sale + kitchen fulfillment while ACTIVE
        var saleId = Id();
        var exchId = Id();
        var cActive = new Custody(shiftId, f.Terminal, resumedView.Epoch, resumedView.Version);
        await f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(cActive, saleId, f.Variant, f.Revision, 1)));
        var intentRes = await f.Call("cash-intent", (s, a) => s.BeginCashAsync(a, Req(), new CashIntent(cActive, saleId, 1, exchId, 20000)));
        var intentView = Read<ExchangeView>(intentRes);
        cActive = cActive with { Version = intentView.ShiftVersion };
        await f.Call("cash-complete", (s, a) => s.CompleteCashAsync(a, Req(), new CompleteCash(cActive, saleId, 1, exchId)));
        cActive = cActive with { Version = cActive.Version + 1 };

        // Fulfill order so close obligations are cleared
        var outboxId = await f.Db().Database.SqlQuery<Guid>($"SELECT outbox_id AS \"Value\" FROM sales_ticket WHERE branch_id={f.Branch} AND sale_id={saleId}").SingleAsync();
        await f.Call("kitchen-ack", (s, a) => s.AcknowledgeAsync(a, Req(), new KitchenDelivery(saleId, 2, outboxId)), f.Kitchen);
        await f.Call("prepare", (s, a) => s.PrepareAsync(a, Req(), new KitchenStep(saleId, 3)), f.Kitchen);
        await f.Call("ready", (s, a) => s.ReadyAsync(a, Req(), new KitchenStep(saleId, 4)), f.Kitchen);
        await f.Call("fulfill", (s, a) => s.FulfillAsync(a, Req(), new KitchenStep(saleId, 5)));

        // LC-06: Cannot skip blind count directly from ACTIVE (CloseAsync & strict CountAsync both reject)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("close", (s, a) => s.CloseAsync(a, Req(), new CloseDrawer(cActive, null, "Skip attempt"))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("count", (s, a) => s.CountAsync(a, Req(), new BlindCount(cActive, 25000, RequireInitiated: true))));

        // LC-05: Initiate close locks counter & strictly redacts expected cash in wire JSON
        var initRes = await f.Call("count", (s, a) => s.InitiateCloseAsync(a, Req(), new InitiateCloseCommand(cActive, "End of shift")));
        var initView = Read<ShiftView>(initRes);
        Assert.Equal("ClosingBlindCount", initView.State);
        var blindSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.ClosingBlindCount, blindSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.ProgressiveStep, blindSnap.Snapshot.OperationalSurface);
        Assert.True(blindSnap.Snapshot.BlindPhase);
        Assert.Null(blindSnap.Snapshot.Data.ExpectedCashCentavos);
        Assert.Null(blindSnap.Snapshot.Data.CashVarianceCentavos);
        var wireJson = JsonSerializer.Serialize(blindSnap.Snapshot, CafePosShiftLifecycleAdapter.WireJson);
        Assert.Contains("\"currentState\":\"CLOSING_BLIND_COUNT\"", wireJson);
        Assert.Contains("\"expectedCashCentavos\":null", wireJson);
        Assert.Contains("\"cashVarianceCentavos\":null", wireJson);

        var cBlind = new Custody(shiftId, f.Terminal, initView.Epoch, initView.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(cBlind, Id(), f.Variant, f.Revision, 1))));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("close", (s, a) => s.CloseAsync(a, Req(), new CloseDrawer(cBlind, null, "Skip blind count"))));

        // LC-07: Submit exact blind count (10000 opening + 15000 sale = 25000) -> CLOSING_RECONCILIATION reveals expected/variance
        var countRes = await f.Call("count", (s, a) => s.CountAsync(a, Req(), new BlindCount(cBlind, 25000, RequireInitiated: true)));
        var countView = Read<ShiftView>(countRes);
        Assert.Equal("Counted", countView.State);

        var reconSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.ClosingReconciliation, reconSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.ProgressiveStep, reconSnap.Snapshot.OperationalSurface);
        Assert.False(reconSnap.Snapshot.BlindPhase);
        Assert.Equal(25000L, reconSnap.Snapshot.Data.ExpectedCashCentavos);
        Assert.Equal(25000L, reconSnap.Snapshot.Data.CountedCashCentavos);
        Assert.Equal(0L, reconSnap.Snapshot.Data.CashVarianceCentavos);
        Assert.False(reconSnap.Snapshot.Data.RequiresVarianceAuthorization);
        Assert.Contains(PosShiftAction.FinalizeClose, reconSnap.Snapshot.AllowedActions);

        // Counter still locked during reconciliation
        var cRecon = new Custody(shiftId, f.Terminal, countView.Epoch, countView.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(cRecon, Id(), f.Variant, f.Revision, 1))));

        // Balanced shift rejects unnecessary variance authorization request
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("close", (s, a) => s.RequestVarianceAuthorizationAsync(a, Req(), new RequestVarianceAuthorizationCommand(cRecon, "Not needed"))));

        // LC-10: Finalize close -> CLOSED with persisted summary & immediate counter re-lock
        var closeRes = await f.Call("close", (s, a) => s.CloseAsync(a, Req(), new CloseDrawer(cRecon, null, "Balanced EOD")));
        var closedView = Read<ShiftView>(closeRes);
        Assert.Equal("Closed", closedView.State);

        var finalSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Closed, finalSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Locked, finalSnap.Snapshot.OperationalSurface);
        Assert.NotNull(finalSnap.Snapshot.Data.LastClosedSummary);
        Assert.Equal(25000L, finalSnap.Snapshot.Data.LastClosedSummary!.ExpectedCashCentavos);
        Assert.Equal(25000L, finalSnap.Snapshot.Data.LastClosedSummary.CountedCashCentavos);
        Assert.Equal(0L, finalSnap.Snapshot.Data.LastClosedSummary.CashVarianceCentavos);

        // Post-close counter sale immediately refused
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("confirm", (s, a) => s.ConfirmAsync(a, Req(), new ConfirmOrder(new Custody(shiftId, f.Terminal, closedView.Epoch, closedView.Version), Id(), f.Variant, f.Revision, 1))));
    }

    [Fact]
    public async Task LC08_LC09_LC11_Variance_authorization_dual_control_unauthorized_role_and_concurrent_open_race()
    {
        await using var f = await LifecycleFixture.CreateAsync();

        // LC-11: Concurrent double-open race on the same drawer/terminal -> exactly one succeeds
        var raceShiftA = Id();
        var raceShiftB = Id();
        var t1 = f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(raceShiftA, f.Drawer, f.Terminal, 10000)));
        var t2 = f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(raceShiftB, f.Drawer, f.Terminal, 10000)));
        var results = await Task.WhenAll(
            t1.ContinueWith(x => x.IsCompletedSuccessfully),
            t2.ContinueWith(x => x.IsCompletedSuccessfully));
        Assert.Equal(1, results.Count(ok => ok));
        var activeSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Active, activeSnap.Snapshot.CurrentState);
        var shiftId = activeSnap.Custody!.ShiftId;
        var c = new Custody(shiftId, f.Terminal, activeSnap.Custody.Epoch, activeSnap.Custody.Version);

        // Pause -> InitiateClose direct path
        var pRes = Read<ShiftView>(await f.Call("open", (s, a) => s.PauseShiftAsync(a, Req(), new PauseShiftCommand(c, "Emergency"))));
        c = c with { Version = pRes.Version };
        var iRes = Read<ShiftView>(await f.Call("count", (s, a) => s.InitiateCloseAsync(a, Req(), new InitiateCloseCommand(c, "Emergency close", IsEmergencyOutage: true))));
        c = c with { Version = iRes.Version };

        // Submit blind count with ₱5.00 shortage (9500 vs 10000 expected)
        var cntRes = Read<ShiftView>(await f.Call("count", (s, a) => s.CountAsync(a, Req(), new BlindCount(c, 9500, RequireInitiated: true))));
        c = c with { Version = cntRes.Version };

        // LC-08: Variance exceeds zero tolerance -> direct CloseAsync blocked; snapshot requests supervisor authorization
        var reconSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.ClosingReconciliation, reconSnap.Snapshot.CurrentState);
        Assert.Equal(-500L, reconSnap.Snapshot.Data.CashVarianceCentavos);
        Assert.True(reconSnap.Snapshot.Data.RequiresVarianceAuthorization);
        Assert.Contains(PosShiftAction.RequestVarianceAuthorization, reconSnap.Snapshot.AllowedActions);
        Assert.DoesNotContain(PosShiftAction.FinalizeClose, reconSnap.Snapshot.AllowedActions);

        var directCloseEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("close", (s, a) => s.CloseAsync(a, Req(), new CloseDrawer(c, null, "Try bypass"))));
        Assert.Contains("SUPERVISOR_AUTHORIZATION_REQUIRED", directCloseEx.Message);

        // Transition CLOSING_RECONCILIATION -> CLOSING_AUTHORIZATION
        var authReqRes = Read<ShiftView>(await f.Call("close", (s, a) => s.RequestVarianceAuthorizationAsync(a, Req(), new RequestVarianceAuthorizationCommand(c, "Recounted drawer; 5 PHP short"))));
        Assert.Equal("ClosingAuthorization", authReqRes.State);

        var authSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.ClosingAuthorization, authSnap.Snapshot.CurrentState);
        Assert.Equal("Recounted drawer; 5 PHP short", authSnap.Custody!.VarianceNote);
        Assert.DoesNotContain(PosShiftAction.AuthorizeAndFinalizeClose, authSnap.Snapshot.AllowedActions);

        // LC-09: Unauthorized role (Cashier & Kitchen) cannot authorize close (403)
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReqRes.Version, cntRes.Version, Id(), "Self-approve")), f.Cashier));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReqRes.Version, cntRes.Version, Id(), "Kitchen attempt")), f.Kitchen));

        // Stale shift version on AuthorizeAndCloseAsync fails cleanly (LC-11 concurrency protection)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReqRes.Version - 1, cntRes.Version, Id(), "Stale version")), f.Manager));

        // Independent Manager authorizes and finalizes close atomically (CLOSING_AUTHORIZATION -> CLOSED)
        // WITH populated ApprovalContext exactly as QualificationRoutes.cs sets it over HTTP!
        var mgrApprovalId = Id();
        var mgrReason = "Verified 5 PHP shortage";
        var mgrApprovalCtx = new ApprovalContext { Pending = new(mgrApprovalId, shiftId, cntRes.Version, mgrReason) };
        var mgrCloseRes = Read<ShiftView>(await f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReqRes.Version, cntRes.Version, mgrApprovalId, mgrReason)), f.Manager, mgrApprovalCtx));
        Assert.Equal("Closed", mgrCloseRes.State);
        Assert.Equal(1L, await f.ScalarLong("SELECT count(*) FROM sales_approval_context WHERE branch_id=@b AND approval_id=@id AND shift_version=@v", ("id", mgrApprovalId), ("v", cntRes.Version)));

        var closedSnap = await f.Snapshot();
        Assert.Equal(PosShiftState.Closed, closedSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Locked, closedSnap.Snapshot.OperationalSurface);
        Assert.NotNull(closedSnap.Snapshot.Data.LastClosedSummary);
        Assert.Equal(-500L, closedSnap.Snapshot.Data.LastClosedSummary!.CashVarianceCentavos);
        Assert.True(closedSnap.Snapshot.Data.LastClosedSummary.VarianceFlagged);
        Assert.NotNull(closedSnap.Snapshot.Data.LastClosedSummary.VarianceApprovedByUserId);
    }

    [Fact]
    public async Task LC08_LC09_ApprovalContext_approve_close_in_ClosingAuthorization_and_dual_role_self_approval_refused()
    {
        await using var f = await LifecycleFixture.CreateAsync();

        // Dual-role Owner holds BOTH sales:open/close AND sales:approve-close
        var shiftId = Id();
        var openRes = Read<ShiftView>(await f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(shiftId, f.Drawer, f.Terminal, 10000)), f.DualRoleOwner));
        var c = new Custody(shiftId, f.Terminal, openRes.Epoch, openRes.Version);
        var initRes = Read<ShiftView>(await f.Call("count", (s, a) => s.InitiateCloseAsync(a, Req(), new InitiateCloseCommand(c, "End of shift")), f.DualRoleOwner));
        c = c with { Version = initRes.Version };
        var cntRes = Read<ShiftView>(await f.Call("count", (s, a) => s.CountAsync(a, Req(), new BlindCount(c, 9200, RequireInitiated: true)), f.DualRoleOwner));
        c = c with { Version = cntRes.Version };
        var authReqRes = Read<ShiftView>(await f.Call("close", (s, a) => s.RequestVarianceAuthorizationAsync(a, Req(), new RequestVarianceAuthorizationCommand(c, "8 PHP short")), f.DualRoleOwner));
        Assert.Equal("ClosingAuthorization", authReqRes.State);
        c = c with { Version = authReqRes.Version };

        // Dual-role Owner attempting to self-approve their OWN shift MUST fail with 403 UnauthorizedAccessException
        var selfApprovalId = Id();
        var selfCtx = new ApprovalContext { Pending = new(selfApprovalId, shiftId, cntRes.Version, "Self-approve attempt") };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReqRes.Version, cntRes.Version, selfApprovalId, "Self-approve attempt")), f.DualRoleOwner, selfCtx));

        // Independent Manager approves via 2-step ApproveCloseAsync in ClosingAuthorization WITH populated ApprovalContext (HTTP parity)
        var mgrApprovalId = Id();
        var approveReason = "Independent manager verified 8 PHP shortage";
        var approveCtx = new ApprovalContext { Pending = new(mgrApprovalId, shiftId, cntRes.Version, approveReason) };
        await f.Call("approve-close", (s, a) => s.ApproveCloseAsync(a, Req(), new ApproveClose(shiftId, cntRes.Version, mgrApprovalId, approveReason)), f.Manager, approveCtx);
        Assert.Equal(1L, await f.ScalarLong("SELECT count(*) FROM sales_approval_context WHERE branch_id=@b AND approval_id=@id AND shift_version=@v", ("id", mgrApprovalId), ("v", cntRes.Version)));

        // Shift owner finalizes close using that approval -> CLOSED and re-locked
        var closeRes = Read<ShiftView>(await f.Call("close", (s, a) => s.CloseAsync(a, Req(), new CloseDrawer(c, mgrApprovalId, approveReason)), f.DualRoleOwner));
        Assert.Equal("Closed", closeRes.State);
        var finalSnap = await f.Snapshot(f.DualRoleOwner);
        Assert.Equal(PosShiftState.Closed, finalSnap.Snapshot.CurrentState);
        Assert.Equal(OperationalSurface.Locked, finalSnap.Snapshot.OperationalSurface);
        Assert.Equal(-800L, finalSnap.Snapshot.Data.LastClosedSummary!.CashVarianceCentavos);
    }

    [Fact]
    public async Task V1_ClosingAuthorization_supports_daily_expense_handover_discrepancy_investigation_and_blocks_monthly_close()
    {
        await using var f = await LifecycleFixture.CreateAsync();
        await f.ExecSql("UPDATE erp_period SET start_date=@s, end_date=@e WHERE branch_id=@b",
            ("s", new DateOnly(f.Day.Year, f.Day.Month, 1)),
            ("e", new DateOnly(f.Day.Year, f.Day.Month, DateTime.DaysInMonth(f.Day.Year, f.Day.Month))));
        var periodId = await f.ScalarGuid("SELECT period_id FROM erp_period WHERE branch_id=@b LIMIT 1");

        // Publish discrepancy policy (threshold 0 -> any variance requires investigation) + daily expense schedule
        var discPolId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDiscrepancyPolicyAsync(a, new(discPolId, Id().ToString("N")), new(discPolId, discPolId, null, 0, 0, true, "Investigate any shortage")), f.Manager);
        var catId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseCategoryAsync(a, new(catId, Id().ToString("N")), new(catId, catId, "Ice Supply")), f.Manager);
        var dailyAllow = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseAllowanceAsync(a, new(dailyAllow, Id().ToString("N")), new(dailyAllow, dailyAllow, catId, "Daily", null, 20000, true, "Daily ice limit")), f.Manager);
        var shiftAllow = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishExpenseAllowanceAsync(a, new(shiftAllow, Id().ToString("N")), new(shiftAllow, shiftAllow, catId, "Shift", null, 20000, true, "Shift ice limit")), f.Manager);
        var schedRev = Id();
        await f.Call("approve-cash-operation", (s, a) => s.PublishDailyExpenseScheduleAsync(a, new(schedRev, Id().ToString("N")), new(schedRev, schedRev, catId, null, 5000, "Daily ice delivery", true, "Scheduled ice")), f.Manager);

        // Open shift and submit scheduled daily expense (leaving it unexecuted so it must be carried at close)
        var shiftId = Id();
        var openRes = Read<ShiftView>(await f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(shiftId, f.Drawer, f.Terminal, 10000))));
        var c = new Custody(shiftId, f.Terminal, openRes.Epoch, openRes.Version);
        var expReqId = Id();
        await f.Call("drawer-operation-complete", (s, a) => s.SubmitExpenseRequestAsync(a, new(expReqId, Id().ToString("N")), new(expReqId, expReqId, c, catId, 5000, "Daily ice delivery", "ICE-REF-001", schedRev)));

        // Pause shift -> Monthly close MUST refuse while Paused
        var pauseRes = Read<ShiftView>(await f.Call("open", (s, a) => s.PauseShiftAsync(a, Req(), new PauseShiftCommand(c, "Break"))));
        c = c with { Version = pauseRes.Version };
        await using (var db = f.Db())
        {
            var access = new BranchAccess(db);
            var tx = new PlatformTransactions(db, access);
            var erp = new PostgresErpTransactions();
            var mgrScope = new BranchScope(f.Manager, f.ManagerSession, f.Branch, "erp", "approve_finance");
            var closeId = Id();
            var pausedCloseEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tx.ExecuteAsync(mgrScope, (w, t) => erp.CloseMonthlyPeriodAsync(w, new CloseMonthlyPeriod(closeId, closeId, periodId, 0, "Month end"), t), default));
            Assert.Contains("unresolved cashier shift", pausedCloseEx.Message);
        }

        // Resume -> InitiateClose -> BlindCount (5 PHP short) -> RequestVarianceAuthorization (ClosingAuthorization)
        var resRes = Read<ShiftView>(await f.Call("open", (s, a) => s.ResumeShiftAsync(a, Req(), new ResumeShiftCommand(c))));
        c = c with { Version = resRes.Version };
        var initRes = Read<ShiftView>(await f.Call("count", (s, a) => s.InitiateCloseAsync(a, Req(), new InitiateCloseCommand(c, "End of day"))));
        c = c with { Version = initRes.Version };
        var cntRes = Read<ShiftView>(await f.Call("count", (s, a) => s.CountAsync(a, Req(), new BlindCount(c, 9500, RequireInitiated: true))));
        c = c with { Version = cntRes.Version };
        var authReq = Read<ShiftView>(await f.Call("close", (s, a) => s.RequestVarianceAuthorizationAsync(a, Req(), new RequestVarianceAuthorizationCommand(c, "Short 5 PHP"))));
        Assert.Equal("ClosingAuthorization", authReq.State);

        // Monthly close MUST still refuse while in ClosingAuthorization
        await using (var db = f.Db())
        {
            var access = new BranchAccess(db);
            var tx = new PlatformTransactions(db, access);
            var erp = new PostgresErpTransactions();
            var mgrScope = new BranchScope(f.Manager, f.ManagerSession, f.Branch, "erp", "approve_finance");
            var closeId = Id();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                tx.ExecuteAsync(mgrScope, (w, t) => erp.CloseMonthlyPeriodAsync(w, new CloseMonthlyPeriod(closeId, closeId, periodId, 0, "Month end"), t), default));
        }

        // ClosingDailyExpensesAsync MUST return the pending scheduled expense for approve-close in ClosingAuthorization
        await using (var db = f.Db())
        {
            var access = new BranchAccess(db);
            var tx = new PlatformTransactions(db, access);
            var erp = new PostgresErpTransactions();
            var sales = new SalesTransactions(tx, erp, access, erp);
            var mgrScope = new BranchScope(f.Manager, f.ManagerSession, f.Branch, "sales", "approve-close");
            var pendingDaily = await tx.ExecuteAsync(mgrScope, (w, t) => sales.ClosingDailyExpensesAsync(w, t), default);
            Assert.Contains(pendingDaily, x => x.RequestId == expReqId && x.ShiftId == shiftId);
        }

        // Independent discrepancy investigation MUST succeed in ClosingAuthorization (even though sh.version > count_version)
        var invId = Id();
        await f.Call("approve-cash-operation", (s, a) => s.RecordDiscrepancyInvestigationAsync(a, new(invId, Id().ToString("N")), new(invId, invId, shiftId, cntRes.Version, "Coin miscount", "Verified 5 PHP coin error", discPolId)), f.Manager);

        // AuthorizeAndCloseAsync MUST fail if dailyExpenseHandovers is omitted
        var failApprId = Id();
        var failCtx = new ApprovalContext { Pending = new(failApprId, shiftId, cntRes.Version, "Missing handover") };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReq.Version, cntRes.Version, failApprId, "Missing handover")), f.Manager, failCtx));

        // AuthorizeAndCloseAsync WITH dailyExpenseHandovers succeeds atomically (PB-1 resolved)
        var okApprId = Id();
        var okReason = "Verified shortage and carried daily ice expense";
        var okCtx = new ApprovalContext { Pending = new(okApprId, shiftId, cntRes.Version, okReason) };
        var closedRes = Read<ShiftView>(await f.Call("approve-close", (s, a) => s.AuthorizeAndCloseAsync(a, Req(), new AuthorizeAndCloseCommand(shiftId, authReq.Version, cntRes.Version, okApprId, okReason, new[] { expReqId })), f.Manager, okCtx));
        Assert.Equal("Closed", closedRes.State);

        // Monthly close now succeeds cleanly
        await using (var db = f.Db())
        {
            var access = new BranchAccess(db);
            var tx = new PlatformTransactions(db, access);
            var erp = new PostgresErpTransactions();
            var mgrScope = new BranchScope(f.Manager, f.ManagerSession, f.Branch, "erp", "approve_finance");
            var closeId = Id();
            await tx.ExecuteAsync(mgrScope, (w, t) => erp.CloseMonthlyPeriodAsync(w, new CloseMonthlyPeriod(closeId, closeId, periodId, 0, "Month end after shifts closed"), t), default);
        }
    }

    [Fact]
    public async Task V1_Pending_electronic_tender_obligation_handover_succeeds()
    {
        await using var f = await LifecycleFixture.CreateAsync();
        var shiftId = Id();
        var openRes = Read<ShiftView>(await f.Call("open", (s, a) => s.OpenAsync(a, Req(), new OpenDrawer(shiftId, f.Drawer, f.Terminal, 10000))));
        var c = new Custody(shiftId, f.Terminal, openRes.Epoch, openRes.Version);
        var saleId = Id();
        var orderRes = Read<SaleView>(await f.Call("confirm", (s, a) => s.ConfirmAsync(a, new(saleId, Id().ToString("N")), new ConfirmOrder(c, saleId, f.Variant, f.Revision, 1))));
        var tenderId = Id();
        await f.Call("evidence-submit", (s, a) => s.SubmitEvidenceAsync(a, new(tenderId, Id().ToString("N")), new SubmitEvidence(c, saleId, orderRes.Version, tenderId, "GCASH", "GC-REF-991", 15000)));

        var handoverId = Id();
        var handoverRes = await f.Call("close", (s, a) => s.RecordShiftObligationHandoverAsync(a, new(handoverId, Id().ToString("N")), new RecordShiftObligationHandover(handoverId, handoverId, shiftId, "PendingEvidenceReview", tenderId, "Hand off pending GCash verification to next shift")));
        Assert.Contains("PendingAssumption", handoverRes.Json);

        // Kitchen operator without a paired POS terminal queues a kitchen ticket with TerminalId = Guid.Empty -> resolved from order's shift terminal.
        var ktJobId = Id();
        var ktRes = await f.Call("kitchen-ack", (s, a) => s.RequestKitchenTicketThermalPrintAsync(a, new(ktJobId, Id().ToString("N")), new RequestKitchenTicketPrint(ktJobId, ktJobId, saleId, Guid.Empty, null, "Kitchen station ticket copy")), f.Kitchen);
        Assert.Contains(f.Terminal.ToString("D"), ktRes.Json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"documentKind\":\"KitchenTicket\"", ktRes.Json);

        // Cashier customer receipt print must match bound terminal when device custody is enforced.
        var wrongTerminal = Id();
        var badJobId = Id();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Call("confirm-cart", (s, a) => s.RequestCustomerReceiptThermalPrintAsync(a, new(badJobId, Id().ToString("N")), new RequestCustomerReceiptPrint(badJobId, badJobId, saleId, f.Terminal, "Wrong device check"), default, wrongTerminal)));
        var okJobId = Id();
        var okReceipt = await f.Call("confirm-cart", (s, a) => s.RequestCustomerReceiptThermalPrintAsync(a, new(okJobId, Id().ToString("N")), new RequestCustomerReceiptPrint(okJobId, okJobId, saleId, f.Terminal, "Customer receipt print"), default, f.Terminal));
        Assert.Contains("\"documentKind\":\"CustomerReceipt\"", okReceipt.Json);
    }
}
#endif
