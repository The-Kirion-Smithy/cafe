#if ERP_PLATFORM
using Cafe.Api.Modules.Erp;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    // These are refusal tests on the ordinary 02500 fixture, never a substitute
    // for actual named E-R01–08 on the separate guarded disposable database.
    [Fact]
    public async Task Historical_adapters_require_exact_scope_and_caller_transaction()
    {
        await using var f = await Fixture.Create();
        await using var db = f.Db();
        foreach (var (action,invoke) in HistoricalBoundaryCalls(f))
        {
            var wrong = new PlatformWork(db,new(f.Actor,f.Session,f.Branch,"erp",action));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>invoke(wrong));
            var wrongAction = new PlatformWork(db,new(f.Actor,f.Session,f.Branch,"sales","execute"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>invoke(wrongAction));
            var work = new PlatformWork(db,new(f.Actor,f.Session,f.Branch,"sales",action));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(()=>invoke(work));
            Assert.Equal("ERP requires caller transaction",error.Message);
        }
        Assert.Null(db.Database.CurrentTransaction);
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
    }

    [Fact]
    public async Task Historical_adapters_on_02500_never_fall_back_to_live_mapping_or_ordinary_post()
    {
        await using var f = await Fixture.Create();
        Assert.False(await f.Scalar<bool>("SELECT to_regclass('public.platform_historical_fence') IS NOT NULL"));
        foreach (var (action,invoke) in HistoricalBoundaryCalls(f))
        {
            await using var db = f.Db();
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            // Direct internal call only to prove missing guarded functions fail closed.
            // It does not authenticate or simulate a successful recovery.
            var work = new PlatformWork(db,new(f.Actor,f.Session,f.Branch,"sales",action));
            var error = await Assert.ThrowsAsync<PostgresException>(()=>invoke(work));
            Assert.Equal(PostgresErrorCodes.UndefinedFunction,error.SqlState);
            await transaction.RollbackAsync();
        }
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_journal_line WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM sales_cash_movement WHERE branch_id=@b"));
        Assert.Equal(0L,await f.Scalar<long>("SELECT count(*) FROM erp_operation_receipt WHERE branch_id=@b"));
        Assert.Equal(1L,await f.Scalar<long>("SELECT version FROM sales_shift WHERE branch_id=@b"));
    }

    private static (string Action,Func<PlatformWork,Task> Invoke)[] HistoricalBoundaryCalls(Fixture f)
    {
        IErpHistoricalDrawerFinance adapter=f.Service;
        var op=Id();var review=Id();var resolution=Id();var approval=Id();
        var digest=new string('A',64);
        var command=HistoricalDrawerCanonical.Digest(HistoricalDrawerCanonical.Command(
            new(f.Branch,resolution,op,review,approval,f.Actor,digest)));
        var capture=new HistoricalCaptureRequest(op,approval,1,digest,digest,"{}","{}");
        var preview=new HistoricalPreviewRequest(op,review,resolution,f.Actor,2);
        var validation=new HistoricalDrawerValidation(op,review,resolution,approval,2,digest,command);
        return new (string,Func<PlatformWork,Task>)[]
        {
            ("drawer-operation-intent",w=>adapter.CaptureMappingAsync(w,capture,default)),
            ("drawer-recovery-resolve",w=>adapter.PreviewAsync(w,preview,default)),
            ("drawer-recovery-resolve",w=>adapter.ValidateAsync(w,validation,default)),
            ("drawer-recovery-resolve",w=>adapter.PostAsync(w,new(validation,op,3),default))
        };
    }
}
#endif
