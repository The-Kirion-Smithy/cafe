using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001000_SalesCartCustody")]
public sealed class SalesCartCustodyMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 ALTER TABLE sales_catalog ADD COLUMN recipe_version_id uuid NULL,
 ADD FOREIGN KEY(branch_id,recipe_version_id) REFERENCES erp_recipe_version(branch_id,version_id);
 CREATE TABLE sales_catalog_revision (
 branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,variant_id uuid NOT NULL,
 snapshot jsonb NOT NULL,PRIMARY KEY(branch_id,revision_id));
 INSERT INTO sales_catalog_revision SELECT branch_id,revision_id,variant_id,to_jsonb(c) FROM sales_catalog c;
 CREATE FUNCTION sales_record_catalog_revision() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Catalog must be disabled, not deleted'; END IF;
 IF TG_OP='UPDATE' AND NEW.revision_id=OLD.revision_id THEN
  IF to_jsonb(NEW)<>to_jsonb(OLD) THEN RAISE EXCEPTION 'Catalog change requires fresh revision'; END IF;
  RETURN NEW;
 END IF;
 INSERT INTO sales_catalog_revision VALUES(NEW.branch_id,NEW.revision_id,NEW.variant_id,to_jsonb(NEW));
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_catalog_revision_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_catalog FOR EACH ROW EXECUTE FUNCTION sales_record_catalog_revision();
 CREATE TRIGGER sales_catalog_revision_immutable BEFORE UPDATE OR DELETE ON sales_catalog_revision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_catalog_revision_no_truncate BEFORE TRUNCATE ON sales_catalog_revision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 ALTER TABLE sales_approval DROP CONSTRAINT sales_approval_action_check;
 ALTER TABLE sales_approval ADD CONSTRAINT sales_approval_action_check CHECK(action IN ('close','void','exchange-cancel','cash-operation'));
 CREATE TABLE sales_drawer_operation (
 branch_id uuid NOT NULL,operation_id uuid NOT NULL,shift_id uuid NOT NULL,custody_epoch bigint NOT NULL,
 actor_id uuid NOT NULL,terminal_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('CashIn','CashOut','Drop')),
 amount_centavos bigint NOT NULL CHECK(amount_centavos>0),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
 state text NOT NULL CHECK(state IN ('Pending','Applied','Cancelled')),approval_id uuid NOT NULL,created_at timestamptz NOT NULL,completed_at timestamptz,cancelled_by uuid,cancellation_reason text,
 PRIMARY KEY(branch_id,operation_id),UNIQUE(branch_id,approval_id),
 FOREIGN KEY(branch_id,shift_id,custody_epoch,actor_id,terminal_id) REFERENCES sales_shift(branch_id,shift_id,custody_epoch,cashier_id,terminal_id),
 FOREIGN KEY(branch_id,approval_id) REFERENCES sales_approval,
 FOREIGN KEY(branch_id,cancelled_by) REFERENCES branch_members("BranchId","ActorId"),
 CHECK((state='Pending')=(completed_at IS NULL)),
 CHECK((state='Cancelled')=(cancelled_by IS NOT NULL AND cancellation_reason IS NOT NULL)),
 CHECK(state='Cancelled' OR (cancelled_by IS NULL AND cancellation_reason IS NULL)),
 CHECK(cancelled_by IS NULL OR cancelled_by<>actor_id),
 CHECK(cancellation_reason IS NULL OR length(trim(cancellation_reason)) BETWEEN 1 AND 500));
 CREATE UNIQUE INDEX sales_one_pending_drawer_operation ON sales_drawer_operation(branch_id,shift_id) WHERE state='Pending';
 CREATE FUNCTION sales_guard_drawer_operation() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Drawer operation history immutable'; END IF;
 IF TG_OP='INSERT' THEN
  PERFORM 1 FROM sales_shift WHERE branch_id=NEW.branch_id AND shift_id=NEW.shift_id AND state='Open' FOR UPDATE;
  IF NOT FOUND OR NEW.state<>'Pending' OR EXISTS(SELECT 1 FROM sales_exchange WHERE branch_id=NEW.branch_id AND shift_id=NEW.shift_id AND state='Pending') THEN RAISE EXCEPTION 'Drawer operation requires open clear custody'; END IF;
  IF NOT EXISTS(SELECT 1 FROM sales_approval WHERE branch_id=NEW.branch_id AND approval_id=NEW.approval_id AND shift_id=NEW.shift_id AND action='cash-operation' AND sale_id IS NULL AND requested_by=NEW.actor_id AND approved_by<>NEW.actor_id AND consumed_at IS NOT NULL AND consumed_at<=expires_at) THEN RAISE EXCEPTION 'Drawer operation approval mismatch'; END IF;
 ELSIF OLD.state<>'Pending' OR NEW.state NOT IN ('Applied','Cancelled') OR (to_jsonb(NEW)-ARRAY['state','completed_at','cancelled_by','cancellation_reason'])<>(to_jsonb(OLD)-ARRAY['state','completed_at','cancelled_by','cancellation_reason']) THEN
  RAISE EXCEPTION 'Drawer operation intent immutable';
 END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_drawer_operation_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_drawer_operation FOR EACH ROW EXECUTE FUNCTION sales_guard_drawer_operation();
 CREATE TRIGGER sales_drawer_operation_no_truncate BEFORE TRUNCATE ON sales_drawer_operation FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE FUNCTION sales_check_drawer_effect() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.state='Applied' AND NOT EXISTS(SELECT 1 FROM sales_cash_movement m WHERE m.branch_id=NEW.branch_id AND m.source_id=NEW.operation_id AND m.shift_id=NEW.shift_id AND m.actor_id=NEW.actor_id AND m.movement_type=NEW.kind AND m.amount_centavos=NEW.amount_centavos AND m.reason=NEW.reason AND m.direction=CASE WHEN NEW.kind='CashIn' THEN 1 ELSE -1 END)
 THEN RAISE EXCEPTION 'Drawer movement lineage mismatch'; END IF;
 IF NEW.state='Cancelled' AND EXISTS(SELECT 1 FROM sales_cash_movement m WHERE m.branch_id=NEW.branch_id AND m.source_id=NEW.operation_id)
 THEN RAISE EXCEPTION 'Cancelled drawer operation has cash effect'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_drawer_effect AFTER UPDATE ON sales_drawer_operation DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_check_drawer_effect();
 CREATE FUNCTION sales_guard_pending_drawer() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF EXISTS(SELECT 1 FROM sales_drawer_operation WHERE branch_id=NEW.branch_id AND shift_id=NEW.shift_id AND state='Pending') THEN RAISE EXCEPTION 'Pending drawer operation must be resolved'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_exchange_no_drawer_pending BEFORE INSERT ON sales_exchange FOR EACH ROW EXECUTE FUNCTION sales_guard_pending_drawer();
 CREATE TRIGGER sales_shift_no_drawer_pending BEFORE UPDATE OF state ON sales_shift FOR EACH ROW WHEN (NEW.state<>'Open') EXECUTE FUNCTION sales_guard_pending_drawer();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
