#if CAFE_SALES_FINANCE
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public static class FinanceCustodyProjections
{
 public static void Map(RouteGroupBuilder s)
 {
  s.MapGet("/mixed-reversal-approvals",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"mixed-reversal-intent",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT c.approval_id AS "approvalId",c.sale_id AS "saleId",c.command_json::jsonb AS command,a.expires_at AS "expiresAt"
    FROM sales_mixed_approval_context c JOIN erp_finance_approval a USING(branch_id,approval_id)
    JOIN sales_order o USING(branch_id,sale_id) JOIN sales_shift s USING(branch_id,shift_id)
    JOIN sessions ms ON ms."Id"=a.approved_session_id
    WHERE c.branch_id={branchId} AND c.requester_id={w.Scope.ActorId} AND s.cashier_id={w.Scope.ActorId}
    AND s.terminal_id={terminal.Value} AND s.state='Open' AND o.state='Confirmed'
    AND o.version=(c.command_json::jsonb->>'expectedSaleVersion')::bigint AND a.consumed_at IS NULL AND a.expires_at>now()
    AND NOT ms."Revoked" AND ms."ExpiresAt">now()
    AND NOT EXISTS(SELECT 1 FROM sales_mixed_intent i WHERE i.branch_id=c.branch_id AND i.approval_id=c.approval_id)
    ORDER BY a.expires_at LIMIT 100) q
    """,t);
  },ct));
  s.MapGet("/mixed-reversal-pending",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"mixed-reversal-complete",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT i.approval_id AS "approvalId",i.sale_id AS "saleId",i.command_json::jsonb AS command,s.version AS "shiftVersion",i.state
    FROM sales_mixed_intent i JOIN sales_shift s USING(branch_id,shift_id)
    WHERE i.branch_id={branchId} AND i.actor_id={w.Scope.ActorId} AND i.terminal_id={terminal.Value} AND i.state='Pending') q
    """,t);
  },ct));
 }
 public static void MapManager(RouteGroupBuilder e)
 {
  e.MapGet("/mixed-reversal-candidates",async(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>{
   if(!Guid.TryParse(h.User.FindFirst("session_id")?.Value,out var session))return Results.Unauthorized();
   var scope=await a.RequireAsync(session,branchId,"erp","approve_finance",ct);if(scope is null)return Results.Forbid();
   return await tx.ExecuteAsync(scope,(w,t)=>OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT o.sale_id AS "saleId",o.version AS "saleVersion",s.cashier_id AS "requesterId",s.business_date AS "businessDate",
    (SELECT jsonb_agg(jsonb_build_object('tenderId',p.tender_id,'originalJournalId',j.journal_id,'kind',p.kind,'amountCentavos',p.applied_centavos) ORDER BY p.tender_id)
    FROM sales_tender p JOIN erp_journal j ON j.branch_id=p.branch_id AND j.source_event_id=p.tender_id AND j.subject_id=p.sale_id AND j.posting_type IN ('tender_cash','tender_clearing')
    WHERE p.branch_id=o.branch_id AND p.sale_id=o.sale_id AND p.state='Confirmed') AS tenders
    FROM sales_order o JOIN sales_shift s USING(branch_id,shift_id) JOIN erp_reservation_order ro ON ro.branch_id=o.branch_id AND ro.order_id=o.sale_id
    WHERE o.branch_id={branchId} AND o.state='Confirmed' AND s.state='Open' AND s.cashier_id<>{scope.ActorId} AND ro.state='reserved'
    AND EXISTS(SELECT 1 FROM sales_tender p WHERE p.branch_id=o.branch_id AND p.sale_id=o.sale_id AND p.state='Confirmed')
    AND NOT EXISTS(SELECT 1 FROM sales_tender p WHERE p.branch_id=o.branch_id AND p.sale_id=o.sale_id AND p.state='Pending')
    AND NOT EXISTS(SELECT 1 FROM sales_mixed_intent i WHERE i.branch_id=o.branch_id AND i.sale_id=o.sale_id AND i.state='Pending')
    ORDER BY o.sale_id LIMIT 100) q
    """,t),ct);
  });
 }
}
#endif
