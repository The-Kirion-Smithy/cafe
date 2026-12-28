using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public sealed record PermissionDto(string Feature,string Action);
public sealed record FeatureDto(string Feature,bool Enabled,bool Available);
public static class IamPolicy
{
 public static readonly PermissionDto[] Catalog = [
#if !CAFE_OPERATIONAL_STAGING
 new("platform","outbox.read"),
#endif
 new("platform","device.pair"),new("iam","admin"),
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
 new("people","employee.read"),new("people","employee.manage"),new("people","attendance.self"),new("people","attendance.manage"),new("people","attendance.approve"),new("people","incident.read"),new("people","incident.write"),
 new("documents","read"),new("documents","issue"),new("documents","void"),new("documents","reprint"),
#endif
#if CAFE_SALES_RECOVERY_V2
 new("sales","delivery-custody-review"),new("sales","delivery-custody-approve"),new("sales","delivery-custody-resolve"),new("sales","drawer-recovery-review"),new("sales","drawer-recovery-approve"),new("sales","drawer-recovery-resolve"),
#endif
#if CAFE_SALES_RECOVERY
 new("sales","delivery-recover"),new("sales","physical-recovery-review"),
#endif
#if CAFE_SALES_FINANCE
 new("sales","mixed-reversal-intent"),new("sales","mixed-reversal-complete"),
#endif
#if CAFE_SALES_FULFILLMENT
 new("sales","delivery-rates.read"),new("sales","delivery-rate-publish"),new("sales","delivery-rate-disable"),new("sales","confirm-delivery"),new("sales","delivery-assign"),new("sales","delivery-dispatch"),new("sales","delivery-deliver"),new("sales","delivery-fail"),new("sales","delivery.read"),
 new("sales","booking-resources.read"),new("sales","booking.read"),new("sales","booking-resource-save"),new("sales","booking-reserve"),new("sales","booking-revise"),new("sales","booking-cancel"),
#endif
#if ((CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING) && CAFE_SALES_MODULE && CAFE_SALES_CART
 new("sales","confirm-cart"),new("sales","electronic-confirm"),new("sales","evidence-submit"),new("sales","evidence-resolve"),new("sales","approve-cash-operation"),new("sales","drawer-operation-intent"),new("sales","drawer-operation-complete"),new("sales","drawer-operation-cancel"),
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
 new("sales","recipe.manage"),
#endif
#endif
#if ((CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING) && CAFE_SALES_MODULE
 new("sales","menu.read"),new("sales","shift.read"),new("sales","orders.read"),new("sales","kitchen.read"),new("sales","report.read"),new("sales","register.manage"),new("sales","open"),new("sales","confirm"),new("sales","cash-intent"),new("sales","cash-complete"),
 new("sales","kitchen-ack"),new("sales","prepare"),new("sales","ready"),new("sales","fulfill"),
 new("sales","blind-view"),new("sales","count"),new("sales","close-review"),new("sales","approve-close"),new("sales","close"),
 new("sales","approve_void"),new("sales","void-intent"),new("sales","void-complete"),new("sales","void-unpaid"),
 new("sales","approve-exchange-cancel"),new("sales","exchange-cancel"),
#endif
#if CAFE_ERP_FINANCE
 new("erp","approve_finance"),
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
 new("erp","ar_originate"),
#endif
#endif
#if ((CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING) && CAFE_ERP_WORKSPACE
 new("sales","menu_read"),new("erp","stock_read"),new("erp","stock_manage"),new("erp","stock_setup"),new("erp","catalog_read"),new("erp","catalog_write"),new("erp","party_read"),new("erp","party_write"),new("erp","procurement_read"),new("erp","finance_read"),new("erp","journal_read"),
#endif
#if ((CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING) && CAFE_ERP_MODULE
 new("erp","execute"),
new("erp","approve_purchase"),new("erp","purchase_request"),new("erp","purchase_order"),new("erp","purchase_receive"),new("erp","ap_invoice"),new("erp","settle_document"),
#endif
 ];
 public static readonly string[] Features = ["platform","iam","sales","erp","people","documents","offline","native","fiscal"];
 public static bool Available(string feature)=>feature is "platform" or "iam" || Catalog.Any(p=>p.Feature==feature);
 public static async Task<bool> HasGrantAsync(CafeDbContext db,Guid actor,Guid branch,string feature,string action,CancellationToken ct)
 {
  // Direct grants exist for synthetic/internal module fixtures. HTTP sessions require a persisted named user.
  var user=await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==actor,ct);
  if(feature=="sales" && action is ("drawer-recovery-approve" or "drawer-recovery-resolve"))
  {
   if(user is null || !Catalog.Contains(new(feature,action)) || !await HistoricalAuthorityFence.InstalledAsync(db,ct))return false;
   return await (from a in db.RoleAssignments from p in db.RolePermissions
    where a.ActorId==actor && a.BranchId==branch && p.BranchId==branch && p.RoleId==a.RoleId && p.Feature==feature && p.Action==action select p).AnyAsync(ct);
  }
#if CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS
  if(user is null)return false;
#else
  if(user is null) return await db.Grants.AnyAsync(g=>g.ActorId==actor && g.BranchId==branch && g.Feature==feature && g.Action==action,ct);
#endif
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
