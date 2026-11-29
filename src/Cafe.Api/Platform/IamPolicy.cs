using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public sealed record PermissionDto(string Feature,string Action);
public sealed record FeatureDto(string Feature,bool Enabled,bool Available);
public static class IamPolicy
{
 public static readonly PermissionDto[] Catalog = [new("platform","outbox.read"),new("iam","admin")];
 public static readonly string[] Features = ["platform","iam","sales","erp","offline","native","fiscal"];
 public static bool Available(string feature)=>feature is "platform" or "iam";
 public static async Task<bool> HasGrantAsync(CafeDbContext db,Guid actor,Guid branch,string feature,string action,CancellationToken ct)
 {
  // Direct grants exist for synthetic/internal module fixtures. HTTP sessions require a persisted named user.
  var user=await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==actor,ct);
  if(user is null) return await db.Grants.AnyAsync(g=>g.ActorId==actor && g.BranchId==branch && g.Feature==feature && g.Action==action,ct);
  if(!Catalog.Contains(new(feature,action))) return false;
  if(user.IsOwner) return true;
  if(feature=="iam") return false;
  return await (from a in db.RoleAssignments from p in db.RolePermissions
    where a.ActorId==actor && a.BranchId==branch && p.BranchId==branch && p.RoleId==a.RoleId && p.Feature==feature && p.Action==action select p).AnyAsync(ct);
 }
 public static async Task<FeatureDto[]> FeatureList(CafeDbContext db,Guid branch,CancellationToken ct)
 {
  var rows=await db.Features.AsNoTracking().Where(x=>x.BranchId==branch).ToListAsync(ct);
  return Features.Select(f=>new FeatureDto(f,Available(f)&&rows.Any(r=>r.Feature==f&&r.Enabled),Available(f))).ToArray();
 }
}
