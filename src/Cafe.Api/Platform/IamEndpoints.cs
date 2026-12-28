using System.Security.Claims;
using System.Text.RegularExpressions;
using Cafe.Api.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public sealed record LoginRequest(string Username,string Password);
public sealed record SessionDto(Guid ActorId,string Username,string DisplayName,DateTimeOffset ExpiresAt);
public sealed record CreateUserRequest(string Username,string DisplayName,string Password,Guid RoleId);
public sealed record RoleRequest(string Name,PermissionDto[] Permissions);
public sealed record AssignRoleRequest(Guid RoleId);
public sealed record FeatureRequest(bool Enabled);
public static class IamEndpoints
{
 public const string CookieName="__Host-cafe-session";
 private static readonly PasswordHasher<NamedUser> Hasher=new();
 private static readonly NamedUser Dummy=new(Guid.Empty,"dummy","dummy","",false);
 private static readonly string DummyHash=Hasher.HashPassword(Dummy,SessionTokens.Generate());
 private static string Normalize(string? value)=>(value??"").Trim().ToLowerInvariant();
 private static bool ValidUsername(string? value)=>Regex.IsMatch(Normalize(value),"^[a-z0-9][a-z0-9._-]{2,63}$");
 private static bool ValidPassword(string? p)=>p is {Length:>=14 and <=128};
 private static bool ValidName(string? n)=>!string.IsNullOrWhiteSpace(n)&&n.Length<=100;
 private static Guid Actor(HttpContext c)=>Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
 private static Guid SessionId(HttpContext c)=>Guid.Parse(c.User.FindFirstValue("session_id")!);
 private static CookieOptions Cookie(DateTimeOffset? expires=null)=>new(){HttpOnly=true,Secure=true,SameSite=SameSiteMode.Strict,Path="/",Expires=expires,IsEssential=true};
 public static async Task BootstrapAsync(CafeDbContext db,IConfiguration config,CancellationToken ct)
 {
  var username=config["CAFE_BOOTSTRAP_USERNAME"]; var password=config["CAFE_BOOTSTRAP_PASSWORD"]; var display=config["CAFE_BOOTSTRAP_DISPLAY_NAME"]; var branchName=config["CAFE_BOOTSTRAP_BRANCH"];
  if(!ValidUsername(username)||!ValidPassword(password)||!ValidName(display)||!ValidName(branchName)) throw new InvalidOperationException("Valid bootstrap environment required");
  await using var tx=await db.Database.BeginTransactionAsync(ct);
  await HistoricalAuthorityFence.AcquireAsync(db,ct);
  await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(730401)",ct);
  if(await db.Users.AnyAsync(ct)) throw new InvalidOperationException("Bootstrap already completed");
  var actor=Guid.NewGuid();var branch=Guid.NewGuid();var owner=new NamedUser(actor,Normalize(username),display!,"",true);
  db.Users.Add(owner with{PasswordHash=Hasher.HashPassword(owner,password!)});
  db.Branches.Add(new(branch));db.BranchProfiles.Add(new(branch,branchName!));db.Members.Add(new(branch,actor,true));
  db.Features.AddRange(new BranchFeature(branch,"iam",true),new BranchFeature(branch,"platform",true));
  db.Audits.Add(new(Guid.NewGuid(),actor,branch,"iam","bootstrap","user",actor.ToString(),"Initial owner","bootstrap",DateTimeOffset.UtcNow));
  await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
 }
 private static async Task<IResult> Login(LoginRequest request,HttpContext c,CafeDbContext db,CancellationToken ct)
 {
  if(!ValidUsername(request.Username)||request.Password is null||request.Password.Length>128) return Results.Unauthorized();
  var u=await db.Users.AsNoTracking().SingleOrDefaultAsync(x=>x.Username==Normalize(request.Username),ct);
  var verified=Hasher.VerifyHashedPassword(u??Dummy,u?.PasswordHash??DummyHash,request.Password);
  if(u is null||verified==PasswordVerificationResult.Failed) return Results.Unauthorized();
  var token=SessionTokens.Generate();var expires=DateTimeOffset.UtcNow.AddHours(8);
  var sessionId=Guid.NewGuid();
  db.Sessions.Add(new(sessionId,u.Id,SessionTokens.Digest(token),expires,false));
  var branches=await db.Members.Where(m=>m.ActorId==u.Id&&m.Enabled).Select(m=>m.BranchId).ToListAsync(ct);
  foreach(var branch in branches)db.Audits.Add(new(Guid.NewGuid(),u.Id,branch,"iam","login","session",sessionId.ToString(),"Named login",c.TraceIdentifier,DateTimeOffset.UtcNow));
  await db.SaveChangesAsync(ct);
  c.Response.Cookies.Append(CookieName,token,Cookie(expires));
  return Results.Ok(new SessionDto(u.Id,u.Username,u.DisplayName,expires));
 }
 private static async Task<IResult> Current(HttpContext c,CafeDbContext db,CancellationToken ct)
 {
  var session=await db.Sessions.AsNoTracking().SingleOrDefaultAsync(s=>s.Id==SessionId(c)&&!s.Revoked&&s.ExpiresAt>DateTimeOffset.UtcNow,ct);
  if(session is null)return Results.Unauthorized();
  var u=await db.Users.AsNoTracking().SingleAsync(x=>x.Id==session.ActorId,ct);
  return Results.Ok(new SessionDto(u.Id,u.Username,u.DisplayName,session.ExpiresAt));
 }
 private static async Task<IResult> Logout(HttpContext c,CafeDbContext db,CancellationToken ct,bool all)
 {
  var actor=Actor(c);var session=SessionId(c);
  await using var tx=await db.Database.BeginTransactionAsync(ct);
  await HistoricalAuthorityFence.AcquireAsync(db,ct);
  await db.Sessions.Where(s=>s.ActorId==actor&&(all||s.Id==session)).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Revoked,true),ct);
  var branches=await db.Members.Where(m=>m.ActorId==actor&&m.Enabled).Select(m=>m.BranchId).ToListAsync(ct);
  foreach(var branch in branches)db.Audits.Add(new(Guid.NewGuid(),actor,branch,"iam",all?"revoke-all":"logout","session",session.ToString(),"Session revocation",c.TraceIdentifier,DateTimeOffset.UtcNow));
  await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
  c.Response.Cookies.Delete(CookieName,Cookie());return Results.NoContent();
 }
 private static async Task<bool> Member(CafeDbContext db,HttpContext c,Guid branch,CancellationToken ct)=>
  await db.Members.AnyAsync(m=>m.BranchId==branch&&m.ActorId==Actor(c)&&m.Enabled,ct);
 private static async Task<bool> Owner(CafeDbContext db,HttpContext c,Guid branch,CancellationToken ct)=>
  await new BranchAccess(db).RequireAsync(SessionId(c),branch,"iam","admin",ct) is not null;
 private static async Task<IResult> AdminWrite(CafeDbContext db,HttpContext c,Guid branch,string action,string resource,Func<Task<IResult?>> change,CancellationToken ct)
 {
  if(!await Owner(db,c,branch,ct)) return Results.Forbid();
  await using var tx=await db.Database.BeginTransactionAsync(ct);
  await HistoricalAuthorityFence.AcquireAsync(db,ct);
  await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(730402, hashtext({branch.ToString()}))",ct);
  if(!await db.Branches.AnyAsync(b=>b.Id==branch,ct)||!await Owner(db,c,branch,ct)) return Results.Forbid();
  var error=await change();if(error is not null)return error;
  db.Audits.Add(new(Guid.NewGuid(),Actor(c),branch,"iam",action,"iam",resource,"Owner administration",c.TraceIdentifier,DateTimeOffset.UtcNow));
  await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Results.NoContent();
 }
 public static void Map(WebApplication app,RouteGroupBuilder api)
 {
  app.MapGet("/api/v1/auth/csrf",(HttpContext c,IAntiforgery a)=>{c.Response.Headers.CacheControl="no-store";return Results.Ok(new{token=a.GetAndStoreTokens(c).RequestToken});});
  app.MapPost("/api/v1/auth/login",Login).RequireRateLimiting("login");
  api.MapGet("/auth/session",Current);
  api.MapPost("/auth/logout",(HttpContext c,CafeDbContext db,CancellationToken ct)=>Logout(c,db,ct,false));
  api.MapPost("/auth/revoke-all",(HttpContext c,CafeDbContext db,CancellationToken ct)=>Logout(c,db,ct,true));
  api.MapGet("/platform/branches",async(HttpContext c,CafeDbContext db,CancellationToken ct)=>{
   var actor=Actor(c);var owner=await db.Users.Where(u=>u.Id==actor).Select(u=>u.IsOwner).SingleAsync(ct);
   return Results.Ok(await (from m in db.Members join b in db.BranchProfiles on m.BranchId equals b.BranchId where m.ActorId==actor&&m.Enabled select new{branchId=b.BranchId,b.Name,isOwner=owner}).ToListAsync(ct));
  });
  api.MapGet("/platform/branches/{branchId:guid}/permissions",async(Guid branchId,HttpContext c,CafeDbContext db,CancellationToken ct)=>{
   if(!await Member(db,c,branchId,ct))return Results.Forbid();
   var features=await IamPolicy.FeatureList(db,branchId,ct);var grants=new List<PermissionDto>();
   foreach(var p in IamPolicy.Catalog)if(await new BranchAccess(db).RequireAsync(SessionId(c),branchId,p.Feature,p.Action,ct)is not null)grants.Add(p);
   return Results.Ok(new{branchId,features,permissions=grants});
  });
  var admin=api.MapGroup("/platform/branches/{branchId:guid}/iam");
  admin.MapGet("",async(Guid branchId,HttpContext c,CafeDbContext db,CancellationToken ct)=>{
   if(!await Owner(db,c,branchId,ct))return Results.Forbid();
   var roles=await db.Roles.Where(r=>r.BranchId==branchId).ToListAsync(ct);var permissions=await db.RolePermissions.Where(p=>p.BranchId==branchId).ToListAsync(ct);
   var members=await (from m in db.Members join u in db.Users on m.ActorId equals u.Id where m.BranchId==branchId&&m.Enabled select new{actorId=u.Id,u.Username,u.DisplayName,u.IsOwner,roleId=db.RoleAssignments.Where(a=>a.BranchId==branchId&&a.ActorId==u.Id).Select(a=>(Guid?)a.RoleId).FirstOrDefault()}).ToListAsync(ct);
   return Results.Ok(new{roles=roles.Select(r=>new{r.RoleId,r.Name,permissions=permissions.Where(p=>p.RoleId==r.RoleId).Select(p=>new PermissionDto(p.Feature,p.Action))}),members,permissionCatalog=IamPolicy.Catalog.Where(p=>p.Feature!="iam"),features=await IamPolicy.FeatureList(db,branchId,ct)});
  });
  admin.MapPut("/roles/{roleId:guid}",(Guid branchId,Guid roleId,RoleRequest req,HttpContext c,CafeDbContext db,CancellationToken ct)=>AdminWrite(db,c,branchId,"role.change",roleId.ToString(),async()=>{
   if(roleId==Guid.Empty||!ValidName(req.Name)||req.Permissions is null||req.Permissions.Any(p=>p is null||p.Feature=="iam"||!IamPolicy.Catalog.Contains(p))||req.Permissions.Distinct().Count()!=req.Permissions.Length)return Results.BadRequest();
   if(await db.Roles.AnyAsync(r=>r.BranchId==branchId&&r.RoleId!=roleId&&r.Name==req.Name,ct))return Results.Conflict();
   var role=await db.Roles.SingleOrDefaultAsync(r=>r.BranchId==branchId&&r.RoleId==roleId,ct);
   if(role is null)db.Roles.Add(new(branchId,roleId,req.Name));else db.Entry(role).CurrentValues.SetValues(role with{Name=req.Name});
   await db.RolePermissions.Where(p=>p.BranchId==branchId&&p.RoleId==roleId).ExecuteDeleteAsync(ct);
   db.RolePermissions.AddRange(req.Permissions.Select(p=>new RolePermission(branchId,roleId,p.Feature,p.Action)));return null;
  },ct));
  admin.MapPost("/users",(Guid branchId,CreateUserRequest req,HttpContext c,CafeDbContext db,CancellationToken ct)=>AdminWrite(db,c,branchId,"user.create",Normalize(req.Username),async()=>{
   if(!ValidUsername(req.Username)||!ValidName(req.DisplayName)||!ValidPassword(req.Password)||!await db.Roles.AnyAsync(r=>r.BranchId==branchId&&r.RoleId==req.RoleId,ct))return Results.BadRequest();
   if(await db.Users.AnyAsync(u=>u.Username==Normalize(req.Username),ct))return Results.Conflict();
   var user=new NamedUser(Guid.NewGuid(),Normalize(req.Username),req.DisplayName,"",false);
   db.Users.Add(user with{PasswordHash=Hasher.HashPassword(user,req.Password)});db.Members.Add(new(branchId,user.Id,true));db.RoleAssignments.Add(new(branchId,user.Id,req.RoleId));return null;
  },ct));
  admin.MapPut("/members/{actorId:guid}/role",(Guid branchId,Guid actorId,AssignRoleRequest req,HttpContext c,CafeDbContext db,CancellationToken ct)=>AdminWrite(db,c,branchId,"role.assign",actorId.ToString(),async()=>{
   if(!await db.Roles.AnyAsync(r=>r.BranchId==branchId&&r.RoleId==req.RoleId,ct))return Results.BadRequest();
   var a=await db.RoleAssignments.SingleOrDefaultAsync(a=>a.BranchId==branchId&&a.ActorId==actorId,ct);
   if(a is null||await db.Users.AnyAsync(u=>u.Id==actorId&&u.IsOwner,ct))return Results.Forbid();
   db.Entry(a).CurrentValues.SetValues(a with{RoleId=req.RoleId});return null;
  },ct));
  admin.MapPut("/features/{feature}",(Guid branchId,string feature,FeatureRequest req,HttpContext c,CafeDbContext db,CancellationToken ct)=>AdminWrite(db,c,branchId,"feature.change",feature,async()=>{
   if(feature=="iam"||!IamPolicy.Available(feature))return Results.Conflict(new{code="feature_unavailable_or_required"});
   var row=await db.Features.SingleOrDefaultAsync(f=>f.BranchId==branchId&&f.Feature==feature,ct);
   if(row is null)db.Features.Add(new(branchId,feature,req.Enabled));else db.Entry(row).CurrentValues.SetValues(row with{Enabled=req.Enabled});return null;
  },ct));
 }
}
