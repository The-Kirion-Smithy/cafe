#if ((CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING) && CAFE_SALES_MODULE && CAFE_SALES_CART
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;
namespace Cafe.Api.Platform;
public static class CartProjections
{
 private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 public sealed record RecipeBinding(Guid SourceId,string Key,Guid ExpectedRevisionId,Guid RevisionId,Guid? RecipeVersionId);
 public static void MapFirstSlice(RouteGroupBuilder s)
 {
  s.MapGet("/evidence-queue",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"evidence-resolve",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT o.sale_id AS "saleId",o.version AS "saleVersion",t.tender_id AS "tenderId",t.channel,t.evidence_reference AS "evidenceReference",t.applied_centavos AS "amountCentavos"
   FROM sales_tender t JOIN sales_order o USING(branch_id,sale_id) JOIN sales_shift s USING(branch_id,shift_id)
   WHERE t.branch_id={branchId} AND t.kind='ManualClearing' AND t.state='Pending' AND s.state='Open' AND s.cashier_id<>{w.Scope.ActorId}
   ORDER BY t.tender_id LIMIT 200) q
   """,t),ct));

  s.MapGet("/tenders",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"orders.read",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT o.sale_id AS "saleId",o.version AS "saleVersion",t.tender_id AS "tenderId",t.kind,t.state,t.channel,t.applied_centavos AS "amountCentavos",t.received_centavos AS "receivedCentavos",t.evidence_reference AS "evidenceReference",t.confirmer_id AS "confirmerId"
    FROM sales_tender t JOIN sales_order o USING(branch_id,sale_id) JOIN sales_shift s USING(branch_id,shift_id)
    WHERE t.branch_id={branchId} AND s.state='Open' AND s.cashier_id={w.Scope.ActorId} AND s.terminal_id={terminal.Value} ORDER BY t.tender_id LIMIT 200) q
    """,t);
  },ct));

 }
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
 public static void Map(RouteGroupBuilder s)
 {
  MapFirstSlice(s);
  s.MapGet("/approvals",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"shift.read",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   var raw=await w.Db.Database.SqlQuery<string>($"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT a.approval_id AS "approvalId",a.shift_id AS "shiftId",a.sale_id AS "saleId",a.action,c.shift_version AS "shiftVersion",c.shift_version AS "saleVersion",c.reason,c.operation_id AS "operationId",c.kind,c.amount_centavos AS "amountCentavos",a.expires_at AS "expiresAt",a.approved_session_id AS "managerSessionId"
    FROM sales_approval a JOIN sales_approval_context c USING(branch_id,approval_id) JOIN sales_shift s USING(branch_id,shift_id) LEFT JOIN sales_order o ON o.branch_id=a.branch_id AND o.sale_id=a.sale_id
    WHERE a.branch_id={branchId} AND a.requested_by={w.Scope.ActorId} AND s.cashier_id={w.Scope.ActorId} AND s.terminal_id={terminal.Value}
    AND a.consumed_at IS NULL AND a.expires_at>now()
    AND ((a.action='close' AND s.state IN ('Counted','ClosingAuthorization') AND EXISTS(SELECT 1 FROM sales_count sc WHERE sc.branch_id=s.branch_id AND sc.shift_id=s.shift_id AND sc.count_version=c.shift_version)) OR (a.action='cash-operation' AND s.state='Open' AND s.version=c.shift_version) OR (a.action='void' AND s.state='Open' AND o.state='Confirmed' AND o.version=c.shift_version))
    ORDER BY a.expires_at DESC LIMIT 100) q
    """).SingleAsync(t);
   var result=new List<Dictionary<string,JsonElement>>();
   foreach(var row in JsonSerializer.Deserialize<List<Dictionary<string,JsonElement>>>(raw)??[])
   {
    var action=row["action"].GetString() switch {"close"=>"approve-close","void"=>"approve_void",_=>"approve-cash-operation"};
    if(await a.RequireAsync(row["managerSessionId"].GetGuid(),branchId,"sales",action,t) is null)continue;
    row.Remove("managerSessionId");result.Add(row);
   }
   return Results.Json(result);
  },ct));

  s.MapGet("/exchange-cancel-candidates",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"approve-exchange-cancel",(w,t)=>OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT e.exchange_id AS "exchangeId",e.sale_id AS "saleId",e.shift_id AS "shiftId",
      s.version AS "shiftVersion",s.custody_epoch AS "custodyEpoch",s.cashier_id AS "cashierId",
      u."DisplayName" AS "cashierName",e.kind,e.received_centavos AS "receivedCentavos",
      e.change_centavos AS "changeCentavos",e.applied_centavos AS "appliedCentavos",
      e.created_at AS "createdAt",o.version AS "saleVersion"
    FROM sales_exchange e JOIN sales_shift s USING(branch_id,shift_id)
    JOIN sales_order o ON o.branch_id=e.branch_id AND o.sale_id=e.sale_id
    JOIN named_users u ON u."Id"=s.cashier_id
    WHERE e.branch_id={branchId} AND e.state='Pending' AND s.state='Open'
      AND e.custody_epoch=s.custody_epoch AND s.cashier_id<>{w.Scope.ActorId}
    ORDER BY e.created_at,e.exchange_id LIMIT 100) q
    """,t),ct));

  s.MapGet("/exchange-cancel-approvals",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"exchange-cancel",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   var raw=await w.Db.Database.SqlQuery<string>($"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT a.approval_id AS "approvalId",v.shift_id AS "shiftId",v.sale_id AS "saleId",
      v.exchange_id AS "exchangeId",v.shift_version AS "shiftVersion",v.custody_epoch AS "custodyEpoch",
      v.certification,v.evidence_reference AS "evidenceReference",v.reason,
      a.expires_at AS "expiresAt",a.approved_session_id AS "managerSessionId"
    FROM sales_approval a JOIN sales_exchange_cancel_evidence v USING(branch_id,approval_id)
    JOIN sales_shift s ON s.branch_id=v.branch_id AND s.shift_id=v.shift_id
    JOIN sales_exchange e ON e.branch_id=v.branch_id AND e.exchange_id=v.exchange_id
    WHERE a.branch_id={branchId} AND a.action='exchange-cancel' AND a.requested_by={w.Scope.ActorId}
      AND s.cashier_id={w.Scope.ActorId} AND s.terminal_id={terminal.Value} AND s.state='Open'
      AND s.version=v.shift_version AND s.custody_epoch=v.custody_epoch AND e.state='Pending'
      AND a.consumed_at IS NULL AND a.expires_at>now()
    ORDER BY a.expires_at DESC,a.approval_id LIMIT 100) q
    """).SingleAsync(t);
   var result=new List<Dictionary<string,JsonElement>>();
   foreach(var row in JsonSerializer.Deserialize<List<Dictionary<string,JsonElement>>>(raw)??[])
   {
    if(await a.RequireAsync(row["managerSessionId"].GetGuid(),branchId,"sales","approve-exchange-cancel",t) is null)continue;
    row.Remove("managerSessionId");result.Add(row);
   }
   return Results.Json(result);
  },ct));

  s.MapGet("/void-candidates",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"approve_void",(w,t)=>OperatorProjections.Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
   (SELECT o.sale_id AS "saleId",o.version AS "saleVersion",o.shift_id AS "shiftId",s.cashier_id AS "cashierId",u."DisplayName" AS "cashierName",
   o.bill_snapshot->>'description' AS description,(o.bill_snapshot->>'quantity')::int AS quantity,(o.bill_snapshot->>'total')::bigint AS "totalCentavos",
   coalesce((SELECT sum(t.applied_centavos) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed'),0) AS "paidCentavos",
   coalesce((SELECT count(*)::int FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed' AND t.kind='Cash'),0) AS "cashTenderCount",
   o.confirmed_at AS "confirmedAt"
   FROM sales_order o JOIN sales_shift s USING(branch_id,shift_id) JOIN named_users u ON u."Id"=s.cashier_id
   WHERE o.branch_id={branchId} AND s.state='Open' AND o.state='Confirmed' AND s.cashier_id<>{w.Scope.ActorId}
   AND NOT EXISTS(SELECT 1 FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Pending')
   AND NOT EXISTS(SELECT 1 FROM sales_exchange e WHERE e.branch_id=o.branch_id AND e.sale_id=o.sale_id AND e.state='Pending')
   AND (SELECT coalesce(sum(t.applied_centavos),0) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed')=0
   AND NOT EXISTS(SELECT 1 FROM sales_approval a JOIN sales_approval_context c USING(branch_id,approval_id) JOIN sessions ses ON ses."Id"=a.approved_session_id WHERE a.branch_id=o.branch_id AND a.sale_id=o.sale_id AND a.action='void' AND a.consumed_at IS NULL AND a.expires_at>now() AND c.shift_version=o.version AND NOT ses."Revoked" AND ses."ExpiresAt">now())
   ORDER BY o.confirmed_at DESC,o.sale_id LIMIT 100) q
   """,t),ct));

  s.MapGet("/drawer-operations",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"shift.read",async(w,t)=>{
   var terminal=await OperatorProjections.Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT d.operation_id AS "operationId",d.shift_id AS "shiftId",s.version AS "shiftVersion",d.kind,d.amount_centavos AS "amountCentavos",d.reason,d.state,d.finance_required AS "financeRequired", (SELECT j.journal_id FROM erp_journal j WHERE j.branch_id=d.branch_id AND j.source_event_id=d.operation_id AND j.subject_id=d.operation_id AND j.posting_type IN ('drawer_cash_in','drawer_cash_out','drawer_drop','cash_expense')) AS "journalId"
    FROM sales_drawer_operation d JOIN sales_shift s USING(branch_id,shift_id)
    WHERE d.branch_id={branchId} AND s.state='Open' AND d.actor_id={w.Scope.ActorId} AND d.terminal_id={terminal.Value} ORDER BY d.created_at DESC LIMIT 100) q
    """,t);
  },ct));

  s.MapGet("/drawer-review",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"approve-cash-operation",(w,t)=>OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT s.shift_id AS "shiftId",s.version AS "shiftVersion",s.cashier_id AS "cashierId",u."DisplayName" AS "cashierName",
    (SELECT jsonb_build_object('operationId',d.operation_id,'kind',d.kind,'amountCentavos',d.amount_centavos,'reason',d.reason) FROM sales_drawer_operation d WHERE d.branch_id=s.branch_id AND d.shift_id=s.shift_id AND d.state='Pending') AS "pendingOperation"
    FROM sales_shift s JOIN named_users u ON u."Id"=s.cashier_id WHERE s.branch_id={branchId} AND s.state='Open' AND s.cashier_id<>{w.Scope.ActorId} ORDER BY s.opened_at LIMIT 100) q
    """,t),ct));

#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
  s.MapGet("/recipe-bindings",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>OperatorProjections.Read(branchId,h,a,tx,"recipe.manage",(w,t)=>OperatorProjections.Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT variant_id AS "variantId",revision_id AS "revisionId",description,location_id AS "locationId",recipe_version_id AS "recipeVersionId",enabled FROM sales_catalog WHERE branch_id={branchId} ORDER BY description LIMIT 200) q
    """,t),ct,true));

  s.MapPut("/recipe-bindings/{variantId:guid}",async(Guid branchId,Guid variantId,RecipeBinding c,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>{
   if(!Guid.TryParse(h.User.FindFirst("session_id")?.Value,out var session))return Results.Unauthorized();
   var scope=await a.RequireAsync(session,branchId,"sales","recipe.manage",ct);if(scope is null)return Results.Forbid();
   if(variantId==Guid.Empty||c.RevisionId!=c.SourceId||c.RevisionId==Guid.Empty||c.ExpectedRevisionId==c.RevisionId||c.ExpectedRevisionId==Guid.Empty)return Results.BadRequest();
   try {
    var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(c,Json)));
    var result=await tx.ExecuteMutationAsync(scope,new("recipe-binding",c.Key,c.SourceId,variantId.ToString("D"),digest),async(w,t)=>{
     if(!await w.Db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.IsOwner,t))throw new UnauthorizedAccessException();
     if(c.RecipeVersionId is Guid recipe)
     {
      var valid=await w.Db.Database.SqlQuery<bool>($"""
       SELECT EXISTS(SELECT 1 FROM sales_catalog c JOIN erp_recipe_version r ON r.branch_id=c.branch_id AND r.version_id={recipe}
       JOIN erp_location l ON l.branch_id=c.branch_id AND l.location_id=c.location_id AND l.active
       WHERE c.branch_id={branchId} AND c.variant_id={variantId} AND NOT EXISTS(SELECT 1 FROM jsonb_array_elements(r.lines_json::jsonb) x
       WHERE NOT EXISTS(SELECT 1 FROM erp_item i JOIN erp_stock_balance b ON b.branch_id=i.branch_id AND b.item_id=i.item_id AND b.location_id=c.location_id WHERE i.branch_id=c.branch_id AND i.item_id=(x->>'itemId')::uuid AND i.active))) AS "Value"
       """).SingleAsync(t);
      if(!valid)throw new InvalidOperationException();
     }
     var n=await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE sales_catalog SET recipe_version_id={c.RecipeVersionId},revision_id={c.RevisionId} WHERE branch_id={branchId} AND variant_id={variantId} AND revision_id={c.ExpectedRevisionId}",t);
     if(n!=1)throw new InvalidOperationException();
     await w.AppendEventAsync("sales.recipe-binding",JsonSerializer.Serialize(new{variantId},Json),t);
     return JsonSerializer.Serialize(new{variantId,c.RevisionId,c.RecipeVersionId},Json);
    },ct);
    return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
   }catch(UnauthorizedAccessException){return Results.Forbid();}
   catch(ArgumentException){return Results.BadRequest();}
   catch(MutationConflictException){return Results.Conflict(new{code="mutation_conflict"});}
   catch(InvalidOperationException){return Results.Conflict(new{code="recipe_binding_conflict"});}
   catch(Npgsql.PostgresException e) when(e.SqlState is "23505" or "23503" or "P0001" or "40001" or "40P01"){return Results.Conflict(new{code="recipe_binding_conflict"});}
  });
#endif
 }
#endif
}
#endif
