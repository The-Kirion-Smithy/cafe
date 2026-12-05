using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public static class ProductionDatabase
{
 public static async Task VerifyAsync(CafeDbContext db,IConfiguration cfg,CancellationToken ct)
 {
  var safe=await db.Database.SqlQuery<bool>($"""
   SELECT (
    current_user='cafe_runtime' AND session_user=current_user
    AND EXISTS(SELECT 1 FROM pg_roles WHERE rolname=current_user AND rolcanlogin AND NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls)
    AND NOT EXISTS(SELECT 1 FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname=current_user))
    AND NOT has_database_privilege(current_user,current_database(),'CREATE')
    AND NOT has_database_privilege(current_user,current_database(),'TEMP')
    AND NOT EXISTS(SELECT 1 FROM pg_namespace n WHERE n.nspname NOT LIKE 'pg_%' AND n.nspname<>'information_schema' AND has_schema_privilege(current_user,n.oid,'CREATE'))
    AND NOT EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
     WHERE n.nspname='public' AND left(p.proname,11)='historical_' AND p.proname<>'historical_fence_begin'
     AND has_function_privilege(current_user,p.oid,'EXECUTE'))
    AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p','S','v','m') AND c.relowner=(SELECT oid FROM pg_roles WHERE rolname=current_user))
    AND NOT EXISTS(SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND
     (has_table_privilege(current_user,c.oid,'TRUNCATE') OR has_table_privilege(current_user,c.oid,'TRIGGER') OR
      (c.relname NOT IN ('sessions','named_users','branch_members','branch_features','branch_roles','role_permissions','role_assignments','audit_entries','platform_device') AND has_any_column_privilege(current_user,c.oid,'INSERT')) OR
      (c.relname NOT IN ('sessions','branch_features','branch_roles','role_assignments','platform_device','branches') AND has_any_column_privilege(current_user,c.oid,'UPDATE')) OR
      (c.relname<>'role_permissions' AND has_table_privilege(current_user,c.oid,'DELETE'))))
   ) AS "Value"
   """).SingleAsync(ct);
  if(!safe)throw new InvalidOperationException("Production database privilege or recovery gate refused startup.");
  if(!await SchemaReadiness.IsReadyAsync(db,ct))throw new InvalidOperationException("Production schema not ready; run authorized offline migration.");
  if(await db.Database.SqlQuery<bool>($"SELECT (EXISTS(SELECT 1 FROM platform_recovery_hold) OR EXISTS(SELECT 1 FROM platform_recovery_event e WHERE NOT EXISTS(SELECT 1 FROM platform_recovery_release r WHERE r.restore_id=e.restore_id AND r.backup_sha256=e.backup_sha256 AND r.reconciliation_sha256=e.reconciliation_sha256 AND r.released_at>=e.restored_at))) AS \"Value\"").SingleAsync(ct))
   throw new InvalidOperationException("Production database recovery hold refused startup after privilege and schema verification.");
  await RecoveryApprovalVerifier.VerifyAsync(db,cfg,ct);
 }
}
