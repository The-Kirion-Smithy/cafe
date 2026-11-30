using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002300_OperationalFence")]
public sealed class OperationalFenceMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE OR REPLACE FUNCTION erp_check_stock_result() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE c erp_stock_command%ROWTYPE; a erp_finance_approval%ROWTYPE; n int; q numeric; v numeric; gross numeric; balance_qty numeric; balance_version bigint;
 BEGIN
 SELECT * INTO STRICT c FROM erp_stock_command WHERE branch_id=NEW.branch_id AND request_id=NEW.request_id;
 SELECT * INTO STRICT a FROM erp_finance_approval WHERE branch_id=c.branch_id AND approval_id=c.approval_id;
 IF a.requester_id<>c.requester_id OR a.action<>(CASE WHEN c.kind='supplier_return' THEN 'supplier_return' ELSE 'stock_operation' END) OR a.consumed_at IS NULL
 OR NEW.source_id<>(c.command_json::jsonb->>'sourceId')::uuid
 THEN RAISE EXCEPTION 'Stock result requires exact consumed approval and command'; END IF;
 SELECT count(*),coalesce(sum(quantity_delta),0),coalesce(sum(value_delta_centavos),0),coalesce(sum(abs(value_delta_centavos)),0)
 INTO n,q,v,gross FROM erp_stock_movement WHERE branch_id=NEW.branch_id AND event_source=NEW.source_id AND subject_id=NEW.request_id;
 IF EXISTS(SELECT 1 FROM erp_stock_movement m WHERE m.branch_id=NEW.branch_id AND m.event_source=NEW.source_id AND
 (m.subject_id<>NEW.request_id OR m.actor<>c.requester_id OR m.journal_id IS DISTINCT FROM NEW.journal_id OR m.reserved_delta<>0 OR m.item_id<>(c.command_json::jsonb->'key'->>'itemId')::uuid
 OR (m.effect_kind<>'transfer_in' AND (m.approval_id IS DISTINCT FROM c.approval_id OR m.approved_by IS DISTINCT FROM a.approved_by OR m.location_id<>(c.command_json::jsonb->'key'->>'locationId')::uuid))))
 THEN RAISE EXCEPTION 'Stock movement result lineage mismatch'; END IF;
 IF c.kind='transfer' THEN
  IF n<>2 OR q<>0 OR v<>0 OR NOT EXISTS(SELECT 1 FROM erp_stock_movement o JOIN erp_stock_movement i ON i.branch_id=o.branch_id AND i.event_source=o.event_source AND i.subject_id=o.subject_id
   WHERE o.branch_id=NEW.branch_id AND o.event_source=NEW.source_id AND o.subject_id=NEW.request_id AND o.effect_kind='transfer_out' AND i.effect_kind='transfer_in' AND o.item_id=i.item_id AND o.location_id<>i.location_id
   AND i.location_id=(c.command_json::jsonb->>'destinationLocationId')::uuid AND o.quantity_delta=-(c.command_json::jsonb->>'quantity')::numeric AND i.quantity_delta=-o.quantity_delta AND o.value_delta_centavos<=0 AND i.value_delta_centavos=-o.value_delta_centavos AND i.approval_id IS NULL)
  THEN RAISE EXCEPTION 'Transfer requires exact opposite legs'; END IF;
 ELSE
  IF (c.kind='count' AND n>1) OR (c.kind<>'count' AND n<>1) OR q>0 OR v>0 OR EXISTS(SELECT 1 FROM erp_stock_movement m WHERE m.branch_id=NEW.branch_id AND m.event_source=NEW.source_id AND m.effect_kind<>c.kind)
  THEN RAISE EXCEPTION 'Invalid stock operation movement'; END IF;
 END IF;
 IF c.kind IN ('waste','supplier_return') AND q<>-(c.command_json::jsonb->>'quantity')::numeric THEN RAISE EXCEPTION 'Stock result quantity differs from approved command'; END IF;
 IF c.kind='count' THEN
  SELECT quantity,version INTO STRICT balance_qty,balance_version FROM erp_stock_balance WHERE branch_id=c.branch_id AND item_id=(c.command_json::jsonb->'key'->>'itemId')::uuid AND location_id=(c.command_json::jsonb->'key'->>'locationId')::uuid;
  IF balance_qty<>(c.command_json::jsonb->>'quantity')::numeric OR balance_version<>(c.command_json::jsonb->>'expectedVersion')::bigint+n THEN RAISE EXCEPTION 'Count result does not match approved target and version'; END IF;
 END IF;
 IF (gross=0)<>(NEW.journal_id IS NULL) THEN RAISE EXCEPTION 'Monetary stock effect requires journal; zero cost no journal'; END IF;
 IF NEW.journal_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.journal_id=NEW.journal_id AND j.source_event_id=NEW.source_id AND j.subject_id=NEW.request_id AND j.actor=c.requester_id AND j.approval_id=c.approval_id AND j.approved_by=a.approved_by AND j.created_xid=pg_current_xact_id() AND
 (SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=j.branch_id AND journal_id=j.journal_id)=(CASE WHEN c.kind='transfer' THEN gross/2 ELSE gross END))
 THEN RAISE EXCEPTION 'Stock journal must match exact effect'; END IF;
 RETURN NULL;
 END $$;

 CREATE FUNCTION platform_effective_attendance_conflict(b uuid,e uuid,a uuid,starts timestamptz,ends timestamptz) RETURNS boolean LANGUAGE sql AS $$
 SELECT EXISTS(SELECT 1 FROM platform_attendance p LEFT JOIN platform_attendance_decision d ON d.branch_id=p.branch_id AND d.attendance_id=p.attendance_id AND d.approved LEFT JOIN platform_attendance_correction c ON c.branch_id=d.branch_id AND c.correction_id=d.correction_id
 WHERE p.branch_id=b AND p.employee_id=e AND p.attendance_id<>a AND tstzrange(coalesce(c.proposed_in,p.clock_in),coalesce(c.proposed_out,p.clock_out),'[)') && tstzrange(starts,ends,'[)'));
 $$;
 CREATE FUNCTION platform_guard_effective_punch() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 PERFORM 1 FROM platform_employee WHERE branch_id=NEW.branch_id AND employee_id=NEW.employee_id FOR UPDATE;
 IF platform_effective_attendance_conflict(NEW.branch_id,NEW.employee_id,NEW.attendance_id,NEW.clock_in,NEW.clock_out) THEN RAISE EXCEPTION 'Effective attendance overlaps'; END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_effective_punch BEFORE INSERT OR UPDATE ON platform_attendance FOR EACH ROW EXECUTE FUNCTION platform_guard_effective_punch();
 CREATE FUNCTION platform_guard_effective_correction() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE e uuid; starts timestamptz; ends timestamptz;
 BEGIN
 IF NOT NEW.approved THEN RETURN NEW; END IF;
 SELECT a.employee_id,c.proposed_in,c.proposed_out INTO STRICT e,starts,ends FROM platform_attendance_correction c JOIN platform_attendance a USING(branch_id,attendance_id) WHERE c.branch_id=NEW.branch_id AND c.correction_id=NEW.correction_id;
 PERFORM 1 FROM platform_employee WHERE branch_id=NEW.branch_id AND employee_id=e FOR UPDATE;
 IF platform_effective_attendance_conflict(NEW.branch_id,e,NEW.attendance_id,starts,ends) THEN RAISE EXCEPTION 'Effective attendance correction overlaps'; END IF;
 RETURN NEW;
 END $$;
 CREATE TRIGGER platform_effective_correction BEFORE INSERT ON platform_attendance_decision FOR EACH ROW EXECUTE FUNCTION platform_guard_effective_correction();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
