#if CAFE_SALES_FULFILLMENT
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public static class FulfillmentProjections
{
 public static void Map(RouteGroupBuilder s)
 {
  s.MapGet("/delivery-rates",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"delivery-rates.read",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT revision_id AS "revisionId",description,fee_centavos AS "feeCentavos",enabled FROM sales_delivery_rate WHERE branch_id={branchId} ORDER BY description,revision_id LIMIT 200) q
   """,t),ct));
  s.MapGet("/delivery-assignees",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"delivery-assign",async(w,t)=>{
   var users=await (from m in w.Db.Members from u in w.Db.Users where m.BranchId==branchId&&m.Enabled&&m.ActorId==u.Id select new{actorId=u.Id,username=u.Username,displayName=u.DisplayName}).OrderBy(u=>u.displayName).ToListAsync(t);
   var eligible=new List<object>();
   foreach(var u in users)if(await DeliveryEligibility.EligibleAsync(w.Db,branchId,u.actorId,t))eligible.Add(u);
   return Results.Json(eligible);
  },ct));
  s.MapGet("/delivery-status",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"orders.read",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT d.sale_id AS "saleId",o.version AS "saleVersion",d.version,d.state,o.state AS "saleState",d.fee_centavos AS "feeCentavos"
     FROM sales_delivery d JOIN sales_order o USING(branch_id,sale_id) JOIN sales_shift s USING(branch_id,shift_id)
     WHERE d.branch_id={branchId} AND s.cashier_id={w.Scope.ActorId} AND s.terminal_id={terminal.Value} AND s.state<>'Closed' ORDER BY d.sale_id LIMIT 200) q
    """,t);
  },ct));
  s.MapGet("/deliveries",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"delivery.read",async(w,t)=>{
   var dispatch=await a.RequireAsync(w.Scope.SessionId,branchId,"sales","delivery-assign",t) is not null;
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT d.sale_id AS "saleId",o.version AS "saleVersion",d.version,d.state,o.state AS "saleState",d.assignee_id AS "assigneeId",d.fee_centavos AS "feeCentavos",d.recipient,d.contact,d.address,d.reason
    FROM sales_delivery d JOIN sales_order o USING(branch_id,sale_id)
    WHERE d.branch_id={branchId} AND ({dispatch} OR d.assignee_id={w.Scope.ActorId}) ORDER BY d.sale_id LIMIT 200) q
    """,t);
  },ct));
  s.MapGet("/booking-resources",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"booking-resources.read",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT resource_id AS "resourceId",name,kind,capacity,enabled,version FROM sales_booking_resource WHERE branch_id={branchId} ORDER BY name LIMIT 200) q
   """,t),ct));
  s.MapGet("/bookings",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"booking.read",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT booking_id AS "bookingId",resource_id AS "resourceId",kind,customer_name AS "customerName",contact,starts_at AS "startsAt",ends_at AS "endsAt",headcount,location,notes,state,version FROM sales_booking WHERE branch_id={branchId} ORDER BY starts_at DESC LIMIT 200) q
   """,t),ct));
 }
}
#endif
