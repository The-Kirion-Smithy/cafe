using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001300_FinanceWorkflow")]
public sealed class FinanceWorkflowMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE erp_credit_request(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,document_id uuid NOT NULL,requester_id uuid NOT NULL,source_id uuid NOT NULL,
 digest text NOT NULL CHECK(digest ~ '^[0-9A-Fa-f]{64}$'),command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,document_id),UNIQUE(branch_id,source_id),
 FOREIGN KEY(branch_id,requester_id) REFERENCES branch_members("BranchId","ActorId"));
 CREATE TRIGGER erp_credit_request_immutable BEFORE UPDATE OR DELETE ON erp_credit_request FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_credit_request_no_truncate BEFORE TRUNCATE ON erp_credit_request FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE FUNCTION sales_check_mixed_completion() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NOT EXISTS(SELECT 1 FROM sales_order o JOIN erp_reservation_order ro ON ro.branch_id=o.branch_id AND ro.order_id=o.sale_id
 JOIN erp_finance_approval a ON a.branch_id=o.branch_id AND a.approval_id=NEW.approval_id
 JOIN sales_reversal sr ON sr.branch_id=o.branch_id AND sr.original_tender_id=NEW.tender_id
 JOIN erp_journal j ON j.branch_id=o.branch_id AND j.reversal_of=NEW.original_journal_id
 WHERE o.branch_id=NEW.branch_id AND o.sale_id=NEW.sale_id AND o.state='Voided' AND ro.state='released'
 AND sr.approval_id=NEW.approval_id AND sr.amount_centavos=NEW.amount_centavos AND sr.actor_id=NEW.actor_id AND sr.approved_by=a.approved_by
 AND j.source_event_id=NEW.evidence_id AND j.approval_id=NEW.evidence_id AND j.subject_id=NEW.sale_id AND j.posting_type='tender_reversal' AND j.approved_by=a.approved_by AND j.actor=NEW.actor_id)
 THEN RAISE EXCEPTION 'Mixed reversal must atomically seal journal, original tender, void and reservation release'; END IF;
 IF EXISTS(SELECT 1 FROM sales_tender t WHERE t.branch_id=NEW.branch_id AND t.sale_id=NEW.sale_id AND t.state='Confirmed'
 AND NOT EXISTS(SELECT 1 FROM sales_tender_reversal_evidence e WHERE e.branch_id=t.branch_id AND e.tender_id=t.tender_id AND e.approval_id=NEW.approval_id))
 THEN RAISE EXCEPTION 'Mixed reversal must cover every confirmed tender'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_mixed_completion AFTER INSERT ON sales_tender_reversal_evidence DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_check_mixed_completion();
 CREATE FUNCTION sales_expense_posting_required() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.kind='Expense' AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id AND j.posting_type='cash_expense' AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id)
 THEN RAISE EXCEPTION 'Applied expense requires atomic approved accounting posting'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_expense_posting AFTER UPDATE ON sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_expense_posting_required();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
