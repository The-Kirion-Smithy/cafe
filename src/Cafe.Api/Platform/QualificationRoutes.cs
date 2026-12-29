#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;
#if CAFE_SALES_MODULE
using Cafe.Api.Modules.Sales;
#endif
#if CAFE_ERP_MODULE
using Cafe.Api.Modules.Erp;
#endif
namespace Cafe.Api.Platform;
public static class QualificationRoutes
{
 private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 private static Task<BranchScope?> Scope(HttpContext c,IBranchAccess access,Guid branch,string feature,string action,CancellationToken ct)
  =>Guid.TryParse(c.User.FindFirst("session_id")?.Value,out var session)?access.RequireAsync(session,branch,feature,action,ct):Task.FromResult<BranchScope?>(null);
 private static string? SafeDetail(string? message)
 {
  if(string.IsNullOrWhiteSpace(message))return null;
  var clean=string.Join(' ',message.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)).Trim();
  if(clean.Length==0||clean.Length>180)return null;
  if(clean.Contains("SQLSTATE",StringComparison.OrdinalIgnoreCase)||clean.Contains("SELECT ",StringComparison.OrdinalIgnoreCase)||
     clean.Contains("INSERT ",StringComparison.OrdinalIgnoreCase)||clean.Contains("UPDATE ",StringComparison.OrdinalIgnoreCase)||
     clean.Contains("DELETE ",StringComparison.OrdinalIgnoreCase)||clean.Contains("Npgsql",StringComparison.OrdinalIgnoreCase))return null;
  return clean;
 }
 private static async Task<IResult> Safe(Func<Task<IResult>> f)
 {
  try{return await f();}
  catch(UnauthorizedAccessException){return Results.Forbid();}
  catch(ArgumentException ex){return Results.BadRequest(new{code="invalid_command",detail=SafeDetail(ex.Message)});}
  catch(MutationConflictException){return Results.Conflict(new{code="mutation_conflict"});}
  catch(InvalidOperationException ex){return Results.Conflict(new{code="state_conflict",detail=SafeDetail(ex.Message)});}
  catch(PostgresException e) when(e.SqlState is "40001" or "40P01" or "23505" or "23503" or "23514" or "23P01" or "P0001"){return Results.Conflict(new{code="transaction_conflict"});}
 }
 private static IResult Outcome(MutationOutcome m)=>Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(m.Json),m.Replayed});
#if CAFE_QUALIFICATION_BUSINESS
 public static void Map(RouteGroupBuilder api)
 {
  var q=api.MapGroup("/qualification/branches/{branchId:guid}").RequireAuthorization();
  MapBusiness(q);
 }
#endif
 internal static void MapBusiness(RouteGroupBuilder q)
 {
  PeopleDocuments.Map(q);
#if CAFE_SALES_MODULE
  var s=q.MapGroup("/sales");
  OperatorProjections.Map(s);
  MapFirstSliceCommands(s);
#if CAFE_SALES_FULFILLMENT
  FulfillmentProjections.Map(s);
  Sale<PublishDeliveryRate>(s,"delivery-rate-publish",(x,a,r,c,t)=>x.PublishDeliveryRateAsync(a,r,c,t));
  Sale<DisableDeliveryRate>(s,"delivery-rate-disable",(x,a,r,c,t)=>x.DisableDeliveryRateAsync(a,r,c,t));
  Sale<ConfirmDelivery>(s,"confirm-delivery",(x,a,r,c,t)=>x.ConfirmDeliveryAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<AssignDelivery>(s,"delivery-assign",(x,a,r,c,t)=>x.AssignDeliveryAsync(a,r,c,t));
#if CAFE_SALES_RECOVERY
  Sale<RecoverDelivery>(s,"delivery-recover",(x,a,r,c,t)=>x.RecoverDeliveryAsync(a,r,c,t));
  Sale<ReviewPhysicalRecovery>(s,"physical-recovery-review",(x,a,r,c,t)=>x.ReviewPhysicalRecoveryAsync(a,r,c,t));
  RecoveryProjections.Map(s);
#if CAFE_SALES_RECOVERY_V2
  Sale<ReviewDispatchedCustody>(s,"delivery-custody-review",(x,a,r,c,t)=>x.ReviewDispatchedCustodyAsync(a,r,c,t));
  Sale<ApproveRevokedDispatch>(s,"delivery-custody-approve",(x,a,r,c,t)=>x.ApproveRevokedDispatchAsync(a,r,c,t));
  Sale<ResolveRevokedDispatch>(s,"delivery-custody-resolve",(x,a,r,c,t)=>x.ResolveRevokedDispatchAsync(a,r,c,t));
  Sale<ReviewDrawerEffect>(s,"drawer-recovery-review",(x,a,r,c,t)=>x.ReviewDrawerEffectAsync(a,r,c,t));
  s.MapGet("/drawer-recovery-intent/{shiftId:guid}/{operationId:guid}",(Guid branchId,Guid shiftId,Guid operationId,long expectedVersion,HttpContext http,IBranchAccess access,SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(http,access,branchId,"sales","drawer-recovery-review",ct);
   return scope is null?Results.Forbid():Results.Ok(await service.ReadDrawerRecoveryIntentAsync(scope,shiftId,operationId,expectedVersion,ct));
  }));
#endif
#endif
  Sale<DeliveryStep>(s,"delivery-dispatch",(x,a,r,c,t)=>x.DispatchDeliveryAsync(a,r,c,t));
  Sale<DeliveryStep>(s,"delivery-deliver",(x,a,r,c,t)=>x.DeliverAsync(a,r,c,t));
  Sale<DeliveryStep>(s,"delivery-fail",(x,a,r,c,t)=>x.FailDeliveryAsync(a,r,c,t));
  Sale<SaveBookingResource>(s,"booking-resource-save",(x,a,r,c,t)=>x.SaveBookingResourceAsync(a,r,c,t));
  Sale<ReserveBooking>(s,"booking-reserve",(x,a,r,c,t)=>x.ReserveBookingAsync(a,r,c,t));
  Sale<ReviseBooking>(s,"booking-revise",(x,a,r,c,t)=>x.ReviseBookingAsync(a,r,c,t));
  Sale<CancelBooking>(s,"booking-cancel",(x,a,r,c,t)=>x.CancelBookingAsync(a,r,c,t));
#endif
#if CAFE_SALES_FINANCE
  FinanceCustodyProjections.Map(s);
  Sale<MixedRefund>(s,"mixed-reversal-intent",(x,a,r,c,t)=>x.BeginMixedRefundAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<MixedRefund>(s,"mixed-reversal-complete",(x,a,r,c,t)=>x.CompleteMixedRefundAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
#endif
#if CAFE_SALES_CART
  CartProjections.Map(s);
  Sale<ApproveDrawerOperation>(s,"approve-cash-operation",(x,a,r,c,t)=>x.ApproveDrawerOperationAsync(a,r,c,t));
  Sale<BeginDrawerOperation>(s,"drawer-operation-intent",(x,a,r,c,t)=>x.BeginDrawerOperationAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<FinishDrawerOperation>(s,"drawer-operation-complete",(x,a,r,c,t)=>x.CompleteDrawerOperationAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<CancelDrawerOperation>(s,"drawer-operation-cancel",(x,a,r,c,t)=>x.CancelDrawerOperationAsync(a,r,c,t));
#endif
  Sale<ConfirmOrder>(s,"confirm",(x,a,r,c,t)=>x.ConfirmAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<ApproveVoid>(s,"approve_void",(x,a,r,c,t)=>x.ApproveVoidAsync(a,r,c,t));
  Sale<VoidCash>(s,"void-intent",(x,a,r,c,t)=>x.BeginVoidAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<VoidCash>(s,"void-complete",(x,a,r,c,t)=>x.CompleteVoidAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<UnpaidVoid>(s,"void-unpaid",(x,a,r,c,t)=>x.VoidUnpaidAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<ApproveExchangeCancel>(s,"approve-exchange-cancel",(x,a,r,c,t)=>x.ApproveExchangeCancelAsync(a,r,c,t));
  Sale<CancelExchange>(s,"exchange-cancel",(x,a,r,c,t)=>x.CancelExchangeAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  // first-slice blind count and review mapped above
#endif
#if CAFE_ERP_MODULE
  var e=q.MapGroup("/erp");
#if CAFE_SALES_FINANCE
  FinanceCustodyProjections.MapManager(e);
  e.MapPost("/approve-mixed-reversal",(Guid branchId,ErpEnvelope<ApproveMixedReversal> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,IErpFinance service,CancellationToken ct)=>Safe(()=>ErpCore(branchId,body,http,access,tx,"approve-mixed-reversal","approve_finance",c=>c.SourceId,c=>c.Command?.SaleId??Guid.Empty,async(w,c,t)=>{
   var result=await service.ApproveMixedReversalAsync(w,c,t);
   await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO sales_mixed_approval_context(branch_id,approval_id,requester_id,sale_id,command_json) VALUES({branchId},{c.Command.ApprovalId},{c.RequesterId},{c.Command.SaleId},{JsonSerializer.Serialize(c.Command,Json)})",t);
   return result;
  },ct)));
#endif
#if CAFE_ERP_WORKSPACE && (CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS)
  ErpWorkspace.MapOperational(e);
#elif CAFE_ERP_WORKSPACE && CAFE_QUALIFICATION_BUSINESS
  ErpWorkspace.MapQualification(e);
#endif
  Erp<ReceiveStock>(e,"receive","execute",c=>c.SourceId,c=>c.Key?.ItemId??Guid.Empty,(x,w,c,t)=>x.ReceiveAsync(w,c,t));
  ErpProc<PurchaseRequest>(e,"purchase-request","purchase_request",c=>c.SourceId,c=>c.RequestId,(x,w,c,t)=>x.CreateRequestAsync(w,c,t));
  ErpProc<ApprovePurchaseRequest>(e,"approve-purchase","approve_purchase",c=>c.SourceId,c=>c.RequestId,(x,w,c,t)=>x.ApproveRequestAsync(w,c,t));
  ErpProc<CreatePurchaseOrder>(e,"purchase-order","purchase_order",c=>c.SourceId,c=>c.OrderId,(x,w,c,t)=>x.CreateOrderAsync(w,c,t));
  ErpProc<ReceivePurchaseOrder>(e,"receiving-report","purchase_receive",c=>c.SourceId,c=>c.ReceiptId,(x,w,c,t)=>x.ReceiveOrderAsync(w,c,t));
  ErpProc<MatchSupplierInvoice>(e,"match-invoice","ap_invoice",c=>c.SourceId,c=>c.InvoiceId,(x,w,c,t)=>x.MatchInvoiceAsync(w,c,t));
  ErpProc<AllocateSettlement>(e,"allocate","settle_document",c=>c.SourceId,c=>c.AllocationId,(x,w,c,t)=>x.AllocateAsync(w,c,t));
#endif
 }
#if CAFE_SALES_MODULE
 internal static void MapFirstSliceCommands(RouteGroupBuilder s)
 {
#if CAFE_SALES_CART
  Sale<ConfirmCart>(s,"confirm-cart",(x,a,r,c,t)=>x.ConfirmCartAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<ConfirmElectronic>(s,"electronic-confirm",(x,a,r,c,t)=>x.ConfirmElectronicAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<SubmitEvidence>(s,"evidence-submit",(x,a,r,c,t)=>x.SubmitEvidenceAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<ResolveEvidence>(s,"evidence-resolve",(x,a,r,c,t)=>x.ResolveEvidenceAsync(a,r,c,t));
#endif
  Sale<OpenDrawer>(s,"open",(x,a,r,c,t)=>x.OpenAsync(a,r,c,t),c=>c.TerminalId);
  SaleScoped<PauseShiftCommand>(s,"pause","open",(x,a,r,c,t)=>x.PauseShiftAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  SaleScoped<ResumeShiftCommand>(s,"resume","open",(x,a,r,c,t)=>x.ResumeShiftAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  SaleScoped<InitiateCloseCommand>(s,"initiate-close","count",(x,a,r,c,t)=>x.InitiateCloseAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<CashIntent>(s,"cash-intent",(x,a,r,c,t)=>x.BeginCashAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<CompleteCash>(s,"cash-complete",(x,a,r,c,t)=>x.CompleteCashAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<KitchenDelivery>(s,"kitchen-ack",(x,a,r,c,t)=>x.AcknowledgeAsync(a,r,c,t));
  Sale<KitchenStep>(s,"prepare",(x,a,r,c,t)=>x.PrepareAsync(a,r,c,t));
  Sale<KitchenStep>(s,"ready",(x,a,r,c,t)=>x.ReadyAsync(a,r,c,t));
  Sale<KitchenStep>(s,"fulfill",(x,a,r,c,t)=>x.FulfillAsync(a,r,c,t));
  Sale<BlindCount>(s,"count",(x,a,r,c,t)=>x.CountAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  SaleScoped<RequestVarianceAuthorizationCommand>(s,"request-variance-authorization","close",(x,a,r,c,t)=>x.RequestVarianceAuthorizationAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  Sale<ApproveClose>(s,"approve-close",(x,a,r,c,t)=>x.ApproveCloseAsync(a,r,c,t));
  SaleScoped<AuthorizeAndCloseCommand>(s,"authorize-close","approve-close",(x,a,r,c,t)=>x.AuthorizeAndCloseAsync(a,r,c,t));
  Sale<CloseDrawer>(s,"close",(x,a,r,c,t)=>x.CloseAsync(a,r,c,t),c=>c.Custody?.TerminalId??Guid.Empty);
  s.MapPost("/blind-view",(Guid branchId,Custody command,HttpContext http,IBranchAccess access,CafeDbContext db,IConfiguration cfg,SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(http,access,branchId,"sales","blind-view",ct);
   if(scope is null||!await Terminal(http,db,cfg,scope,command.TerminalId,ct))return Results.Forbid();
   return Results.Ok(await service.BlindViewAsync(scope,command,ct));
  }));
  s.MapGet("/close-review/{shiftId:guid}",(Guid branchId,Guid shiftId,HttpContext http,IBranchAccess access,SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(http,access,branchId,"sales","close-review",ct);
   return scope is null?Results.Forbid():Results.Ok(await service.ReviewCountAsync(scope,shiftId,ct));
  }));
 }
 public sealed record SaleEnvelope<T>(SalesRequest Request,T Command);
 private static async Task<bool> Terminal(HttpContext http,CafeDbContext db,IConfiguration cfg,BranchScope scope,Guid requested,CancellationToken ct)
  => requested!=Guid.Empty && await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct)==requested;
 private static void Sale<T>(RouteGroupBuilder group,string action,Func<SalesTransactions,BranchScope,SalesRequest,T,CancellationToken,Task<MutationOutcome>> execute,Func<T,Guid>? terminal=null) where T:class
  => SaleScoped(group,action,action,execute,terminal);
 private static void SaleScoped<T>(RouteGroupBuilder group,string route,string action,Func<SalesTransactions,BranchScope,SalesRequest,T,CancellationToken,Task<MutationOutcome>> execute,Func<T,Guid>? terminal=null) where T:class
 {
  group.MapPost("/"+route,(Guid branchId,SaleEnvelope<T> body,HttpContext http,IBranchAccess access,CafeDbContext db,IConfiguration cfg,SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(http,access,branchId,"sales",action,ct);
   if(scope is null)return Results.Forbid();
   if(body.Request is null||body.Command is null)return Results.BadRequest();
   if((action is "delivery-rate-publish" or "delivery-rate-disable" or "booking-resource-save") && !await db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.IsOwner,ct))return Results.Forbid();
   if(terminal is not null&&!await Terminal(http,db,cfg,scope,terminal(body.Command),ct))return Results.Forbid();
   if(action=="fulfill"&&body.Command is KitchenStep step)
   {
    var bound=await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct);
    if(bound is null||!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM sales_order o JOIN sales_shift s USING(branch_id,shift_id) WHERE o.branch_id={branchId} AND o.sale_id={step.SaleId} AND s.cashier_id={scope.ActorId} AND s.terminal_id={bound.Value}) AS \"Value\"").SingleAsync(ct))return Results.Forbid();
   }
#if CAFE_SALES_FULFILLMENT
   if(body.Command is AssignDelivery assign)http.RequestServices.GetRequiredService<DeliveryEligibility>().AssigneeId=assign.AssigneeId;
#if CAFE_SALES_RECOVERY
   if(body.Command is RecoverDelivery recover)http.RequestServices.GetRequiredService<DeliveryEligibility>().AssigneeId=recover.AssigneeId;
#endif
#endif
   var capture=http.RequestServices.GetRequiredService<ApprovalContext>();
   if(body.Command is ApproveClose close)capture.Pending=new(close.ApprovalId,close.ShiftId,close.CountVersion,close.Reason);
   if(body.Command is AuthorizeAndCloseCommand authClose)capture.Pending=new(authClose.ApprovalId,authClose.ShiftId,authClose.CountVersion,authClose.Reason);
   if(body.Command is ApproveVoid voidApproval)capture.Pending=new(voidApproval.ApprovalId,voidApproval.SaleId,voidApproval.SaleVersion,voidApproval.Reason);
#if CAFE_SALES_CART
   if(body.Command is ApproveDrawerOperation drawer)capture.Pending=new(drawer.ApprovalId,drawer.ShiftId,drawer.ShiftVersion,drawer.Reason,drawer.OperationId,drawer.Kind,drawer.AmountCentavos);
#endif
   return Outcome(await execute(service,scope,body.Request,body.Command,ct));
  }));
 }
#endif
#if CAFE_ERP_MODULE
 public sealed record ErpEnvelope<T>(string Key,T Command);
 private static async Task<IResult> ErpCore<T>(Guid branchId,ErpEnvelope<T> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,string operation,string action,Func<T,Guid> source,Func<T,Guid> resource,Func<PlatformWork,T,CancellationToken,Task<ErpResult>> execute,CancellationToken ct) where T:class
 {
  var scope=await Scope(http,access,branchId,"erp",action,ct);
  if(scope is null)return Results.Forbid();
  if(body.Command is null||resource(body.Command)==Guid.Empty)return Results.BadRequest();
  var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body.Command,Json)));
  var identity=new MutationIdentity(operation,body.Key,source(body.Command),resource(body.Command).ToString("D"),digest);
  var result=await tx.ExecuteMutationAsync(scope,identity,async(w,t)=>{
   var value=await execute(w,body.Command,t);
   await w.AppendEventAsync("erp."+operation,JsonSerializer.Serialize(new{resourceId=resource(body.Command)},Json),t);
   return JsonSerializer.Serialize(value,Json);
  },ct);
  return Outcome(result);
 }
 private static void Erp<T>(RouteGroupBuilder group,string operation,string action,Func<T,Guid> source,Func<T,Guid> resource,Func<IErpTransactions,PlatformWork,T,CancellationToken,Task<ErpResult>> execute) where T:class
 {
  group.MapPost("/"+operation,(Guid branchId,ErpEnvelope<T> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,IErpTransactions service,CancellationToken ct)=>Safe(()=>ErpCore(branchId,body,http,access,tx,operation,action,source,resource,(w,c,t)=>execute(service,w,c,t),ct)));
 }
 private static void ErpProc<T>(RouteGroupBuilder group,string operation,string action,Func<T,Guid> source,Func<T,Guid> resource,Func<IErpProcurement,PlatformWork,T,CancellationToken,Task<ErpResult>> execute) where T:class
 {
  group.MapPost("/"+operation,(Guid branchId,ErpEnvelope<T> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,IErpProcurement service,CancellationToken ct)=>Safe(()=>ErpCore(branchId,body,http,access,tx,operation,action,source,resource,(w,c,t)=>execute(service,w,c,t),ct)));
 }
#endif
}
#endif
