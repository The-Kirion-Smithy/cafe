using System.Data;
using System.Security.Cryptography;
using System.Text;
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;

public sealed class BranchAccess(CafeDbContext db) : IBranchAccess
{
 public async Task<BranchScope?> RequireAsync(Guid sessionId, Guid branchId, string feature, string action, CancellationToken ct)
 {
  var now = DateTimeOffset.UtcNow;
  var session = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sessionId && !s.Revoked && s.ExpiresAt > now, ct);
  if (session is null) return null;
  if (!await db.Members.AnyAsync(m => m.BranchId == branchId && m.ActorId == session.ActorId && m.Enabled, ct)) return null;
  if (!await db.Features.AnyAsync(f => f.BranchId == branchId && f.Feature == feature && f.Enabled, ct)) return null;
  if (!await IamPolicy.HasGrantAsync(db,session.ActorId,branchId,feature,action,ct)) return null;
  return new(session.ActorId, sessionId, branchId, feature, action);
 }
}
public sealed class PlatformTransactions(CafeDbContext db, IBranchAccess access, ApprovalContext? approval=null, DeviceFence? device=null, DeliveryEligibility? delivery=null) : IPlatformTransactions
{
 public Task<MutationOutcome> ExecuteMutationAsync(BranchScope scope, MutationIdentity identity, Func<PlatformWork,CancellationToken,Task<string>> operation, CancellationToken ct)
 {
  if (string.IsNullOrWhiteSpace(identity.Operation) || identity.Operation.Length > 100 || string.IsNullOrWhiteSpace(identity.Key) || identity.Key.Length > 128 || identity.SourceId == Guid.Empty || string.IsNullOrWhiteSpace(identity.Resource) || identity.Resource.Length > 200 || identity.Digest.Length != 64 || !identity.Digest.All(Uri.IsHexDigit))
   throw new ArgumentException("Invalid mutation identity");
  var op = scope.Feature + "." + scope.Action + "." + identity.Operation;
  var recovery=scope.Feature=="sales" && scope.Action is ("delivery-custody-review" or "delivery-custody-approve" or "delivery-custody-resolve" or "drawer-recovery-review");
  var dedicated=HistoricalAuthorityFence.Dedicated(scope);
  if((recovery||dedicated) && (identity.RecoveryCommandJson is null || SessionTokens.Digest(identity.RecoveryCommandJson)!=identity.Digest))
   throw new ArgumentException("Canonical recovery command required");
  return ExecuteAsync(scope,async(w,token)=>{
   var installed=await HistoricalAuthorityFence.InstalledAsync(db,token);
   var capture=installed && scope.Feature=="sales" && scope.Action=="drawer-operation-intent";
   if(installed && scope.Feature=="sales" && scope.Action=="drawer-recovery-review" && Guid.TryParse(identity.Resource,out var drawerOperation) && await db.Database.SqlQuery<bool>($"SELECT public.historical_has_mapping({scope.BranchId},{scope.ActorId},{scope.SessionId},{drawerOperation}) AS \"Value\"").SingleAsync(token)){await HistoricalAuthorityFence.RequireNamedAsync(db,scope,token);await DeviceFence.RequireHistoricalAsync(device,db,scope,null,token);}
   if((capture||dedicated)&&identity.Operation!=scope.Action)throw new ArgumentException("Exact historical mutation classification required");
   var matches = await db.Receipts.AsNoTracking().Where(r=>r.BranchId==scope.BranchId && r.Operation==op && (r.Key==identity.Key || r.SourceId==identity.SourceId)).ToListAsync(token);
   if(matches.Count>1) throw new MutationConflictException();
   if(matches.Count==1)
   {
    var prior=matches[0];
    if(prior.Key!=identity.Key || prior.ActorId!=scope.ActorId || prior.Resource!=identity.Resource || prior.SourceId!=identity.SourceId || prior.Digest!=identity.Digest) throw new MutationConflictException();
    if(scope.Feature=="documents")
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
     await PeopleDocuments.RequireEligibleReplay(w,identity,prior,token);
#else
     throw new UnauthorizedAccessException();
#endif
    }
    if(recovery && !await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM platform_recovery_proof WHERE branch_id={scope.BranchId} AND action={scope.Action} AND source_id={identity.SourceId} AND actor_id={scope.ActorId} AND command_json={identity.RecoveryCommandJson} AND command_digest={identity.Digest} AND result_json={prior.Result}) AS \"Value\"").SingleAsync(token))
     throw new UnauthorizedAccessException("Historical recovery receipt not eligible for replay");
    if(capture)
    {
     var replayClass=await db.Database.SqlQuery<int>($"SELECT public.historical_capture_replay({scope.BranchId},{scope.ActorId},{scope.SessionId},{identity.SourceId},{identity.Resource},{identity.Key},{identity.RecoveryCommandJson},{identity.Digest},{prior.Result}) AS \"Value\"").SingleAsync(token);
     if(replayClass is not (1 or 2))throw new UnauthorizedAccessException("Original intent receipt not eligible for replay");
     if(replayClass==2)await DeviceFence.RequireHistoricalAsync(device,db,scope,DeviceFence.IntentTerminal(identity.RecoveryCommandJson),token);
    }
    if(dedicated && !await db.Database.SqlQuery<bool>($"SELECT public.historical_replay({scope.BranchId},{scope.Action},{identity.SourceId},{scope.ActorId},{scope.SessionId},{identity.Resource},{identity.Key},{identity.RecoveryCommandJson},{identity.Digest},{prior.Result}) AS \"Value\"").SingleAsync(token))
     throw new UnauthorizedAccessException("Dedicated historical receipt not eligible for replay");
    return new MutationOutcome(prior.Result,true);
   }
   if(capture && (identity.RecoveryCommandJson is null || SessionTokens.Digest(identity.RecoveryCommandJson)!=identity.Digest))
    throw new ArgumentException("Exact original intent command required for new capture");
   if(capture)await DeviceFence.RequireHistoricalAsync(device,db,scope,DeviceFence.IntentTerminal(identity.RecoveryCommandJson),token);
   var result=await operation(w,token);
   if(approval is not null)await approval.RecordAsync(w,token);
   using var validated=System.Text.Json.JsonDocument.Parse(result);
   if(recovery)
   {
    if(w.RecoveryEvidenceJson is null)throw new InvalidOperationException("Recovery evidence binding required");
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO platform_recovery_proof(branch_id,action,source_id,actor_id,session_id,resource,key,command_json,command_digest,evidence_json,intent_json,result_json) VALUES({scope.BranchId},{scope.Action},{identity.SourceId},{scope.ActorId},{scope.SessionId},{identity.Resource},{identity.Key},{identity.RecoveryCommandJson},{identity.Digest},{w.RecoveryEvidenceJson},{w.RecoveryIntentJson},{result})",token);
   }
   if(capture||dedicated)
    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT public.historical_bind_receipt({scope.BranchId},{scope.Action},{identity.SourceId},{scope.ActorId},{scope.SessionId},{identity.Resource},{identity.Key},{identity.RecoveryCommandJson},{identity.Digest},{result})",token);
   db.Receipts.Add(new(scope.BranchId,op,identity.Key,identity.Digest,result,scope.ActorId,identity.Resource,identity.SourceId));
   w.AppendAudit("mutation",identity.Resource,identity.Digest,identity.Key);
   return new MutationOutcome(result,false);
  },ct);
 }
 public async Task<T> ExecuteAsync<T>(BranchScope scope, Func<PlatformWork,CancellationToken,Task<T>> operation, CancellationToken ct)
 {
  if (db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges()) throw new InvalidOperationException("Dirty or nested transaction");
  await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
  try
  {
   var historicalSchema=await HistoricalAuthorityFence.AcquireAsync(db,ct);
   if(HistoricalAuthorityFence.Dedicated(scope)&&!historicalSchema)throw new UnauthorizedAccessException("Historical accounting schema unavailable");
   // Row lock is held through commit. A concurrent serializable snapshot may abort; retry only with fresh context and same identity.
   var locked = await db.Database.SqlQuery<Guid>($"SELECT \"Id\" AS \"Value\" FROM branches WHERE \"Id\" = {scope.BranchId} FOR UPDATE").ToListAsync(ct);
   if (locked.Count != 1) throw new UnauthorizedAccessException();
   var actual = await access.RequireAsync(scope.SessionId,scope.BranchId,scope.Feature,scope.Action,ct);
   if (actual != scope) throw new UnauthorizedAccessException();
   if(HistoricalAuthorityFence.Dedicated(scope)){await HistoricalAuthorityFence.RequireNamedAsync(db,scope,ct);await DeviceFence.RequireHistoricalAsync(device,db,scope,null,ct);}
   // Recheck source-read authority before receipt lookup, including idempotent replay.
   if(scope.Feature=="documents" && await access.RequireAsync(scope.SessionId,scope.BranchId,"erp","procurement_read",ct) is null) throw new UnauthorizedAccessException();
   if(device is not null)await device.RecheckAsync(db,scope,ct);
   if(delivery is not null)await delivery.RecheckAsync(db,scope,ct);
   var result = await operation(new PlatformWork(db,scope),ct);
   await db.SaveChangesAsync(ct);
   // Evaluate deferred recovery lineage before COMMIT, so a refusal rolls back
   // on a still-active transaction and retains the original PostgreSQL error.
   if(HistoricalAuthorityFence.Dedicated(scope) || (scope.Feature=="sales" && (scope.Action is ("delivery-custody-review" or "delivery-custody-approve" or "delivery-custody-resolve" or "drawer-recovery-review") || historicalSchema && scope.Action=="drawer-operation-intent")))
    await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS ALL IMMEDIATE",ct);
   await tx.CommitAsync(ct);
   return result;
  }
  catch { await tx.RollbackAsync(CancellationToken.None); db.ChangeTracker.Clear(); throw; }
 }
}
public static class SessionTokens
{
 public static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
 public static string Generate() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
public sealed class SessionAuthentication(Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions> options, ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder, CafeDbContext db)
 : Microsoft.AspNetCore.Authentication.AuthenticationHandler<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions>(options,logger,encoder)
{
 protected override async Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync()
 {
  var header = Request.Headers.Authorization.ToString();
  var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : Request.Cookies[IamEndpoints.CookieName];
  if (token is null) return Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult();
  if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return Microsoft.AspNetCore.Authentication.AuthenticateResult.Fail("Invalid session");
  var digest = SessionTokens.Digest(token);
  var now = DateTimeOffset.UtcNow;
  var session = await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s => s.TokenDigest == digest && !s.Revoked && s.ExpiresAt > now,Context.RequestAborted);
  if(session is null || !await db.Users.AnyAsync(u=>u.Id==session.ActorId,Context.RequestAborted)) return Microsoft.AspNetCore.Authentication.AuthenticateResult.Fail("Invalid session");
  var claims = new[] {new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier,session.ActorId.ToString()),new System.Security.Claims.Claim("session_id",session.Id.ToString())};
  var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims,Scheme.Name));
  return Microsoft.AspNetCore.Authentication.AuthenticateResult.Success(new Microsoft.AspNetCore.Authentication.AuthenticationTicket(principal,Scheme.Name));
 }
}
