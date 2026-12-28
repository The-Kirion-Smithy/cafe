using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001400_FinancialCustody")]
public sealed class FinancialCustodyMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE sales_mixed_intent(
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,sale_id uuid NOT NULL,shift_id uuid NOT NULL,custody_epoch bigint NOT NULL,
 actor_id uuid NOT NULL,terminal_id uuid NOT NULL,command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),
 state text NOT NULL CHECK(state IN ('Pending','Applied')),created_at timestamptz NOT NULL,completed_at timestamptz,
 PRIMARY KEY(branch_id,approval_id),FOREIGN KEY(branch_id,approval_id) REFERENCES erp_finance_approval,
 FOREIGN KEY(branch_id,sale_id,shift_id) REFERENCES sales_order(branch_id,sale_id,shift_id),
 FOREIGN KEY(branch_id,shift_id,custody_epoch,actor_id,terminal_id) REFERENCES sales_shift(branch_id,shift_id,custody_epoch,cashier_id,terminal_id),
 CHECK((state='Pending')=(completed_at IS NULL)),CHECK(completed_at IS NULL OR completed_at>=created_at));
 CREATE UNIQUE INDEX sales_one_pending_mixed_shift ON sales_mixed_intent(branch_id,shift_id) WHERE state='Pending';
 CREATE UNIQUE INDEX sales_one_pending_mixed_sale ON sales_mixed_intent(branch_id,sale_id) WHERE state='Pending';
 CREATE FUNCTION sales_guard_mixed_intent() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Mixed intent immutable'; END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.state<>'Pending' OR NOT EXISTS(SELECT 1 FROM sales_shift s JOIN sales_order o USING(branch_id,shift_id) JOIN erp_finance_approval a ON a.branch_id=s.branch_id AND a.approval_id=NEW.approval_id
   WHERE s.branch_id=NEW.branch_id AND s.shift_id=NEW.shift_id AND s.state='Open' AND o.sale_id=NEW.sale_id AND o.state='Confirmed'
   AND a.action='mixed_reversal' AND a.requester_id=NEW.actor_id AND a.consumed_at IS NULL AND a.expires_at>now())
  OR EXISTS(SELECT 1 FROM sales_drawer_operation d WHERE d.branch_id=NEW.branch_id AND d.shift_id=NEW.shift_id AND d.state='Pending')
  THEN RAISE EXCEPTION 'Mixed intent requires approved open custody'; END IF;
 ELSE
  IF OLD.state<>'Pending' OR NEW.state<>'Applied' OR (to_jsonb(NEW)-ARRAY['state','completed_at'])<>(to_jsonb(OLD)-ARRAY['state','completed_at']) THEN RAISE EXCEPTION 'Mixed intent transition invalid'; END IF;
 END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_mixed_intent_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_mixed_intent FOR EACH ROW EXECUTE FUNCTION sales_guard_mixed_intent();
 CREATE TRIGGER sales_mixed_intent_no_truncate BEFORE TRUNCATE ON sales_mixed_intent FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE FUNCTION sales_mixed_intent_completed() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.state='Applied' AND (NOT EXISTS(SELECT 1 FROM sales_order o JOIN erp_finance_approval a ON a.branch_id=o.branch_id AND a.approval_id=NEW.approval_id
 WHERE o.branch_id=NEW.branch_id AND o.sale_id=NEW.sale_id AND o.state='Voided' AND a.consumed_at IS NOT NULL)
 OR NOT EXISTS(SELECT 1 FROM sales_tender_reversal_evidence e WHERE e.branch_id=NEW.branch_id AND e.sale_id=NEW.sale_id AND e.approval_id=NEW.approval_id)
 OR EXISTS(SELECT 1 FROM sales_tender t WHERE t.branch_id=NEW.branch_id AND t.sale_id=NEW.sale_id AND t.state='Confirmed' AND NOT EXISTS(SELECT 1 FROM sales_tender_reversal_evidence e WHERE e.branch_id=t.branch_id AND e.tender_id=t.tender_id AND e.approval_id=NEW.approval_id)))
 THEN RAISE EXCEPTION 'Mixed intent cannot seal before complete reversal'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_mixed_intent_effect AFTER UPDATE ON sales_mixed_intent DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_mixed_intent_completed();
 CREATE FUNCTION sales_guard_mixed_pending() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF EXISTS(SELECT 1 FROM sales_mixed_intent i WHERE i.branch_id=NEW.branch_id AND i.shift_id=NEW.shift_id AND i.state='Pending') THEN RAISE EXCEPTION 'Pending mixed refund requires recovery'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_shift_no_mixed_pending BEFORE UPDATE OF state ON sales_shift FOR EACH ROW WHEN (NEW.state<>'Open') EXECUTE FUNCTION sales_guard_mixed_pending();
 CREATE TRIGGER sales_drawer_no_mixed_pending BEFORE INSERT ON sales_drawer_operation FOR EACH ROW EXECUTE FUNCTION sales_guard_mixed_pending();
 CREATE TRIGGER sales_exchange_no_mixed_pending BEFORE INSERT ON sales_exchange FOR EACH ROW EXECUTE FUNCTION sales_guard_mixed_pending();
 ALTER TABLE sales_drawer_operation ADD COLUMN finance_required boolean NOT NULL DEFAULT false;
 CREATE FUNCTION sales_require_drawer_finance() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.finance_required AND NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM erp_journal j JOIN sales_approval a ON a.branch_id=j.branch_id AND a.approval_id=j.approval_id
 WHERE j.branch_id=NEW.branch_id AND j.source_event_id=NEW.operation_id AND j.subject_id=NEW.operation_id
 AND j.posting_type=CASE NEW.kind WHEN 'CashIn' THEN 'drawer_cash_in' WHEN 'CashOut' THEN 'drawer_cash_out' WHEN 'Drop' THEN 'drawer_drop' WHEN 'Expense' THEN 'cash_expense' END
 AND j.approval_id=NEW.approval_id AND j.actor=NEW.actor_id AND j.approved_by=a.approved_by
 AND j.created_xid=pg_current_xact_id()
 AND (SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=j.branch_id AND journal_id=j.journal_id)=NEW.amount_centavos)
 THEN RAISE EXCEPTION 'Drawer effect requires exact atomic financial journal'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_drawer_finance_required AFTER UPDATE ON sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_require_drawer_finance();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
