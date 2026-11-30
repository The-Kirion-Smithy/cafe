using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Persistence;
public static class SchemaReadiness
{
 private static readonly string[] RequiredTables = ["branches","branch_members","sessions","branch_grants","branch_features","audit_entries","outbox","branch_sequences","mutation_receipts","erp_stock_balance","erp_reservation_order","erp_stock_reservation","erp_stock_movement","erp_operation_receipt","erp_account","erp_posting_map","erp_period","erp_journal","erp_journal_line","sales_shift","sales_cash_movement","sales_count","sales_close","sales_order","sales_tender","sales_reversal","sales_ticket","named_users","branch_profiles","branch_roles","role_permissions","role_assignments","sales_register","sales_catalog","sales_approval","sales_exchange","erp_party","erp_purchase_request","erp_purchase_order","erp_receiving_report","erp_open_document","erp_supplier_invoice","erp_settlement_allocation","erp_location","erp_item","erp_recipe_version","sales_catalog_revision","sales_drawer_operation","erp_finance_approval","sales_tender_reversal_evidence","erp_credit_policy","erp_credit_invoice","sales_approval_context","platform_device","erp_credit_request","sales_mixed_intent","platform_recovery_hold","sales_mixed_approval_context","sales_delivery_rate","sales_delivery","sales_booking_resource","sales_booking","erp_stock_command","erp_stock_command_result","erp_procurement_batch","erp_procurement_batch_line","erp_supplier_return"];
 private static readonly (string Table,string Column)[] RequiredColumns = [
 ("sessions","TokenDigest"),("named_users","PasswordHash"),("branch_members","Enabled"),
 ("mutation_receipts","SourceId"),("mutation_receipts","Digest"),("outbox","Sequence"),
 ("erp_stock_balance","allocated"),("erp_reservation_order","snapshot_id"),("erp_journal","subject_id"),
 ("erp_journal","created_xid"),("erp_journal_line","debit_centavos"),("sales_shift","custody_epoch"),("sales_ticket","outbox_id"),("sales_approval","approved_session_id"),("sales_exchange","cancellation_approval_id"),("sales_ticket","delivery_source"),("erp_purchase_order","received_qty"),("erp_open_document","outstanding_centavos"),("erp_item","base_unit"),("erp_recipe_version","lines_json"),("sales_catalog","recipe_version_id"),("sales_drawer_operation","approval_id"),("sales_drawer_operation","finance_required"),("sales_register","label")];
 private static readonly (string Table,string Trigger)[] RequiredTriggers=[
 ("audit_entries","audit_immutable"),("mutation_receipts","platform_receipt_immutable"),
 ("named_users","owner_protected"),("erp_journal","erp_require_balanced"),("erp_journal","erp_full_reversal"),
 ("erp_journal_line","erp_guard_line"),("erp_stock_movement","erp_stock_immutable"),("sales_cash_movement","sales_cash_immutable"),("sales_approval","sales_approval_guard"),("sales_exchange","sales_exchange_guard"),("erp_purchase_order","erp_po_totals"),("erp_open_document","erp_document_totals"),("erp_receiving_report","erp_rr_lineage"),("erp_supplier_invoice","erp_invoice_match"),("erp_recipe_version","erp_recipe_immutable"),("sales_catalog","sales_catalog_revision_guard"),("sales_drawer_operation","sales_drawer_operation_guard"),("sales_shift","sales_shift_no_drawer_pending"),("erp_finance_approval","erp_finance_approval_guard"),("sales_tender_reversal_evidence","sales_reversal_evidence_lineage"),("erp_credit_invoice","erp_credit_invoice_lineage"),("sales_approval_context","sales_approval_context_immutable"),("platform_device","platform_device_guard"),("erp_credit_request","erp_credit_request_immutable"),("sales_tender_reversal_evidence","sales_mixed_completion"),("sales_drawer_operation","sales_expense_posting"),("sales_drawer_operation","sales_drawer_finance_required"),("sales_mixed_intent","sales_mixed_intent_guard"),("sales_mixed_intent","sales_mixed_intent_effect"),("sales_shift","sales_shift_no_mixed_pending"),("platform_recovery_hold","platform_recovery_hold_immutable"),("branches","platform_branch_identity_immutable"),("sales_mixed_approval_context","sales_mixed_context_immutable"),("sales_delivery","sales_delivery_guard"),("sales_order","sales_delivery_order_guard"),("sales_booking","sales_booking_guard"),("sales_booking_resource","sales_booking_resource_guard"),("erp_stock_command","erp_stock_command_immutable"),("erp_stock_command_result","erp_stock_command_result_immutable"),("erp_procurement_batch_line","erp_batch_lineage"),("erp_procurement_batch","erp_batch_nonempty"),("erp_supplier_return","erp_supplier_return_lineage"),("erp_supplier_invoice","erp_invoice_no_return")];
 public static async Task<bool> IsReadyAsync(CafeDbContext db,CancellationToken ct)
 {
  if(!await db.Database.CanConnectAsync(ct) || (await db.Database.GetPendingMigrationsAsync(ct)).Any()) return false;
  foreach(var table in RequiredTables)
  {
   var exists=await db.Database.SqlQuery<bool>($"SELECT to_regclass({table}) IS NOT NULL AS \"Value\"").SingleAsync(ct);
   if(!exists) return false;
  }
  foreach(var (table,column) in RequiredColumns)
   if(!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM pg_attribute WHERE attrelid=to_regclass({table}) AND attname={column} AND attnum>0 AND NOT attisdropped) AS \"Value\"").SingleAsync(ct))return false;
  foreach(var (table,trigger) in RequiredTriggers)
   if(!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM pg_trigger WHERE tgrelid=to_regclass({table}) AND tgname={trigger} AND tgenabled IN ('O','A')) AS \"Value\"").SingleAsync(ct))return false;
  return true;
 }
}
