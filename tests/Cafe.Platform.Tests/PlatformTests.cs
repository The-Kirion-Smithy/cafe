using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace Cafe.Platform.Tests;
[Collection("PostgreSQL")]
public sealed class PlatformTests
{
 [Fact]
 public async Task Persisted_scope_rollback_and_outbox_sequence()
 {
  var connection = Environment.GetEnvironmentVariable("CAFE_TEST_PG") ?? throw new InvalidOperationException("Real PostgreSQL required");
  var opts = new DbContextOptionsBuilder<CafeDbContext>().UseNpgsql(connection).Options;
  await using var db = new CafeDbContext(opts);
  await db.Database.MigrateAsync();
  var actor=Guid.NewGuid(); var branch=Guid.NewGuid(); var session=Guid.NewGuid();
  db.Branches.Add(new(branch));
  db.Members.Add(new(branch,actor,true));
  db.Sessions.Add(new(session,actor,SessionTokens.Digest(SessionTokens.Generate()),DateTimeOffset.UtcNow.AddHours(1),false));
  db.Features.Add(new(branch,"sales",true));
  db.Grants.Add(new(Guid.NewGuid(),actor,branch,"sales","execute"));
  await db.SaveChangesAsync();
  var access=new BranchAccess(db);
  Assert.Null(await access.RequireAsync(session,Guid.NewGuid(),"sales","execute",default));
  Assert.Null(await access.RequireAsync(session,branch,"sales","reverse",default));
  var scope=Assert.IsType<BranchScope>(await access.RequireAsync(session,branch,"sales","execute",default));
  var tx=new PlatformTransactions(db,access);
  await Assert.ThrowsAsync<InvalidOperationException>(()=>tx.ExecuteAsync<int>(scope,async(w,ct)=>{
   w.AppendAudit("sale","1","test","rollback");
   await w.AppendEventAsync("sale","{}",ct);
   await w.Db.SaveChangesAsync(ct);
   throw new InvalidOperationException();
  },default));
  Assert.False(await db.Audits.AnyAsync(a=>a.BranchId==branch));
  Assert.False(await db.Outbox.AnyAsync(a=>a.BranchId==branch));
  await tx.ExecuteAsync(scope,async(w,ct)=>{
   w.AppendAudit("sale","2","test","commit");
   await w.AppendEventAsync("sale","{}",ct);
   await w.AppendEventAsync("sale","{}",ct);
   return 1;
  },default);
  Assert.Equal(new long[]{1,2},await db.Outbox.Where(a=>a.BranchId==branch).OrderBy(a=>a.Sequence).Select(a=>a.Sequence).ToArrayAsync());
  Assert.Equal(1,await db.Audits.CountAsync(a=>a.BranchId==branch));
  var identity=new MutationIdentity("confirm","key",Guid.NewGuid(),"sale:2",SessionTokens.Digest("canonical validated payload"));
  var first=await tx.ExecuteMutationAsync(scope,identity,(w,ct)=>Task.FromResult("{\"ok\":true}"),default);
  Assert.False(first.Replayed);
  var replay=await tx.ExecuteMutationAsync(scope,identity,(w,ct)=>throw new InvalidOperationException("must not execute"),default);
  Assert.True(replay.Replayed);
  await Assert.ThrowsAsync<MutationConflictException>(()=>tx.ExecuteMutationAsync(scope,identity with {Key="other-key"},(w,ct)=>throw new InvalidOperationException(),default));
  Assert.Equal(first.Json,replay.Json);
  await Assert.ThrowsAsync<MutationConflictException>(()=>tx.ExecuteMutationAsync(scope,identity with {Digest=SessionTokens.Digest("altered")},(w,ct)=>throw new InvalidOperationException(),default));
  Assert.Equal(1,await db.Receipts.CountAsync(r=>r.BranchId==branch));
  await db.Sessions.Where(s=>s.Id==session).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Revoked,true));
  Assert.Null(await access.RequireAsync(session,branch,"sales","execute",default));
  await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>tx.ExecuteAsync(scope,(w,ct)=>Task.FromResult(1),default));
 }
}
