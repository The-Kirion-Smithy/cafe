#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS) && CAFE_SALES_MODULE
using Cafe.Api.Modules.Sales;
using Cafe.Api.Modules.Sales.Domain;
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Security.Cryptography;
namespace Cafe.Api.Platform;
public static class OperatorProjections
{
 private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 public sealed record RegisterCommand(Guid SourceId,string Key,Guid TerminalId,bool Enabled,string? Label=null);
 internal static async Task<IResult> Read(Guid branch,HttpContext http,IBranchAccess access,IPlatformTransactions tx,string action,Func<PlatformWork,CancellationToken,Task<IResult>> read,CancellationToken ct,bool ownerOnly=false)
 {
  if(!Guid.TryParse(http.User.FindFirst("session_id")?.Value,out var session))return Results.Unauthorized();
  var scope=await access.RequireAsync(session,branch,"sales",action,ct);
  if(scope is null)return Results.Forbid();
  try{return await tx.ExecuteAsync(scope,async(w,t)=>{
   if(ownerOnly&&!await w.Db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.IsOwner,t))return Results.Forbid();
   return await read(w,t);
  },ct);}
  catch(UnauthorizedAccessException){return Results.Forbid();}
  catch(Npgsql.PostgresException e) when(e.SqlState is "40001" or "40P01"){return Results.Conflict(new{code="refresh_required"});}
 }
 internal static async Task<IResult> Query(PlatformWork w,FormattableString sql,CancellationToken ct)
 {
  var json=await w.Db.Database.SqlQuery<string>(sql).SingleAsync(ct);
  return Results.Json(JsonSerializer.Deserialize<JsonElement>(json));
 }
 internal static Task<Guid?> Terminal(HttpContext h,PlatformWork w,IConfiguration config,CancellationToken ct)
  => DeviceCustody.ResolveAsync(h,w.Db,config,w.Scope,ct);
 public static void MapFirstSlice(RouteGroupBuilder s)
 {
  s.MapGet("/menu",(Guid branchId,Guid? drawerId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>Read(branchId,h,a,tx,"menu.read",async(w,t)=>{
   Guid? resolvedDrawer=drawerId;
   if(resolvedDrawer is null)
   {
    var terminal=await Terminal(h,w,cfg,t);
    if(terminal is Guid term)
    {
     var activeDrawers=await w.Db.Database.SqlQuery<Guid>($"""
      SELECT drawer_id AS "Value" FROM sales_shift
      WHERE branch_id={branchId} AND cashier_id={w.Scope.ActorId} AND terminal_id={term} AND state<>'Closed' LIMIT 1
      """).ToListAsync(t);
     if(activeDrawers.Count==1)resolvedDrawer=activeDrawers[0];
    }
   }
   Guid? stockLocOverride=null;
   string? allowedMenuJson=null;
   if(resolvedDrawer is Guid dId)
   {
    var regInfo=await w.Db.Database.SqlQuery<string>($"""
     SELECT coalesce((SELECT jsonb_build_object('loc',r.stock_location_id,'menu',st.menu_variant_ids)::text
      FROM sales_register r
      LEFT JOIN sales_popup_stall st ON st.branch_id=r.branch_id AND st.drawer_id=r.drawer_id AND st.status='Active'
      WHERE r.branch_id={branchId} AND r.drawer_id={dId}),'null') AS "Value"
     """).SingleAsync(t);
    using var doc=JsonDocument.Parse(regInfo);
    if(doc.RootElement.ValueKind==JsonValueKind.Object)
    {
     if(doc.RootElement.TryGetProperty("loc",out var locEl)&&locEl.ValueKind==JsonValueKind.String&&Guid.TryParse(locEl.GetString(),out var parsedLoc))
      stockLocOverride=parsedLoc;
     if(doc.RootElement.TryGetProperty("menu",out var menuEl)&&menuEl.ValueKind==JsonValueKind.Array&&menuEl.GetArrayLength()>0)
      allowedMenuJson=menuEl.GetRawText();
    }
   }
   return await Query(w,$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q) ORDER BY q.description),'[]'::jsonb)::text AS "Value" FROM
   (SELECT c.variant_id AS "variantId",c.revision_id AS "revisionId",c.description,c.unit_centavos AS "unitCentavos",
   CASE WHEN c.recipe_version_id IS NULL THEN
     CASE WHEN b.item_id IS NULL OR NOT coalesce(bl.active,false) THEN 0 ELSE floor((b.quantity-b.reserved-b.allocated)/c.units_per_item) END
   ELSE coalesce((SELECT min(CASE WHEN rb.item_id IS NULL OR NOT coalesce(i.active,false) OR NOT coalesce(l.active,false) THEN 0 ELSE floor((rb.quantity-rb.reserved-rb.allocated)*r.yield_qty/(x->>'quantity')::numeric) END) FROM erp_recipe_version r CROSS JOIN LATERAL jsonb_array_elements(r.lines_json::jsonb) x LEFT JOIN erp_stock_balance rb ON rb.branch_id=c.branch_id AND rb.location_id=COALESCE(CAST({stockLocOverride} AS uuid),c.location_id) AND rb.item_id=(x->>'itemId')::uuid LEFT JOIN erp_item i ON i.branch_id=c.branch_id AND i.item_id=rb.item_id LEFT JOIN erp_location l ON l.branch_id=c.branch_id AND l.location_id=COALESCE(CAST({stockLocOverride} AS uuid),c.location_id) WHERE r.branch_id=c.branch_id AND r.version_id=c.recipe_version_id),0) END AS "availableQuantity"
   FROM sales_catalog c
   LEFT JOIN erp_stock_balance b ON b.branch_id=c.branch_id AND b.location_id=COALESCE(CAST({stockLocOverride} AS uuid),c.location_id) AND b.item_id=c.item_id
   LEFT JOIN erp_location bl ON bl.branch_id=c.branch_id AND bl.location_id=COALESCE(CAST({stockLocOverride} AS uuid),c.location_id)
   WHERE c.branch_id={branchId} AND c.enabled
     AND (CAST({allowedMenuJson} AS text) IS NULL OR c.variant_id IN (SELECT (v)::uuid FROM jsonb_array_elements_text(CAST({allowedMenuJson} AS jsonb)) v))
   ORDER BY c.description,c.variant_id LIMIT 200) q
   """,t);
  },ct));

  s.MapGet("/registers",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>Read(branchId,h,a,tx,"shift.read",async(w,t)=>{
   var terminal=await Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT r.drawer_id AS "drawerId",r.terminal_id AS "terminalId",r.enabled,r.label,
      r.operating_mode AS "operatingMode",r.stock_location_id AS "stockLocationId",
      l.name AS "stockLocationName",r.fulfillment_style AS "fulfillmentStyle",
      st.stall_id AS "stallId",st.name AS "stallName",st.venue AS "stallVenue"
     FROM sales_register r
     LEFT JOIN erp_location l ON l.branch_id=r.branch_id AND l.location_id=r.stock_location_id
     LEFT JOIN sales_popup_stall st ON st.branch_id=r.branch_id AND st.drawer_id=r.drawer_id AND st.status='Active'
     WHERE r.branch_id={branchId} AND r.terminal_id={terminal.Value} AND r.enabled
     ORDER BY CASE r.operating_mode WHEN 'Store' THEN 0 ELSE 1 END, r.label NULLS LAST, r.drawer_id) q
    """,t);
  },ct));

  s.MapGet("/current-shift",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>Read(branchId,h,a,tx,"shift.read",async(w,t)=>{
   var terminal=await Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await Query(w,$"""
    SELECT coalesce((SELECT to_jsonb(q) FROM (SELECT sh.shift_id AS "shiftId",sh.drawer_id AS "drawerId",sh.terminal_id AS "terminalId",sh.custody_epoch AS epoch,sh.version,sh.state,sh.business_date AS "businessDate",sh.pause_reason AS "pauseReason",sh.paused_at AS "pausedAt",sh.close_reason AS "closeReason",sh.variance_note AS "varianceNote",
      r.operating_mode AS "operatingMode",r.stock_location_id AS "stockLocationId",l.name AS "stockLocationName",r.fulfillment_style AS "fulfillmentStyle",
      st.stall_id AS "stallId",st.name AS "stallName",st.venue AS "stallVenue"
    FROM sales_shift sh
    JOIN sales_register r ON r.branch_id=sh.branch_id AND r.drawer_id=sh.drawer_id
    LEFT JOIN erp_location l ON l.branch_id=r.branch_id AND l.location_id=r.stock_location_id
    LEFT JOIN sales_popup_stall st ON st.branch_id=r.branch_id AND st.drawer_id=r.drawer_id
    WHERE sh.branch_id={branchId} AND sh.cashier_id={w.Scope.ActorId} AND sh.terminal_id={terminal.Value} AND sh.state<>'Closed') q),'null'::jsonb)::text AS "Value"
    """,t);
  },ct));

  s.MapGet("/shift-lifecycle",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,SalesTransactions service,CancellationToken ct)=>Read(branchId,h,a,tx,"shift.read",async(w,t)=>{
   var terminal=await Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   var canOperate=await IamPolicy.HasGrantAsync(w.Db,w.Scope.ActorId,branchId,"sales","open",t)
    ||await IamPolicy.HasGrantAsync(w.Db,w.Scope.ActorId,branchId,"sales","close",t);
   var canSupervise=await IamPolicy.HasGrantAsync(w.Db,w.Scope.ActorId,branchId,"sales","approve-close",t);
   var payload=await service.ReadShiftLifecycleAsync(w,terminal.Value,canOperate,canSupervise,t);
   return Results.Json(payload,CafePosShiftLifecycleAdapter.WireJson);
  },ct));

  s.MapGet("/orders",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>Read(branchId,h,a,tx,"orders.read",async(w,t)=>{
   var terminal=await Terminal(h,w,cfg,t);if(terminal is null)return Results.Forbid();
   return await Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT o.sale_id AS "saleId",o.version,o.state,o.bill_snapshot->>'description' AS description,
    (o.bill_snapshot->>'quantity')::int AS quantity, (SELECT coalesce(jsonb_agg(jsonb_build_object('description',x->>'description','quantity',(x->>'quantity')::int)),'[]'::jsonb) FROM jsonb_array_elements(coalesce(nullif(o.bill_snapshot->'lines','null'::jsonb),jsonb_build_array(jsonb_build_object('description',o.bill_snapshot->>'description','quantity',o.bill_snapshot->>'quantity')))) x) AS lines,(o.bill_snapshot->>'total')::bigint AS "totalCentavos",
    coalesce((SELECT sum(t.applied_centavos) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed'),0) AS "paidCentavos",
    o.confirmed_at AS "confirmedAt",
    (SELECT max(ob."OccurredAt") FROM outbox ob WHERE ob."BranchId"=o.branch_id AND ob."Type"='sales.ready' AND ob."Payload" LIKE '%'||o.sale_id::text||'%') AS "readyAt",
    (SELECT max(ob."OccurredAt") FROM outbox ob WHERE ob."BranchId"=o.branch_id AND ob."Type"='sales.fulfill' AND ob."Payload" LIKE '%'||o.sale_id::text||'%') AS "fulfilledAt",
    (SELECT jsonb_build_object('sequenceNumber',p.sequence_number,'printId',p.print_id,'sha256',p.sha256,'isReprint',p.is_reprint,'createdAt',p.created_at) FROM sales_ticket_print_log p WHERE p.branch_id=o.branch_id AND p.sale_id=o.sale_id AND p.document_kind='CustomerReceipt' ORDER BY p.is_reprint ASC,p.sequence_number ASC LIMIT 1) AS "receipt",
    (SELECT jsonb_build_object('exchangeId',e.exchange_id,'kind',e.kind,'receivedCentavos',e.received_centavos,'changeCentavos',e.change_centavos,'appliedCentavos',e.applied_centavos) FROM sales_exchange e WHERE e.branch_id=o.branch_id AND e.sale_id=o.sale_id AND e.state='Pending') AS "pendingExchange"
    FROM sales_order o JOIN sales_shift s USING(branch_id,shift_id)
    WHERE o.branch_id={branchId} AND s.cashier_id={w.Scope.ActorId} AND s.terminal_id={terminal.Value} AND s.state<>'Closed'
    ORDER BY o.confirmed_at NULLS LAST,o.sale_id LIMIT 200) q
    """,t);
  },ct));

  s.MapGet("/kitchen-queue",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Read(branchId,h,a,tx,"kitchen.read",(w,t)=>Query(w,KitchenQueueSql(branchId),t),ct));



  s.MapGet("/close-queue",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Read(branchId,h,a,tx,"close-review",(w,t)=>Query(w,$"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT s.shift_id AS "shiftId",s.version AS "shiftVersion",s.state,s.close_reason AS "closeReason",s.variance_note AS "varianceNote",
    c.count_version AS "countVersion",c.expected_centavos AS "expectedCentavos",c.actual_centavos AS "actualCentavos",
    c.actual_centavos-c.expected_centavos AS "varianceCentavos"
    FROM sales_shift s JOIN sales_count c ON c.branch_id=s.branch_id AND c.shift_id=s.shift_id
      AND c.count_version=(SELECT max(c2.count_version) FROM sales_count c2 WHERE c2.branch_id=s.branch_id AND c2.shift_id=s.shift_id)
    WHERE s.branch_id={branchId} AND s.state IN ('Counted','ClosingAuthorization') AND s.cashier_id<>{w.Scope.ActorId} ORDER BY s.shift_id LIMIT 200) q
    """,t),ct));

 }
  public static FormattableString KitchenQueueSql(Guid branchId) => $"""
    SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
    (SELECT o.sale_id AS "saleId",o.version,o.state,o.bill_snapshot->>'description' AS description,
    CASE WHEN (SELECT coalesce(sum(t.applied_centavos),0) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed')=(o.bill_snapshot->>'total')::bigint
      THEN 'ConfirmedPayment' ELSE 'AuthorizedCredit' END AS "preparationEvidence",
    (o.bill_snapshot->>'quantity')::int AS quantity, (SELECT coalesce(jsonb_agg(jsonb_build_object('description',x->>'description','quantity',(x->>'quantity')::int)),'[]'::jsonb) FROM jsonb_array_elements(coalesce(nullif(o.bill_snapshot->'lines','null'::jsonb),jsonb_build_array(jsonb_build_object('description',o.bill_snapshot->>'description','quantity',o.bill_snapshot->>'quantity')))) x) AS lines,k.outbox_id AS "outboxId",k.delivered_at AS "deliveredAt"
    FROM sales_order o JOIN sales_ticket k USING(branch_id,sale_id)
    JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
    JOIN sales_register reg ON reg.branch_id=sh.branch_id AND reg.drawer_id=sh.drawer_id
    WHERE o.branch_id={branchId} AND o.state IN ('Confirmed','Preparing','Ready')
    AND NOT (reg.operating_mode='PopUp' AND reg.fulfillment_style='DirectCounter')
    AND ((SELECT coalesce(sum(t.applied_centavos),0) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed')=(o.bill_snapshot->>'total')::bigint
      OR EXISTS(SELECT 1 FROM sales_credit_prep_entitlement e
        JOIN erp_open_document d ON d.branch_id=e.branch_id AND d.document_id=e.ar_document_id AND d.kind='AR'
        WHERE e.branch_id=o.branch_id AND e.sale_id=o.sale_id
          AND e.authorized_amount_centavos=(o.bill_snapshot->>'total')::bigint
            -(SELECT coalesce(sum(t.applied_centavos),0) FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Confirmed')))
    AND NOT EXISTS(SELECT 1 FROM sales_exchange e WHERE e.branch_id=o.branch_id AND e.sale_id=o.sale_id AND e.state='Pending')
    ORDER BY o.sale_id LIMIT 200) q
    """;
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
 public static void Map(RouteGroupBuilder s)
 {
  MapFirstSlice(s);
  s.MapGet("/register-admin",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>Read(branchId,h,a,tx,"register.manage",(w,t)=>Query(w,$"""
    SELECT jsonb_build_object('qualificationTerminalId',CAST({cfg["CAFE_QUALIFICATION_TERMINAL"]} AS text),'registers',coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb))::text AS "Value" FROM
    (SELECT r.drawer_id AS "drawerId",r.terminal_id AS "terminalId",r.enabled,r.label,
      r.operating_mode AS "operatingMode",r.stock_location_id AS "stockLocationId",
      l.name AS "stockLocationName",r.fulfillment_style AS "fulfillmentStyle",
      st.stall_id AS "stallId",st.name AS "stallName",st.status AS "stallStatus"
     FROM sales_register r
     LEFT JOIN erp_location l ON l.branch_id=r.branch_id AND l.location_id=r.stock_location_id
     LEFT JOIN sales_popup_stall st ON st.branch_id=r.branch_id AND st.drawer_id=r.drawer_id
     WHERE r.branch_id={branchId} ORDER BY CASE r.operating_mode WHEN 'Store' THEN 0 ELSE 1 END, r.drawer_id LIMIT 200) q
    """,t),ct,true));

  s.MapGet("/report",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Read(branchId,h,a,tx,"report.read",(w,t)=>Query(w,$"""
    SELECT jsonb_build_object(
    'closedShifts',(SELECT coalesce(jsonb_agg(to_jsonb(q)-'sortClosedAt' ORDER BY q."sortClosedAt" DESC,q."shiftId"),'[]'::jsonb) FROM (SELECT cl.closed_at AS "sortClosedAt",s.shift_id AS "shiftId",s.business_date AS "businessDate",s.opening_centavos AS "openingCentavos",c.expected_centavos AS "expectedCentavos",c.actual_centavos AS "actualCentavos",cl.approved_by AS "approvedBy" FROM sales_close cl JOIN sales_shift s USING(branch_id,shift_id) JOIN sales_count c USING(branch_id,shift_id,count_version) WHERE s.branch_id={branchId} ORDER BY cl.closed_at DESC,s.shift_id LIMIT 100) q),
    'stock',(SELECT coalesce(jsonb_agg(to_jsonb(q) ORDER BY q."locationId",q."itemId"),'[]'::jsonb) FROM (SELECT location_id AS "locationId",item_id AS "itemId",quantity,reserved,allocated,value_centavos AS "valueCentavos",version FROM erp_stock_balance WHERE branch_id={branchId} ORDER BY location_id,item_id LIMIT 200) q),
    'journals',(SELECT coalesce(jsonb_agg(to_jsonb(q)-'sortCreatedAt' ORDER BY q."sortCreatedAt" DESC,q."journalId"),'[]'::jsonb) FROM (SELECT j.created_at AS "sortCreatedAt",j.journal_id AS "journalId",j.source_event_id AS "sourceId",j.subject_id AS "subjectId",j.posting_type AS "postingType",j.business_date AS "businessDate",sum(l.debit_centavos) AS "debitCentavos",sum(l.credit_centavos) AS "creditCentavos" FROM erp_journal j JOIN erp_journal_line l USING(branch_id,journal_id) WHERE j.branch_id={branchId} GROUP BY j.branch_id,j.journal_id ORDER BY j.created_at DESC,j.journal_id LIMIT 100) q)
    )::text AS "Value"
    """,t),ct,false));

  s.MapPut("/registers/{drawerId:guid}",async(Guid branchId,Guid drawerId,RegisterCommand command,HttpContext h,IBranchAccess a,IPlatformTransactions tx,IConfiguration cfg,CancellationToken ct)=>{
   if(!Guid.TryParse(h.User.FindFirst("session_id")?.Value,out var session))return Results.Unauthorized();
   var scope=await a.RequireAsync(session,branchId,"sales","register.manage",ct);if(scope is null)return Results.Forbid();
#if CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS
   var terminal=command.TerminalId;
   if(drawerId==Guid.Empty||terminal==Guid.Empty)return Results.BadRequest();
#else
   if(drawerId==Guid.Empty||!Guid.TryParse(cfg["CAFE_QUALIFICATION_TERMINAL"],out var terminal)||terminal!=command.TerminalId)return Results.BadRequest();
#endif
   if(command.Label is not null&&(string.IsNullOrWhiteSpace(command.Label)||command.Label.Trim().Length>100))return Results.BadRequest();
   try{
    var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(command,Json)));
    var outcome=await tx.ExecuteMutationAsync(scope,new("register-config",command.Key,command.SourceId,drawerId.ToString("D"),digest),async(w,t)=>{
     if(!await w.Db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.IsOwner,t))throw new UnauthorizedAccessException();
     var active=await w.Db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id={branchId} AND drawer_id={drawerId} AND state<>'Closed') AS \"Value\"").SingleAsync(t);
     if(active)throw new InvalidOperationException();
     if(command.Enabled)
     {
      var closedPopup=await w.Db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM sales_register r JOIN sales_popup_stall st ON st.branch_id=r.branch_id AND st.drawer_id=r.drawer_id WHERE r.branch_id={branchId} AND r.drawer_id={drawerId} AND r.operating_mode='PopUp' AND st.status<>'Active') AS \"Value\"").SingleAsync(t);
      if(closedPopup)throw new InvalidOperationException("Closed pop-up stall register cannot be re-enabled");
     }
     var count=await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_register(branch_id,drawer_id,terminal_id,enabled,label) VALUES({branchId},{drawerId},{terminal},{command.Enabled},{(command.Label==null?null:command.Label.Trim())}) ON CONFLICT(branch_id,drawer_id) DO UPDATE SET enabled=EXCLUDED.enabled,label=coalesce(EXCLUDED.label,sales_register.label) WHERE sales_register.terminal_id=EXCLUDED.terminal_id",t);
     if(count!=1)throw new InvalidOperationException();
     await w.AppendEventAsync("sales.register-config",JsonSerializer.Serialize(new{drawerId},Json),t);
     var label=await w.Db.Database.SqlQuery<string?>($"SELECT label AS \"Value\" FROM sales_register WHERE branch_id={branchId} AND drawer_id={drawerId}").SingleAsync(t);
     return JsonSerializer.Serialize(new{drawerId,terminalId=terminal,command.Enabled,label},Json);
    },ct);
    return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(outcome.Json),outcome.Replayed});
   }catch(UnauthorizedAccessException){return Results.Forbid();}
   catch(ArgumentException){return Results.BadRequest();}
   catch(MutationConflictException){return Results.Conflict(new{code="mutation_conflict"});}
   catch(InvalidOperationException){return Results.Conflict(new{code="register_conflict"});}
   catch(Npgsql.PostgresException e) when(e.SqlState is "23505" or "40001" or "40P01"){return Results.Conflict(new{code="register_conflict"});}
  });
 }
#endif
}
#endif
