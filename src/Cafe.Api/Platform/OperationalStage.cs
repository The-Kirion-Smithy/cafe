using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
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
  var keys=builder.Configuration["CAFE_STAGE_KEYS"];
  if(string.IsNullOrWhiteSpace(keys)||!Path.IsPathFullyQualified(keys)||!Directory.Exists(keys))throw new InvalidOperationException("Existing absolute staging key directory required");
  builder.Services.AddDataProtection().SetApplicationName("Cafe.Api.OperationalStaging").PersistKeysToFileSystem(new DirectoryInfo(keys));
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
   AND NOT EXISTS(SELECT 1 FROM platform_recovery_event e WHERE NOT EXISTS(SELECT 1 FROM platform_recovery_release r WHERE r.restore_id=e.restore_id AND r.backup_sha256=e.backup_sha256 AND r.reconciliation_sha256=e.reconciliation_sha256 AND r.released_at>=e.restored_at))
   AND (SELECT count(*) FROM "__EFMigrationsHistory")=25) AS "Value"
   """).SingleAsync();
  if(!safe||!await SchemaReadiness.IsReadyAsync(db,default))throw new InvalidOperationException("Operational staging privilege/schema/recovery gate refused startup.");
  using var privilegeStream=typeof(OperationalStage).Assembly.GetManifestResourceStream("Cafe.StagePrivileges.json")??throw new InvalidOperationException("Missing staging privilege manifest");
  using var policy=JsonDocument.Parse(privilegeStream);
  var expected=new HashSet<string>(StringComparer.Ordinal);
  foreach(var table in policy.RootElement.GetProperty("select").EnumerateArray())expected.Add("SELECT:"+table.GetString());
  foreach(var table in policy.RootElement.GetProperty("delete").EnumerateArray())expected.Add("DELETE:"+table.GetString());
  foreach(var action in new[]{"insert","update"})foreach(var table in policy.RootElement.GetProperty(action).EnumerateObject())foreach(var column in table.Value.EnumerateArray())expected.Add(action.ToUpperInvariant()+":"+table.Name+":"+column.GetString());
  var effective=await db.Database.SqlQuery<string>($"""
   SELECT value AS "Value" FROM (
    SELECT 'SELECT:'||c.relname AS value FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_table_privilege(current_user,c.oid,'SELECT')
    UNION ALL SELECT 'DELETE:'||c.relname FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_table_privilege(current_user,c.oid,'DELETE')
    UNION ALL SELECT p.action||':'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped CROSS JOIN (VALUES ('INSERT'),('UPDATE')) p(action) WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_column_privilege(current_user,c.oid,a.attnum,p.action)
    UNION ALL SELECT 'EXTRA_SELECT:'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND NOT has_table_privilege(current_user,c.oid,'SELECT') AND has_column_privilege(current_user,c.oid,a.attnum,'SELECT')
    UNION ALL SELECT 'REFERENCES:'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_column_privilege(current_user,c.oid,a.attnum,'REFERENCES')
    UNION ALL SELECT 'SEQUENCE:'||c.relname FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind='S' AND (has_sequence_privilege(current_user,c.oid,'USAGE') OR has_sequence_privilege(current_user,c.oid,'SELECT') OR has_sequence_privilege(current_user,c.oid,'UPDATE'))
   ) x
   """).ToListAsync();
  if(!expected.SetEquals(effective))throw new InvalidOperationException("Operational staging effective column privileges differ from exact manifest: "+string.Join(",",effective.Except(expected))+"; missing "+string.Join(",",expected.Except(effective)));
  var lockTables=new[]{"branches","erp_account","erp_period","erp_posting_map","erp_recipe_version","erp_journal","erp_stock_movement","erp_receiving_report","branch_members","erp_credit_request","erp_credit_policy","erp_procurement_batch","erp_stock_command","sales_tender_reversal_evidence"};
  var locks=await db.Database.SqlQuery<string>($"SELECT c.relname AS \"Value\" FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid WHERE c.relnamespace='public'::regnamespace AND t.tgname='stage_lock_only' AND t.tgenabled='O' AND t.tgfoid='public.prevent_audit_mutation()'::regprocedure AND t.tgtype=19 AND ((c.relname='erp_period' AND pg_get_expr(t.tgqual,t.tgrelid)='(CURRENT_USER <> ''cafe''::name)') OR (c.relname<>'erp_period' AND t.tgqual IS NULL))").ToListAsync();
  if(!lockTables.ToHashSet().SetEquals(locks))throw new InvalidOperationException("Operational staging lock-only configuration fence absent.");
 }
 public static void Map(RouteGroupBuilder api)
 {
  QualificationRoutes.MapBusiness(api.MapGroup("/business/branches/{branchId:guid}").RequireAuthorization());
 }
 public static void VerifyRoutes(WebApplication app)
 {
  using var stream=typeof(OperationalStage).Assembly.GetManifestResourceStream("Cafe.OperationalAllowlist.json")??throw new InvalidOperationException("Allowlist absent");
  using var doc=JsonDocument.Parse(stream);
  var expected=doc.RootElement.GetProperty("routes").EnumerateArray().Concat(doc.RootElement.GetProperty("platformRoutes").EnumerateArray()).Select(r=>r.GetProperty("method").GetString()+" "+r.GetProperty("path").GetString()).Order().ToArray();
  var actual=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().SelectMany(e=>(e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods??[]).Select(m=>m+" "+e.RoutePattern.RawText?.TrimEnd('/'))).Order().ToArray();
  if(!expected.SequenceEqual(actual)||((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().Any(e=>e.RoutePattern.RawText?.StartsWith("/api/v1/qualification")==true))throw new InvalidOperationException("Operational staging endpoint allowlist mismatch: extra "+string.Join(",",actual.Except(expected))+" missing "+string.Join(",",expected.Except(actual)));
 }
#endif
}
