#if CAFE_SALES_RECOVERY
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public static class RecoveryProjections
{
 public static void Map(RouteGroupBuilder s)
 {
  s.MapGet("/physical-recovery",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"physical-recovery-review",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT p.kind,p.id AS "intentId",p.shift_id AS "shiftId",s.version AS "shiftVersion",s.cashier_id AS "cashierId",
   p.amount AS "expectedCashCentavos",
   (SELECT coalesce(jsonb_agg(jsonb_build_object('reviewedBy',a."ActorId",'reviewedAt',a."OccurredAt",'evidence',a."Reason"::jsonb) ORDER BY a."OccurredAt"),'[]'::jsonb)
    FROM audit_entries a WHERE a."BranchId"=p.branch_id AND a."Entity"='sales.physical-recovery-evidence' AND a."EntityId"=p.id::text) AS reviews
   FROM (
    SELECT branch_id,shift_id,operation_id AS id,'Drawer' AS kind,amount_centavos AS amount FROM sales_drawer_operation WHERE state='Pending'
    UNION ALL SELECT branch_id,shift_id,exchange_id,'Exchange',applied_centavos FROM sales_exchange e WHERE state='Pending' AND NOT EXISTS(SELECT 1 FROM sales_mixed_intent m WHERE m.branch_id=e.branch_id AND m.shift_id=e.shift_id AND m.state='Pending')
    UNION ALL SELECT branch_id,shift_id,approval_id,'Mixed',(SELECT coalesce(sum((x->>'amountCentavos')::bigint),0) FROM jsonb_array_elements(command_json::jsonb->'lines') x WHERE x->>'cashExchangeId' IS NOT NULL) FROM sales_mixed_intent WHERE state='Pending'
   ) p JOIN sales_shift s USING(branch_id,shift_id)
   WHERE p.branch_id={branchId} AND s.state='Open' AND s.cashier_id<>{w.Scope.ActorId} ORDER BY p.id LIMIT 200) q
   """,t),ct));
 }
}
#endif
