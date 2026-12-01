using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;

// Acquire before branch/authority row locks. The 02500-compatible runtime
// does not enable historical recovery; no historical mutation may use the
// compatibility path. The 02600 function increments a real row version.
internal static class HistoricalAuthorityFence
{
 internal static bool Dedicated(BranchScope scope) =>
  scope.Feature=="sales" && scope.Action is ("drawer-recovery-approve" or "drawer-recovery-resolve");

 internal static Task<bool> InstalledAsync(CafeDbContext db,CancellationToken ct)
  => db.Database.SqlQuery<bool>($"SELECT (to_regclass('public.platform_historical_fence') IS NOT NULL) AS \"Value\"").SingleAsync(ct);

 internal static async Task<bool> AcquireAsync(CafeDbContext db,CancellationToken ct)
 {
  if(db.Database.CurrentTransaction is null)throw new InvalidOperationException("Authority fence requires transaction");
  var installed=await InstalledAsync(db,ct);
  if(!installed)return false;
  // Do not swallow missing-function, permission or serialization errors.
  await db.Database.ExecuteSqlRawAsync("SELECT public.historical_fence_begin()",ct);
  return true;
 }

 internal static async Task RequireNamedAsync(CafeDbContext db,BranchScope scope,CancellationToken ct)
 {
  var permitted=await db.Database.SqlQuery<bool>($"SELECT public.historical_check_scope({scope.BranchId},{scope.ActorId},{scope.SessionId},{scope.Action}) AS \"Value\"").SingleAsync(ct);
  if(!permitted)throw new UnauthorizedAccessException("Explicit named historical recovery role required");
 }
}
