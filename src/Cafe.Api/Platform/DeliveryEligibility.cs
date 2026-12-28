using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
// Named operator eligibility checked inside the same branch transaction as assignment.
public sealed class DeliveryEligibility
{
 internal Guid? AssigneeId {get;set;}
 internal static async Task<bool> EligibleAsync(CafeDbContext db,Guid branch,Guid actor,CancellationToken ct)
 {
  if(actor==Guid.Empty||!await db.Users.AnyAsync(u=>u.Id==actor,ct)||!await db.Members.AnyAsync(m=>m.BranchId==branch&&m.ActorId==actor&&m.Enabled,ct)
   ||!await db.Features.AnyAsync(f=>f.BranchId==branch&&f.Feature=="sales"&&f.Enabled,ct))return false;
  foreach(var action in new[]{"delivery.read","delivery-dispatch","delivery-deliver","delivery-fail"})
   if(!await IamPolicy.HasGrantAsync(db,actor,branch,"sales",action,ct))return false;
  return true;
 }
 internal async Task RecheckAsync(CafeDbContext db,BranchScope scope,CancellationToken ct)
 {
  if(AssigneeId is Guid actor&&!await EligibleAsync(db,scope.BranchId,actor,ct))throw new UnauthorizedAccessException();
 }
}
