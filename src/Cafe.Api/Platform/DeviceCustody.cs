using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace Cafe.Api.Platform;
public sealed class DeviceFence
{
 internal Guid? DeviceId {get;set;}
 internal string? Digest {get;set;}
 internal Guid? TerminalId {get;set;}
 internal static Guid IntentTerminal(string? raw)
 {
  if(raw is null)throw new UnauthorizedAccessException("Missing original custody command");
  using var doc=JsonDocument.Parse(raw);
  if(!doc.RootElement.TryGetProperty("custody",out var custody)||!custody.TryGetProperty("terminalId",out var terminal)||!terminal.TryGetGuid(out var value)||value==Guid.Empty)throw new UnauthorizedAccessException("Missing original terminal identity");
  return value;
 }
 internal static async Task RequireHistoricalAsync(DeviceFence? fence,CafeDbContext db,BranchScope scope,Guid? terminal,CancellationToken ct)
 {
  var assigned=await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM platform_device WHERE branch_id={scope.BranchId} AND actor_id={scope.ActorId}) AS \"Value\"").SingleAsync(ct);
  if(!assigned && terminal is null && fence?.DeviceId is null)return;
  if(fence?.DeviceId is null || fence.TerminalId is null || (terminal.HasValue&&fence.TerminalId!=terminal))throw new UnauthorizedAccessException("Historical device credential required for assigned terminal");
  await fence.RecheckAsync(db,scope,ct);
 }
 internal async Task RecheckAsync(CafeDbContext db,BranchScope scope,CancellationToken ct)
 {
  if(DeviceId is not Guid id)return;
  if(!await IamPolicy.HasGrantAsync(db,scope.ActorId,scope.BranchId,"platform","device.pair",ct))throw new UnauthorizedAccessException();
  if(!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM platform_device d JOIN sales_register r USING(branch_id,terminal_id) WHERE d.branch_id={scope.BranchId} AND d.device_id={id} AND d.actor_id={scope.ActorId} AND d.terminal_id={TerminalId} AND d.credential_digest={Digest} AND d.paired_at>clock_timestamp()-interval '30 days' AND d.revoked_at IS NULL AND r.enabled) AS \"Value\"").SingleAsync(ct))throw new UnauthorizedAccessException();
 }
}
public static class DeviceCustody
{
 public const string CookieName="__Host-cafe-device";
 public sealed record Issue(Guid DeviceId,Guid TerminalId,Guid ActorId,string Label);
 public sealed record Pair(Guid DeviceId,string Code);
 private static bool ValidToken(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
 private static Task<BranchScope?> Scope(HttpContext h,IBranchAccess a,Guid b,string feature,string action,CancellationToken ct)=>Guid.TryParse(h.User.FindFirst("session_id")?.Value,out var s)?a.RequireAsync(s,b,feature,action,ct):Task.FromResult<BranchScope?>(null);
 private static async Task<IResult> Safe(Func<Task<IResult>> run)
 {
  try{return await run();}
  catch(UnauthorizedAccessException){return Results.Forbid();}
  catch(InvalidOperationException){return Results.Conflict(new{code="device_conflict"});}
  catch(Npgsql.PostgresException e) when(e.SqlState is "23505" or "23503" or "23514" or "P0001" or "40001" or "40P01"){return Results.Conflict(new{code="device_conflict"});}
 }
 public static async Task<Guid?> ResolveAsync(HttpContext h,CafeDbContext db,IConfiguration cfg,BranchScope scope,CancellationToken ct)
 {
  var token=h.Request.Cookies[CookieName];
  if(token is not null)
  {
   if(!ValidToken(token)||!await IamPolicy.HasGrantAsync(db,scope.ActorId,scope.BranchId,"platform","device.pair",ct))return null;
   var digest=SessionTokens.Digest(token);
   var id=await db.Database.SqlQuery<Guid?>($"SELECT d.device_id AS \"Value\" FROM platform_device d JOIN sales_register r USING(branch_id,terminal_id) WHERE d.branch_id={scope.BranchId} AND d.actor_id={scope.ActorId} AND d.credential_digest={digest} AND d.paired_at>clock_timestamp()-interval '30 days' AND d.revoked_at IS NULL AND r.enabled").SingleOrDefaultAsync(ct);
   if(id is null)return null;
   var terminal=await db.Database.SqlQuery<Guid>($"SELECT terminal_id AS \"Value\" FROM platform_device WHERE branch_id={scope.BranchId} AND device_id={id.Value}").SingleAsync(ct);
   var fence=h.RequestServices.GetRequiredService<DeviceFence>();fence.DeviceId=id;fence.Digest=digest;fence.TerminalId=terminal;
   return terminal;
  }
#if CAFE_QUALIFICATION_HOST
  // Legacy isolated fixture only; once an actor has a device record, even revoked, no synthetic fallback.
  if(!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM platform_device WHERE branch_id={scope.BranchId} AND actor_id={scope.ActorId}) AS \"Value\"").SingleAsync(ct)
   && Guid.TryParse(cfg["CAFE_QUALIFICATION_TERMINAL"],out var bound)
   && await db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.Username=="ci-cashier",ct))return bound;
#endif
  return null;
 }
 public static void Map(RouteGroupBuilder api)
 {
  var g=api.MapGroup("/platform/branches/{branchId:guid}/devices");
  g.MapGet("",(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,"iam","admin",ct);if(scope is null)return Results.Forbid();
   return await tx.ExecuteAsync(scope,async(w,t)=>{
    var json=await w.Db.Database.SqlQuery<string>($"""
     SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM
     (SELECT device_id AS "deviceId",terminal_id AS "terminalId",actor_id AS "actorId",label,issued_at AS "issuedAt",pair_expires_at AS "pairExpiresAt",paired_at AS "pairedAt",revoked_at AS "revokedAt" FROM platform_device WHERE branch_id={branchId} ORDER BY issued_at DESC LIMIT 200) q
     """).SingleAsync(t);
    return Results.Json(JsonSerializer.Deserialize<JsonElement>(json));
   },ct);
  }));
  g.MapPost("/issue",(Guid branchId,Issue c,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,"iam","admin",ct);if(scope is null)return Results.Forbid();
   if(c.DeviceId==Guid.Empty||c.TerminalId==Guid.Empty||c.ActorId==Guid.Empty||string.IsNullOrWhiteSpace(c.Label)||c.Label.Trim().Length>100)return Results.BadRequest();
   return await tx.ExecuteAsync(scope,async(w,t)=>{
    var allowed=await w.Db.Database.SqlQuery<bool>($"""
     SELECT EXISTS(SELECT 1 FROM sales_register r JOIN branch_members m ON m."BranchId"=r.branch_id AND m."ActorId"={c.ActorId} AND m."Enabled"
      JOIN named_users u ON u."Id"=m."ActorId"
      WHERE r.branch_id={branchId} AND r.terminal_id={c.TerminalId} AND r.enabled AND NOT EXISTS(SELECT 1 FROM sales_shift s WHERE s.branch_id=r.branch_id AND s.terminal_id=r.terminal_id AND s.state<>'Closed' AND s.cashier_id<>{c.ActorId})) AS "Value"
     """).SingleAsync(t);
    if(!allowed||!await IamPolicy.HasGrantAsync(w.Db,c.ActorId,branchId,"platform","device.pair",t))return Results.Forbid();
    var code=SessionTokens.Generate();var digest=SessionTokens.Digest(code);var expires=DateTimeOffset.UtcNow.AddMinutes(5);
    await w.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_device(branch_id,device_id,terminal_id,actor_id,label,credential_digest,issued_by,issued_at,pair_expires_at) VALUES({branchId},{c.DeviceId},{c.TerminalId},{c.ActorId},{c.Label.Trim()},{digest},{scope.ActorId},now(),{expires})",t);
    w.AppendAudit("device",c.DeviceId.ToString("D"),"Owner issued one-time pairing","device.issue");
    return Results.Ok(new{c.DeviceId,pairingCode=code,expiresAt=expires});
   },ct);
  }));
  g.MapPost("/pair",(Guid branchId,Pair c,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,"platform","device.pair",ct);if(scope is null)return Results.Forbid();
   if(c.DeviceId==Guid.Empty||!ValidToken(c.Code))return Results.BadRequest();
   var token=SessionTokens.Generate();
   var paired=await tx.ExecuteAsync(scope,async(w,t)=>{
    var count=await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE platform_device SET credential_digest={SessionTokens.Digest(token)},paired_at=now(),paired_session_id={scope.SessionId} WHERE branch_id={branchId} AND device_id={c.DeviceId} AND actor_id={scope.ActorId} AND credential_digest={SessionTokens.Digest(c.Code)} AND paired_at IS NULL AND revoked_at IS NULL AND pair_expires_at>now()",t);
    if(count!=1)return false;
    w.AppendAudit("device",c.DeviceId.ToString("D"),"Named operator paired terminal","device.pair");return true;
   },ct);
   if(!paired)return Results.Forbid();
   h.Response.Cookies.Append(CookieName,token,new CookieOptions{HttpOnly=true,Secure=true,SameSite=SameSiteMode.Strict,Path="/",IsEssential=true,MaxAge=TimeSpan.FromDays(30)});
   return Results.NoContent();
  }));
  g.MapPost("/{deviceId:guid}/revoke",(Guid branchId,Guid deviceId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,"iam","admin",ct);if(scope is null)return Results.Forbid();
   return await tx.ExecuteAsync(scope,async(w,t)=>{
    var n=await w.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE platform_device SET revoked_at=now(),revoked_by={scope.ActorId} WHERE branch_id={branchId} AND device_id={deviceId} AND revoked_at IS NULL",t);
    if(n!=1)return Results.Conflict(new{code="device_conflict"});
    w.AppendAudit("device",deviceId.ToString("D"),"Owner revoked terminal credential","device.revoke");
    return Results.NoContent();
   },ct);
  }));
  g.MapGet("/current",(Guid branchId,HttpContext h,IBranchAccess a,CafeDbContext db,IConfiguration cfg,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,"platform","device.pair",ct);if(scope is null)return Results.Forbid();
   var terminal=await ResolveAsync(h,db,cfg,scope,ct);
   var deviceId=h.RequestServices.GetRequiredService<DeviceFence>().DeviceId;
   return terminal is Guid value?Results.Ok(new{terminalId=value,deviceId}):Results.Forbid();
  }));
 }
}
