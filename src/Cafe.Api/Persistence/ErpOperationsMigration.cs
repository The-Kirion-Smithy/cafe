using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002000_ErpOperations")]
public sealed class ErpOperationsMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
ALTER TABLE erp_finance_approval DROP CONSTRAINT erp_finance_approval_action_check;
ALTER TABLE erp_finance_approval ADD CHECK(action IN ('ar_originate','mixed_reversal','stock_operation','supplier_return'));
-- Locate only the two legacy domain checks being extended; retain all other checks.
DO $$ DECLARE c record; n int:=0; BEGIN
 FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='erp_stock_movement'::regclass AND contype='c' AND (pg_get_constraintdef(oid) LIKE '%effect_kind%receive%reserve%consume%release%return%' OR pg_get_constraintdef(oid) LIKE '%effect_kind%return%original_movement_id%') LOOP
 EXECUTE format('ALTER TABLE erp_stock_movement DROP CONSTRAINT %I',c.conname); n:=n+1;
 END LOOP;
 IF n<>2 THEN RAISE EXCEPTION 'Expected exactly two legacy stock checks, got %',n; END IF;
END $$;
ALTER TABLE erp_stock_movement ADD CHECK(effect_kind IN ('receive','reserve','consume','release','return','count','waste','transfer_out','transfer_in','supplier_return')),
 ADD CHECK((effect_kind IN ('return','supplier_return'))=(original_movement_id IS NOT NULL)),
 ADD CHECK(effect_kind NOT IN ('count','waste','transfer_out','supplier_return') OR approval_id IS NOT NULL);
CREATE TABLE erp_stock_command(
 branch_id uuid NOT NULL,request_id uuid NOT NULL,requester_id uuid NOT NULL,source_id uuid NOT NULL,approval_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('count','waste','transfer','supplier_return')),command_json text NOT NULL CHECK(jsonb_typeof(command_json::jsonb)='object'),
 digest text NOT NULL CHECK(digest ~ '^[a-fA-F0-9]{64}$'),created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,request_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,approval_id),
 FOREIGN KEY(branch_id,requester_id) REFERENCES branch_members("BranchId","ActorId"));
CREATE TABLE erp_stock_command_result(
 branch_id uuid NOT NULL,request_id uuid NOT NULL,source_id uuid NOT NULL,journal_id uuid,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,request_id),UNIQUE(branch_id,source_id),FOREIGN KEY(branch_id,request_id) REFERENCES erp_stock_command,
 FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal);
CREATE TABLE erp_procurement_batch(
 branch_id uuid NOT NULL,batch_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('request','order','receipt')),parent_id uuid,
 source_id uuid NOT NULL,supplier_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,batch_id),UNIQUE(branch_id,source_id),FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,
 FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,parent_id) REFERENCES erp_procurement_batch,CHECK((kind='request')=(parent_id IS NULL)));
CREATE UNIQUE INDEX erp_one_batch_order ON erp_procurement_batch(branch_id,parent_id) WHERE kind='order';
CREATE TABLE erp_procurement_batch_line(
 branch_id uuid NOT NULL,batch_id uuid NOT NULL,line_id uuid NOT NULL,ordinal int NOT NULL CHECK(ordinal>0),
 PRIMARY KEY(branch_id,batch_id,line_id),UNIQUE(branch_id,batch_id,ordinal),UNIQUE(branch_id,line_id),
 FOREIGN KEY(branch_id,batch_id) REFERENCES erp_procurement_batch);
CREATE FUNCTION erp_check_batch_line() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE b erp_procurement_batch%ROWTYPE;
BEGIN
 SELECT * INTO STRICT b FROM erp_procurement_batch WHERE branch_id=NEW.branch_id AND batch_id=NEW.batch_id;
 IF b.kind='request' THEN
  IF NOT EXISTS(SELECT 1 FROM erp_purchase_request p WHERE p.branch_id=b.branch_id AND p.request_id=NEW.line_id AND p.supplier_id=b.supplier_id) THEN RAISE EXCEPTION 'Invalid batch PR lineage'; END IF;
 ELSIF b.kind='order' THEN
  IF NOT EXISTS(SELECT 1 FROM erp_purchase_order p JOIN erp_procurement_batch_line l ON l.branch_id=p.branch_id AND l.line_id=p.request_id JOIN erp_procurement_batch parent ON parent.branch_id=l.branch_id AND parent.batch_id=l.batch_id WHERE p.branch_id=b.branch_id AND p.order_id=NEW.line_id AND p.supplier_id=b.supplier_id AND l.batch_id=b.parent_id AND parent.kind='request' AND parent.supplier_id=b.supplier_id) THEN RAISE EXCEPTION 'Invalid batch PO lineage'; END IF;
 ELSE
  IF NOT EXISTS(SELECT 1 FROM erp_receiving_report p JOIN erp_procurement_batch_line l ON l.branch_id=p.branch_id AND l.line_id=p.order_id JOIN erp_procurement_batch parent ON parent.branch_id=l.branch_id AND parent.batch_id=l.batch_id WHERE p.branch_id=b.branch_id AND p.receipt_id=NEW.line_id AND p.supplier_id=b.supplier_id AND l.batch_id=b.parent_id AND parent.kind='order' AND parent.supplier_id=b.supplier_id) THEN RAISE EXCEPTION 'Invalid batch RR lineage'; END IF;
 END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER erp_batch_lineage AFTER INSERT ON erp_procurement_batch_line DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_batch_line();
CREATE FUNCTION erp_check_batch_nonempty() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM erp_procurement_batch_line WHERE branch_id=NEW.branch_id AND batch_id=NEW.batch_id) THEN RAISE EXCEPTION 'Empty procurement batch'; END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER erp_batch_nonempty AFTER INSERT ON erp_procurement_batch DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_batch_nonempty();
CREATE TABLE erp_supplier_return(
 branch_id uuid NOT NULL,return_id uuid NOT NULL,receipt_id uuid NOT NULL,source_id uuid NOT NULL,quantity numeric(24,6) NOT NULL CHECK(quantity>0),
 cost_centavos bigint NOT NULL CHECK(cost_centavos>=0),movement_id uuid NOT NULL,journal_id uuid,approval_id uuid NOT NULL,actor uuid NOT NULL,business_date date NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,return_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,receipt_id),UNIQUE(branch_id,approval_id),UNIQUE(branch_id,movement_id),
 FOREIGN KEY(branch_id,receipt_id) REFERENCES erp_receiving_report,FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement,
 FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,FOREIGN KEY(branch_id,approval_id) REFERENCES erp_finance_approval,
 FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"),CHECK((cost_centavos=0)=(journal_id IS NULL)));
CREATE FUNCTION erp_check_supplier_return() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM erp_receiving_report rr JOIN erp_stock_movement m ON m.branch_id=rr.branch_id AND m.movement_id=NEW.movement_id JOIN erp_finance_approval a ON a.branch_id=rr.branch_id AND a.approval_id=NEW.approval_id
 WHERE rr.branch_id=NEW.branch_id AND rr.receipt_id=NEW.receipt_id AND rr.quantity=NEW.quantity AND rr.cost_centavos=NEW.cost_centavos
 AND m.original_movement_id=rr.movement_id AND m.effect_kind='supplier_return' AND m.quantity_delta=-NEW.quantity AND m.value_delta_centavos=-NEW.cost_centavos AND m.approval_id=NEW.approval_id AND m.journal_id IS NOT DISTINCT FROM NEW.journal_id
 AND a.action='supplier_return' AND a.consumed_at IS NOT NULL) OR EXISTS(SELECT 1 FROM erp_supplier_invoice WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id)
 THEN RAISE EXCEPTION 'Supplier return requires exact uninvoiced original receipt'; END IF;
 RETURN NULL;
END $$;
CREATE CONSTRAINT TRIGGER erp_supplier_return_lineage AFTER INSERT ON erp_supplier_return DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_supplier_return();
CREATE FUNCTION erp_no_return_invoice() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
 IF EXISTS(SELECT 1 FROM erp_supplier_return WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id) THEN RAISE EXCEPTION 'Returned receipt cannot be invoiced'; END IF;
 RETURN NEW;
END $$;
CREATE TRIGGER erp_invoice_no_return BEFORE INSERT ON erp_supplier_invoice FOR EACH ROW EXECUTE FUNCTION erp_no_return_invoice();
CREATE TRIGGER erp_stock_command_immutable BEFORE UPDATE OR DELETE ON erp_stock_command FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_stock_command_no_truncate BEFORE TRUNCATE ON erp_stock_command FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_stock_command_result_immutable BEFORE UPDATE OR DELETE ON erp_stock_command_result FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_stock_command_result_no_truncate BEFORE TRUNCATE ON erp_stock_command_result FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_procurement_batch_immutable BEFORE UPDATE OR DELETE ON erp_procurement_batch FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_procurement_batch_no_truncate BEFORE TRUNCATE ON erp_procurement_batch FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_procurement_batch_line_immutable BEFORE UPDATE OR DELETE ON erp_procurement_batch_line FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_procurement_batch_line_no_truncate BEFORE TRUNCATE ON erp_procurement_batch_line FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_supplier_return_immutable BEFORE UPDATE OR DELETE ON erp_supplier_return FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
CREATE TRIGGER erp_supplier_return_no_truncate BEFORE TRUNCATE ON erp_supplier_return FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
