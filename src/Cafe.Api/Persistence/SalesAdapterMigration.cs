using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000700_SalesAdapter")]
public sealed class SalesAdapterMigration : Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE sales_register (
 branch_id uuid NOT NULL REFERENCES branches("Id"), drawer_id uuid NOT NULL, terminal_id uuid NOT NULL, enabled boolean NOT NULL,
 PRIMARY KEY(branch_id,drawer_id), UNIQUE(branch_id,terminal_id), UNIQUE(branch_id,drawer_id,terminal_id));
 CREATE TABLE sales_catalog (
 branch_id uuid NOT NULL, variant_id uuid NOT NULL, revision_id uuid NOT NULL, description text NOT NULL,
 unit_centavos bigint NOT NULL CHECK(unit_centavos>0), location_id uuid NOT NULL,item_id uuid NOT NULL,
 units_per_item numeric(24,6) NOT NULL CHECK(units_per_item>0),enabled boolean NOT NULL,
 PRIMARY KEY(branch_id,variant_id), FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance);
 ALTER TABLE sales_shift ADD FOREIGN KEY(branch_id,drawer_id,terminal_id) REFERENCES sales_register(branch_id,drawer_id,terminal_id);
 ALTER TABLE sales_shift ADD UNIQUE(branch_id,shift_id,custody_epoch,cashier_id,terminal_id);
 CREATE UNIQUE INDEX sales_one_active_terminal ON sales_shift(branch_id,terminal_id) WHERE state<>'Closed';
 CREATE UNIQUE INDEX sales_one_active_cashier ON sales_shift(branch_id,cashier_id) WHERE state<>'Closed';
 ALTER TABLE sales_order ADD UNIQUE(branch_id,sale_id,shift_id);
 ALTER TABLE sessions ADD UNIQUE("Id","ActorId");
 CREATE TABLE sales_approval (
 branch_id uuid NOT NULL,approval_id uuid NOT NULL,shift_id uuid NOT NULL,sale_id uuid,
 action text NOT NULL CHECK(action IN ('close','void','exchange-cancel')),request_digest text NOT NULL CHECK(length(request_digest)=64),
 requested_by uuid NOT NULL,approved_by uuid NOT NULL,approved_session_id uuid NOT NULL,
 expires_at timestamptz NOT NULL,consumed_at timestamptz,
 PRIMARY KEY(branch_id,approval_id), FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift,
 FOREIGN KEY(branch_id,sale_id,shift_id) REFERENCES sales_order(branch_id,sale_id,shift_id),
 FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(approved_session_id,approved_by) REFERENCES sessions("Id","ActorId"),
 CHECK(requested_by<>approved_by),CHECK(consumed_at IS NULL OR consumed_at<=expires_at));
 CREATE FUNCTION sales_guard_approval() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Approval history immutable'; END IF;
 IF OLD.consumed_at IS NOT NULL OR NEW.consumed_at IS NULL OR
  (to_jsonb(NEW)-'consumed_at')<>(to_jsonb(OLD)-'consumed_at') THEN RAISE EXCEPTION 'Approval must be consumed once without editing'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_approval_guard BEFORE UPDATE OR DELETE ON sales_approval FOR EACH ROW EXECUTE FUNCTION sales_guard_approval();
 CREATE TABLE sales_exchange (
 branch_id uuid NOT NULL,exchange_id uuid NOT NULL,shift_id uuid NOT NULL,sale_id uuid NOT NULL,custody_epoch bigint NOT NULL,
 actor_id uuid NOT NULL,terminal_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('Cash','Refund')),
 received_centavos bigint NOT NULL CHECK(received_centavos>=0),change_centavos bigint NOT NULL CHECK(change_centavos>=0),
 applied_centavos bigint NOT NULL CHECK(applied_centavos>0),state text NOT NULL CHECK(state IN ('Pending','Applied','Cancelled')),
 created_at timestamptz NOT NULL,completed_at timestamptz,cancelled_by uuid,cancellation_approval_id uuid,cancellation_reason text,
 PRIMARY KEY(branch_id,exchange_id),
 FOREIGN KEY(branch_id,sale_id,shift_id) REFERENCES sales_order(branch_id,sale_id,shift_id),
 FOREIGN KEY(branch_id,shift_id,custody_epoch,actor_id,terminal_id) REFERENCES sales_shift(branch_id,shift_id,custody_epoch,cashier_id,terminal_id),
 FOREIGN KEY(branch_id,cancelled_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,cancellation_approval_id) REFERENCES sales_approval,
 UNIQUE(branch_id,cancellation_approval_id),
 CHECK((kind='Cash' AND received_centavos-change_centavos=applied_centavos) OR (kind='Refund' AND received_centavos=0 AND change_centavos=applied_centavos)),
 CHECK((state='Pending')=(completed_at IS NULL)),
 CHECK((state='Cancelled')=(cancelled_by IS NOT NULL AND cancellation_approval_id IS NOT NULL AND cancellation_reason IS NOT NULL)),
 CHECK(state='Cancelled' OR (cancelled_by IS NULL AND cancellation_approval_id IS NULL AND cancellation_reason IS NULL)),
 CHECK(cancelled_by IS NULL OR cancelled_by<>actor_id));
 CREATE UNIQUE INDEX sales_one_pending_shift ON sales_exchange(branch_id,shift_id) WHERE state='Pending';
 CREATE UNIQUE INDEX sales_one_pending_sale ON sales_exchange(branch_id,sale_id) WHERE state='Pending';
 CREATE FUNCTION sales_guard_exchange() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Cash exchange history immutable'; END IF;
 IF OLD.state<>'Pending' OR NEW.state NOT IN ('Applied','Cancelled') OR
 (to_jsonb(NEW)-ARRAY['state','completed_at','cancelled_by','cancellation_approval_id','cancellation_reason'])<>
 (to_jsonb(OLD)-ARRAY['state','completed_at','cancelled_by','cancellation_approval_id','cancellation_reason']) THEN
 RAISE EXCEPTION 'Cash exchange intent immutable'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_exchange_guard BEFORE UPDATE OR DELETE ON sales_exchange FOR EACH ROW EXECUTE FUNCTION sales_guard_exchange();
 ALTER TABLE sales_ticket ADD COLUMN delivered_by uuid, ADD COLUMN delivery_source uuid,
 ADD FOREIGN KEY(branch_id,delivered_by) REFERENCES branch_members("BranchId","ActorId"),
 ADD UNIQUE(branch_id,delivery_source),
 ADD CHECK((delivered_at IS NULL)=(delivered_by IS NULL) AND (delivered_at IS NULL)=(delivery_source IS NULL));
 CREATE TRIGGER sales_approval_no_truncate BEFORE TRUNCATE ON sales_approval FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TRIGGER sales_exchange_no_truncate BEFORE TRUNCATE ON sales_exchange FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE UNIQUE INDEX erp_receipt_single_source ON erp_operation_receipt(branch_id,source_event_id);
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
