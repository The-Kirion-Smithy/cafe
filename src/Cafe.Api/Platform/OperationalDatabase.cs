using System.Text.Json;
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cafe.Api.Platform;

public static class OperationalDatabase
{
 public static async Task VerifyAsync(CafeDbContext db,IConfiguration cfg,CancellationToken ct)
 {
#if CAFE_OPERATIONAL_BUSINESS
  var expectedMigrations=db.Database.GetMigrations().Order(StringComparer.Ordinal).ToArray();
  var appliedMigrations=(await db.Database.GetAppliedMigrationsAsync(ct)).Order(StringComparer.Ordinal).ToArray();
  if(expectedMigrations.Length!=61||!expectedMigrations.SequenceEqual(appliedMigrations))
   throw new InvalidOperationException("Operational migration identities differ from the complete 61-migration source set.");
  var safe=await db.Database.SqlQuery<bool>($"""
   SELECT (current_user='cafe_operational_runtime' AND session_user=current_user
    AND EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolcanlogin AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls)
    AND NOT EXISTS(SELECT 1 FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname=current_user))
    AND NOT has_database_privilege(current_user,current_database(),'CREATE')
    AND NOT has_database_privilege(current_user,current_database(),'TEMP')
    AND NOT EXISTS(SELECT 1 FROM pg_namespace n WHERE n.nspname NOT LIKE 'pg_%' AND n.nspname<>'information_schema' AND has_schema_privilege(current_user,n.oid,'CREATE'))
    AND NOT EXISTS(SELECT 1 FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relowner=(SELECT oid FROM pg_roles WHERE rolname=current_user))
    AND NOT EXISTS(SELECT 1 FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p') AND (has_table_privilege(current_user,c.oid,'TRUNCATE') OR has_table_privilege(current_user,c.oid,'TRIGGER') OR (c.relname<>'role_permissions' AND has_table_privilege(current_user,c.oid,'DELETE'))))
    AND NOT EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname<>'historical_fence_begin' AND has_function_privilege(current_user,p.oid,'EXECUTE'))
    AND EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace JOIN pg_roles owner ON owner.oid=p.proowner WHERE n.nspname='public' AND p.proname='erp_guard_line' AND owner.rolname='cafe_migrator' AND p.prosecdef AND p.proconfig @> ARRAY['search_path=pg_catalog, public']::text[])
    AND NOT EXISTS(SELECT 1 FROM platform_recovery_hold)
    AND NOT EXISTS(SELECT 1 FROM platform_recovery_event e WHERE NOT EXISTS(SELECT 1 FROM platform_recovery_release r WHERE r.restore_id=e.restore_id AND r.backup_sha256=e.backup_sha256 AND r.reconciliation_sha256=e.reconciliation_sha256 AND r.released_at>=e.restored_at))) AS "Value"
   """).SingleAsync(ct);
  if(!safe||!await SchemaReadiness.IsReadyAsync(db,ct))
   throw new InvalidOperationException("Operational database role, schema, or recovery hold refused startup.");
  await RecoveryApprovalVerifier.VerifyAsync(db,cfg,ct);
  using var stream=typeof(OperationalDatabase).Assembly.GetManifestResourceStream("Cafe.OperationalPrivileges.json")
   ??throw new InvalidOperationException("Operational privilege policy missing.");
  using var policy=JsonDocument.Parse(stream);
  var expected=new HashSet<string>(StringComparer.Ordinal);
  foreach(var table in policy.RootElement.GetProperty("select").EnumerateArray())expected.Add("SELECT:"+table.GetString());
  foreach(var table in policy.RootElement.GetProperty("delete").EnumerateArray())expected.Add("DELETE:"+table.GetString());
  if(policy.RootElement.TryGetProperty("functions",out var funcs))
   foreach(var fn in funcs.EnumerateArray())expected.Add("FUNCTION:"+fn.GetString());
  foreach(var action in new[]{"insert","update"})
   foreach(var table in policy.RootElement.GetProperty(action).EnumerateObject())
    foreach(var column in table.Value.EnumerateArray())expected.Add(action.ToUpperInvariant()+":"+table.Name+":"+column.GetString());
  var actual=(await db.Database.SqlQuery<string>($"""
   SELECT value AS "Value" FROM (
    SELECT 'SELECT:'||c.relname AS value FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_table_privilege(current_user,c.oid,'SELECT')
    UNION ALL SELECT 'DELETE:'||c.relname FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_table_privilege(current_user,c.oid,'DELETE')
    UNION ALL SELECT p.action||':'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped CROSS JOIN (VALUES ('INSERT'),('UPDATE')) p(action) WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_column_privilege(current_user,c.oid,a.attnum,p.action)
    UNION ALL SELECT 'EXTRA_SELECT:'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND NOT has_table_privilege(current_user,c.oid,'SELECT') AND has_column_privilege(current_user,c.oid,a.attnum,'SELECT')
    UNION ALL SELECT 'REFERENCES:'||c.relname||':'||a.attname FROM pg_class c JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped WHERE c.relnamespace='public'::regnamespace AND c.relkind IN ('r','p','v','m') AND has_column_privilege(current_user,c.oid,a.attnum,'REFERENCES')
    UNION ALL SELECT 'SEQUENCE:'||c.relname FROM pg_class c WHERE c.relnamespace='public'::regnamespace AND c.relkind='S' AND (has_sequence_privilege(current_user,c.oid,'USAGE') OR has_sequence_privilege(current_user,c.oid,'SELECT') OR has_sequence_privilege(current_user,c.oid,'UPDATE'))
    UNION ALL SELECT 'FUNCTION:'||p.proname||'('||pg_get_function_identity_arguments(p.oid)||')' FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND NOT EXISTS(SELECT 1 FROM pg_depend d WHERE d.classid='pg_proc'::regclass AND d.objid=p.oid AND d.deptype='e') AND has_function_privilege(current_user,p.oid,'EXECUTE')
    UNION ALL SELECT 'PUBLIC_FUNCTION:'||p.proname||'('||pg_get_function_identity_arguments(p.oid)||')' FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='public' AND NOT EXISTS(SELECT 1 FROM pg_depend d WHERE d.classid='pg_proc'::regclass AND d.objid=p.oid AND d.deptype='e') AND has_function_privilege('public',p.oid,'EXECUTE')
   ) x
   """).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
  if(!expected.SetEquals(actual))
   throw new InvalidOperationException("Operational effective grants differ from exact policy: extra "+string.Join(",",actual.Except(expected))+"; missing "+string.Join(",",expected.Except(actual)));
#else
  throw new InvalidOperationException("Operational database verifier requires the operational binary.");
#endif
 }
}
