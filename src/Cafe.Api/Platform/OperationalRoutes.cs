using System.Text.Json;
using Cafe.Api.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Cafe.Api.Platform;

public static class OperationalRoutes
{
#if CAFE_OPERATIONAL_BUSINESS
 private sealed record GrantPair(string Feature,string Action);
 private sealed record Rule(string Method,string Path,bool Admitted,string? Feature,string? Action,string? Scope,GrantPair[]? AlsoAllow);
 private static readonly Lazy<IReadOnlyDictionary<string,Rule>> Rules=new(Load);
 private static string Key(string method,string path)=>method+" "+path.TrimEnd('/');
 private static IReadOnlyDictionary<string,Rule> Load()
 {
  using var stream=typeof(OperationalRoutes).Assembly.GetManifestResourceStream("Cafe.OperationalRoutes.json")
   ??throw new InvalidOperationException("Operational route policy missing.");
  using var doc=JsonDocument.Parse(stream);
  if(doc.RootElement.GetProperty("schemaVersion").GetInt32()!=1)throw new InvalidOperationException("Unknown operational route policy version.");
  var result=new Dictionary<string,Rule>(StringComparer.Ordinal);
  foreach(var entry in doc.RootElement.GetProperty("routes").EnumerateArray())
  {
   var method=entry.GetProperty("method").GetString()??"";
   var path=entry.GetProperty("path").GetString()??"";
   var admitted=entry.GetProperty("admitted").GetBoolean();
   var business=path.StartsWith("/api/v1/business/branches/{branchId:guid}/",StringComparison.Ordinal);
   var feature=entry.TryGetProperty("feature",out var f)?f.GetString():null;
   var action=entry.TryGetProperty("action",out var a)?a.GetString():null;
   var scope=entry.TryGetProperty("scope",out var s)?s.GetString():null;
   GrantPair[]? alsoAllow=null;
   if(entry.TryGetProperty("alsoAllow",out var aa))
   {
    alsoAllow=aa.EnumerateArray().Select(x=>new GrantPair(x.GetProperty("feature").GetString()??"",x.GetProperty("action").GetString()??"")).ToArray();
    if(alsoAllow.Any(x=>string.IsNullOrWhiteSpace(x.Feature)||string.IsNullOrWhiteSpace(x.Action)))
     throw new InvalidOperationException("Invalid alsoAllow entry: "+method+" "+path);
   }
   if(method is not ("GET" or "POST" or "PUT" or "DELETE")||!path.StartsWith('/')||path.Contains("qualification",StringComparison.OrdinalIgnoreCase)||
      (business&&admitted&&(string.IsNullOrWhiteSpace(feature)||string.IsNullOrWhiteSpace(action)||scope is not ("named" or "owner" or "paired-terminal" or "named-kitchen" or "named-independent-manager")))||
      (business&&!admitted&&(feature is not null||action is not null||scope is not null||alsoAllow is not null)))
    throw new InvalidOperationException("Invalid operational route policy entry: "+method+" "+path);
   if(!result.TryAdd(Key(method,path),new(method,path,admitted,feature,action,scope,alsoAllow)))
    throw new InvalidOperationException("Duplicate operational route policy entry: "+method+" "+path);
  }
  return result;
 }
#endif

 public static void Verify(WebApplication app)
 {
#if CAFE_OPERATIONAL_BUSINESS
  var routes=((IEndpointRouteBuilder)app).DataSources.SelectMany(source=>source.Endpoints).OfType<RouteEndpoint>();
  var actual=routes.SelectMany(endpoint=>(endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods??[])
   .Select(method=>Key(method,endpoint.RoutePattern.RawText??""))).ToHashSet(StringComparer.Ordinal);
  var expected=Rules.Value.Keys.ToHashSet(StringComparer.Ordinal);
  if(!actual.SetEquals(expected))throw new InvalidOperationException("Operational route map differs from policy: extra "+string.Join(",",actual.Except(expected))+"; missing "+string.Join(",",expected.Except(actual)));
  foreach(var endpoint in routes.Where(e=>e.RoutePattern.RawText?.StartsWith("/api/v1/business/",StringComparison.Ordinal)==true))
   if(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count==0)
    throw new InvalidOperationException("Operational business route lacks authentication: "+endpoint.RoutePattern.RawText);
#else
  throw new InvalidOperationException("Operational route verifier requires the operational binary.");
#endif
 }

 public static void Use(WebApplication app)
 {
#if CAFE_OPERATIONAL_BUSINESS
  app.Use(async(context,next)=>{
   if(!context.Request.Path.StartsWithSegments("/api/v1/business")){await next();return;}
   var endpoint=context.GetEndpoint() as RouteEndpoint;
   var path=endpoint?.RoutePattern.RawText;
   if(path is null||!Rules.Value.TryGetValue(Key(context.Request.Method,path),out var rule)||!rule.Admitted)
   {context.Response.StatusCode=404;return;}
   if(!Guid.TryParse(context.User.FindFirst("session_id")?.Value,out var session))
   {context.Response.StatusCode=401;return;}
   if(!Guid.TryParse(context.Request.RouteValues["branchId"]?.ToString(),out var branch))
   {context.Response.StatusCode=404;return;}
   var access=context.RequestServices.GetRequiredService<IBranchAccess>();
   var scope=await access.RequireAsync(session,branch,rule.Feature!,rule.Action!,context.RequestAborted);
   if(scope is null&&rule.AlsoAllow is not null)
   {
    foreach(var alt in rule.AlsoAllow)
    {
     scope=await access.RequireAsync(session,branch,alt.Feature,alt.Action,context.RequestAborted);
     if(scope is not null)break;
    }
   }
   if(scope is null){context.Response.StatusCode=403;return;}
   if(rule.Scope=="owner")
   {
    var db=context.RequestServices.GetRequiredService<CafeDbContext>();
    if(!await db.Users.AnyAsync(u=>u.Id==scope.ActorId&&u.IsOwner,context.RequestAborted))
    {context.Response.StatusCode=403;return;}
   }
   if(rule.Scope=="paired-terminal")
   {
    var db=context.RequestServices.GetRequiredService<CafeDbContext>();
    var terminal=await DeviceCustody.ResolveAsync(context,db,context.RequestServices.GetRequiredService<IConfiguration>(),scope,context.RequestAborted);
    if(terminal is null){context.Response.StatusCode=403;return;}
   }
   await next();
  });
#endif
 }
}
