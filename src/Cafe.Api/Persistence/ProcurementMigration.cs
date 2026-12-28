using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000800_Procurement")]
public sealed class ProcurementMigration : Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE erp_party(
  branch_id uuid NOT NULL REFERENCES branches("Id"), party_id uuid NOT NULL,
  name text NOT NULL, supplier boolean NOT NULL, customer boolean NOT NULL, active boolean NOT NULL,
  PRIMARY KEY(branch_id,party_id), CHECK(supplier OR customer));
 CREATE TABLE erp_purchase_request(
  branch_id uuid NOT NULL,request_id uuid NOT NULL,supplier_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
  quantity numeric(24,6) NOT NULL CHECK(quantity>0),ceiling_centavos bigint NOT NULL CHECK(ceiling_centavos>0),
  requested_by uuid NOT NULL, state text NOT NULL CHECK(state IN ('requested','approved','ordered')),
  version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,created_at timestamptz NOT NULL,
  approved_by uuid,approval_source uuid,approved_at timestamptz,
  PRIMARY KEY(branch_id,request_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,approval_source),
  FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,
  FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
  FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"),
  FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"),
  CHECK((state='requested')=(approved_by IS NULL)),CHECK((approved_by IS NULL)=(approval_source IS NULL)),
  CHECK((approved_by IS NULL)=(approved_at IS NULL)),CHECK(approved_by IS NULL OR approved_by<>requested_by));
 CREATE TABLE erp_purchase_order(
  branch_id uuid NOT NULL,order_id uuid NOT NULL,request_id uuid NOT NULL,supplier_id uuid NOT NULL,
  location_id uuid NOT NULL,item_id uuid NOT NULL,ordered_qty numeric(24,6) NOT NULL CHECK(ordered_qty>0),
  total_centavos bigint NOT NULL CHECK(total_centavos>0),received_qty numeric(24,6) NOT NULL,
  received_centavos bigint NOT NULL,version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,
  actor uuid NOT NULL,created_at timestamptz NOT NULL,
  PRIMARY KEY(branch_id,order_id),UNIQUE(branch_id,request_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,order_id,supplier_id),
  FOREIGN KEY(branch_id,request_id) REFERENCES erp_purchase_request,FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,
  FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
  CHECK(received_qty BETWEEN 0 AND ordered_qty),CHECK(received_centavos BETWEEN 0 AND total_centavos),
  CHECK(received_qty<>ordered_qty OR received_centavos=total_centavos));
 CREATE TABLE erp_receiving_report(
  branch_id uuid NOT NULL,receipt_id uuid NOT NULL,order_id uuid NOT NULL,supplier_id uuid NOT NULL,
  quantity numeric(24,6) NOT NULL CHECK(quantity>0),cost_centavos bigint NOT NULL CHECK(cost_centavos>=0),
  movement_id uuid NOT NULL,source_id uuid NOT NULL,actor uuid NOT NULL,business_date date NOT NULL,created_at timestamptz NOT NULL,
  PRIMARY KEY(branch_id,receipt_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,movement_id),UNIQUE(branch_id,receipt_id,supplier_id),
  FOREIGN KEY(branch_id,order_id,supplier_id) REFERENCES erp_purchase_order(branch_id,order_id,supplier_id),
  FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement);
 CREATE TABLE erp_open_document(
  branch_id uuid NOT NULL,document_id uuid NOT NULL,party_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('AP','AR')),
  principal_centavos bigint NOT NULL CHECK(principal_centavos>0),outstanding_centavos bigint NOT NULL,
  version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,journal_id uuid NOT NULL,business_date date NOT NULL,created_at timestamptz NOT NULL,
  PRIMARY KEY(branch_id,document_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),
  UNIQUE(branch_id,document_id,party_id,kind),UNIQUE(branch_id,document_id,party_id),
  FOREIGN KEY(branch_id,party_id) REFERENCES erp_party,FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
  CHECK(outstanding_centavos BETWEEN 0 AND principal_centavos));
 CREATE TABLE erp_supplier_invoice(
  branch_id uuid NOT NULL,invoice_id uuid NOT NULL,receipt_id uuid NOT NULL,supplier_id uuid NOT NULL,
  normalized_reference text NOT NULL CHECK(length(normalized_reference) BETWEEN 1 AND 128),
  PRIMARY KEY(branch_id,invoice_id),UNIQUE(branch_id,receipt_id),UNIQUE(branch_id,supplier_id,normalized_reference),
  FOREIGN KEY(branch_id,invoice_id,supplier_id) REFERENCES erp_open_document(branch_id,document_id,party_id),
  FOREIGN KEY(branch_id,receipt_id,supplier_id) REFERENCES erp_receiving_report(branch_id,receipt_id,supplier_id));
 CREATE TABLE erp_settlement_allocation(
  branch_id uuid NOT NULL,allocation_id uuid NOT NULL,document_id uuid NOT NULL,party_id uuid NOT NULL,kind text NOT NULL,
  amount_centavos bigint NOT NULL CHECK(amount_centavos>0),source_id uuid NOT NULL,journal_id uuid NOT NULL,
  actor uuid NOT NULL,actual_paid_date date NOT NULL,recorded_at timestamptz NOT NULL,
  PRIMARY KEY(branch_id,allocation_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),
  FOREIGN KEY(branch_id,document_id,party_id,kind) REFERENCES erp_open_document(branch_id,document_id,party_id,kind),
  FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal);
 
 ALTER TABLE erp_purchase_order ADD FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId");
 ALTER TABLE erp_receiving_report ADD FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId");
 ALTER TABLE erp_settlement_allocation ADD FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId");
 CREATE FUNCTION erp_guard_pr_change() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  IF TG_OP='DELETE' THEN RAISE EXCEPTION 'PR history immutable'; END IF;
  IF NEW.version<>OLD.version+1 OR NOT ((OLD.state='requested' AND NEW.state='approved') OR (OLD.state='approved' AND NEW.state='ordered')) OR
  (to_jsonb(NEW)-ARRAY['state','version','approved_by','approval_source','approved_at'])<>(to_jsonb(OLD)-ARRAY['state','version','approved_by','approval_source','approved_at']) OR
  (OLD.state='approved' AND (NEW.approved_by,NEW.approval_source,NEW.approved_at) IS DISTINCT FROM (OLD.approved_by,OLD.approval_source,OLD.approved_at))
  THEN RAISE EXCEPTION 'Invalid PR transition'; END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_pr_guard BEFORE UPDATE OR DELETE ON erp_purchase_request FOR EACH ROW EXECUTE FUNCTION erp_guard_pr_change();
 CREATE FUNCTION erp_guard_po_change() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  IF TG_OP='DELETE' THEN RAISE EXCEPTION 'PO history immutable'; END IF;
  IF NEW.version<>OLD.version+1 OR NEW.received_qty<=OLD.received_qty OR NEW.received_centavos<OLD.received_centavos OR
  (to_jsonb(NEW)-ARRAY['received_qty','received_centavos','version'])<>(to_jsonb(OLD)-ARRAY['received_qty','received_centavos','version'])
  THEN RAISE EXCEPTION 'Invalid PO receipt transition'; END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_po_guard BEFORE UPDATE OR DELETE ON erp_purchase_order FOR EACH ROW EXECUTE FUNCTION erp_guard_po_change();
 CREATE FUNCTION erp_guard_document_change() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Document history immutable'; END IF;
  IF NEW.version<>OLD.version+1 OR NEW.outstanding_centavos>=OLD.outstanding_centavos OR
  (to_jsonb(NEW)-ARRAY['outstanding_centavos','version'])<>(to_jsonb(OLD)-ARRAY['outstanding_centavos','version'])
  THEN RAISE EXCEPTION 'Invalid settlement transition'; END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_document_guard BEFORE UPDATE OR DELETE ON erp_open_document FOR EACH ROW EXECUTE FUNCTION erp_guard_document_change();
 CREATE FUNCTION erp_check_po_totals() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE p erp_purchase_order%ROWTYPE; q numeric; c numeric;
 BEGIN
  SELECT * INTO STRICT p FROM erp_purchase_order WHERE branch_id=NEW.branch_id AND order_id=NEW.order_id;
  IF NOT EXISTS(SELECT 1 FROM erp_purchase_request x WHERE x.branch_id=p.branch_id AND x.request_id=p.request_id AND x.state='ordered' AND x.supplier_id=p.supplier_id AND x.location_id=p.location_id AND x.item_id=p.item_id AND x.quantity=p.ordered_qty AND x.ceiling_centavos>=p.total_centavos)
  THEN RAISE EXCEPTION 'PO must match approved PR'; END IF;
  SELECT coalesce(sum(quantity),0),coalesce(sum(cost_centavos),0) INTO q,c FROM erp_receiving_report WHERE branch_id=p.branch_id AND order_id=p.order_id;
  IF q<>p.received_qty OR c<>p.received_centavos THEN RAISE EXCEPTION 'PO receipt totals mismatch'; END IF;
  RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER erp_po_totals AFTER INSERT OR UPDATE ON erp_purchase_order DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_po_totals();
 CREATE CONSTRAINT TRIGGER erp_rr_totals AFTER INSERT ON erp_receiving_report DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_po_totals();
 CREATE FUNCTION erp_guard_rr_lineage() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM erp_purchase_order p JOIN erp_stock_movement m ON m.branch_id=p.branch_id AND m.movement_id=NEW.movement_id WHERE p.branch_id=NEW.branch_id AND p.order_id=NEW.order_id AND p.supplier_id=NEW.supplier_id AND m.location_id=p.location_id AND m.item_id=p.item_id AND m.effect_kind='receive' AND m.subject_id=NEW.receipt_id AND m.event_source=NEW.source_id AND m.quantity_delta=NEW.quantity AND m.value_delta_centavos=NEW.cost_centavos AND m.actor=NEW.actor)
  THEN RAISE EXCEPTION 'RR movement lineage mismatch'; END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_rr_lineage BEFORE INSERT ON erp_receiving_report FOR EACH ROW EXECUTE FUNCTION erp_guard_rr_lineage();
 CREATE FUNCTION erp_check_document_totals() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE d erp_open_document%ROWTYPE; a numeric;
 BEGIN
  SELECT * INTO STRICT d FROM erp_open_document WHERE branch_id=NEW.branch_id AND document_id=NEW.document_id;
  SELECT coalesce(sum(amount_centavos),0) INTO a FROM erp_settlement_allocation WHERE branch_id=d.branch_id AND document_id=d.document_id;
  IF d.principal_centavos-d.outstanding_centavos<>a THEN RAISE EXCEPTION 'Document allocation totals mismatch'; END IF;
  IF d.kind='AP' AND NOT EXISTS(SELECT 1 FROM erp_supplier_invoice i JOIN erp_receiving_report rr ON rr.branch_id=i.branch_id AND rr.receipt_id=i.receipt_id AND rr.supplier_id=i.supplier_id WHERE i.branch_id=d.branch_id AND i.invoice_id=d.document_id AND i.supplier_id=d.party_id AND rr.cost_centavos=d.principal_centavos)
  THEN RAISE EXCEPTION 'AP must match accepted RR'; END IF;
  RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER erp_document_totals AFTER INSERT OR UPDATE ON erp_open_document DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_document_totals();
 CREATE CONSTRAINT TRIGGER erp_allocation_totals AFTER INSERT ON erp_settlement_allocation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_document_totals();
 CREATE FUNCTION erp_guard_invoice() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM erp_open_document d JOIN erp_receiving_report rr ON rr.branch_id=d.branch_id AND rr.receipt_id=NEW.receipt_id AND rr.supplier_id=d.party_id WHERE d.branch_id=NEW.branch_id AND d.document_id=NEW.invoice_id AND d.party_id=NEW.supplier_id AND d.kind='AP' AND d.principal_centavos=rr.cost_centavos)
  THEN RAISE EXCEPTION 'Invoice must match positive RR/AP'; END IF;
  RETURN NEW;
 END; $$;
 CREATE TRIGGER erp_invoice_match BEFORE INSERT ON erp_supplier_invoice FOR EACH ROW EXECUTE FUNCTION erp_guard_invoice();
 CREATE TRIGGER erp_receiving_report_immutable BEFORE UPDATE OR DELETE ON erp_receiving_report FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_supplier_invoice_immutable BEFORE UPDATE OR DELETE ON erp_supplier_invoice FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_settlement_allocation_immutable BEFORE UPDATE OR DELETE ON erp_settlement_allocation FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_purchase_request_no_truncate BEFORE TRUNCATE ON erp_purchase_request FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_purchase_order_no_truncate BEFORE TRUNCATE ON erp_purchase_order FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_receiving_report_no_truncate BEFORE TRUNCATE ON erp_receiving_report FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_open_document_no_truncate BEFORE TRUNCATE ON erp_open_document FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_supplier_invoice_no_truncate BEFORE TRUNCATE ON erp_supplier_invoice FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER erp_settlement_allocation_no_truncate BEFORE TRUNCATE ON erp_settlement_allocation FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
