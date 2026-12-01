using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
namespace Cafe.Api.Platform;
public static class OperationalStage
{
 public static void Configure(WebApplicationBuilder builder,string connection,string[] args)
 {
#if CAFE_OPERATIONAL_STAGING
  var c=new NpgsqlConnectionStringBuilder(connection);
  if(!builder.Environment.IsEnvironment("OperationalStaging")||builder.Configuration["CAFE_OPERATIONAL_STAGING_ACK"]!="synthetic-only"||c.Host is not ("127.0.0.1" or "localhost")||c.Database!="cafe_beta_stage"||c.Username!="cafe_beta_stage_runtime"||string.IsNullOrWhiteSpace(c.Password)||args.Contains("--migrate")||args.Contains("--bootstrap-owner")||builder.Configuration["CAFE_HOST_MODE"]!=null||builder.Configuration["CAFE_QUALIFICATION_TERMINAL"]!=null||builder.Configuration["CAFE_BOOTSTRAP_USERNAME"]!=null)
   throw new InvalidOperationException("Operational staging requires separate loopback nonowner synthetic database; no maintenance or qualification mode.");
  if(string.IsNullOrWhiteSpace(builder.Configuration["Kestrel:Certificates:Default:Path"]))throw new InvalidOperationException("Staging HTTPS certificate required");
  builder.WebHost.UseUrls("https://localhost:5443");
#else
  if(builder.Environment.IsEnvironment("OperationalStaging")||builder.Configuration["CAFE_OPERATIONAL_STAGING_ACK"]!=null)throw new InvalidOperationException("Ordinary/qualification binary cannot run operational staging.");
#endif
 }
 public static void Use(WebApplication app)
 {
#if CAFE_OPERATIONAL_STAGING
  app.Use(async(context,next)=>{
   if(context.Connection.RemoteIpAddress is not {} ip||!System.Net.IPAddress.IsLoopback(ip)||!context.Request.IsHttps||!string.Equals(context.Request.Host.Value,"localhost:5443",StringComparison.OrdinalIgnoreCase))
   {context.Response.StatusCode=403;return;}
   await next();
  });
#endif
 }
#if CAFE_OPERATIONAL_STAGING
 public static async Task VerifyAsync(WebApplication app)
 {
  await using var scope=app.Services.CreateAsyncScope();
  var db=scope.ServiceProvider.GetRequiredService<CafeDbContext>();
  var safe=await db.Database.SqlQuery<bool>($"""
   SELECT (current_user='cafe_beta_stage_runtime' AND session_user=current_user AND current_database()='cafe_beta_stage'
   AND EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolcanlogin AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls)
   AND NOT EXISTS(SELECT 1 FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname=current_user))
   AND NOT has_database_privilege(current_user,current_database(),'CREATE') AND NOT has_database_privilege(current_user,current_database(),'TEMP')
   AND NOT EXISTS(SELECT 1 FROM pg_namespace n WHERE n.nspname NOT LIKE 'pg_%' AND n.nspname<>'information_schema' AND has_schema_privilege(current_user,n.oid,'CREATE'))
   AND NOT EXISTS(SELECT 1 FROM pg_class c WHERE c.relowner=(SELECT oid FROM pg_roles WHERE rolname=current_user))
   AND NOT EXISTS(SELECT 1 FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p') AND (has_table_privilege(current_user,c.oid,'TRUNCATE') OR has_table_privilege(current_user,c.oid,'TRIGGER') OR (c.relname<>'role_permissions' AND has_table_privilege(current_user,c.oid,'DELETE'))))
   AND to_regclass('public.platform_historical_fence') IS NULL AND NOT EXISTS(SELECT 1 FROM platform_recovery_hold)
   AND (SELECT count(*) FROM "__EFMigrationsHistory")=25) AS "Value"
   """).SingleAsync();
  if(!safe||!await SchemaReadiness.IsReadyAsync(db,default))throw new InvalidOperationException("Operational staging privilege/schema/recovery gate refused startup.");
 }
 public static void Map(RouteGroupBuilder api)
 {
  var sales=api.MapGroup("/business/branches/{branchId:guid}/sales").RequireAuthorization();
  OperatorProjections.MapFirstSlice(sales);
  CartProjections.MapFirstSlice(sales);
  QualificationRoutes.MapFirstSliceCommands(sales);
 }
 public static void VerifyRoutes(WebApplication app)
 {
  using var stream=typeof(OperationalStage).Assembly.GetManifestResourceStream("Cafe.OperationalAllowlist.json")??throw new InvalidOperationException("Allowlist absent");
  using var doc=JsonDocument.Parse(stream);
  var expected=doc.RootElement.GetProperty("routes").EnumerateArray().Select(r=>r.GetProperty("method").GetString()+" "+r.GetProperty("path").GetString()).Order().ToArray();
  var actual=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Where(e=>e.RoutePattern.RawText?.StartsWith("/api/v1/business/")==true).SelectMany(e=>(e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods??[]).Select(m=>m+" "+e.RoutePattern.RawText)).Order().ToArray();
  if(!expected.SequenceEqual(actual)||((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Any(e=>e.RoutePattern.RawText?.StartsWith("/api/v1/qualification")==true))throw new InvalidOperationException("Operational staging endpoint allowlist mismatch.");
 }
#endif
}
