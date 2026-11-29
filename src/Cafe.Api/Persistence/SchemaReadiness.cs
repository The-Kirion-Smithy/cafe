using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Persistence;
public static class SchemaReadiness
{
 private static readonly string[] RequiredTables = ["branches","branch_members","sessions","branch_grants","branch_features","audit_entries","outbox","branch_sequences","mutation_receipts","erp_stock_balance","erp_reservation_order","erp_stock_reservation","erp_stock_movement","erp_operation_receipt","erp_account","erp_posting_map","erp_period","erp_journal","erp_journal_line","sales_shift","sales_cash_movement","sales_count","sales_close","sales_order","sales_tender","sales_reversal","sales_ticket","named_users","branch_profiles","branch_roles","role_permissions","role_assignments"];
 public static async Task<bool> IsReadyAsync(CafeDbContext db,CancellationToken ct)
 {
  if(!await db.Database.CanConnectAsync(ct) || (await db.Database.GetPendingMigrationsAsync(ct)).Any()) return false;
  foreach(var table in RequiredTables)
  {
   var exists=await db.Database.SqlQuery<bool>($"SELECT to_regclass({table}) IS NOT NULL AS \"Value\"").SingleAsync(ct);
   if(!exists) return false;
  }
  return true;
 }
}
