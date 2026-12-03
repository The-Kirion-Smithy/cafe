using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130002200_ErpResultFence")]
public sealed class ErpResultFenceMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE FUNCTION erp_check_stock_result() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE c erp_stock_command%ROWTYPE; a erp_finance_approval%ROWTYPE; n int; q numeric; v numeric; gross numeric;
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
 IF (gross=0)<>(NEW.journal_id IS NULL) THEN RAISE EXCEPTION 'Monetary stock effect requires journal; zero cost no journal'; END IF;
 IF NEW.journal_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM erp_journal j WHERE j.branch_id=NEW.branch_id AND j.journal_id=NEW.journal_id AND j.source_event_id=NEW.source_id AND j.subject_id=NEW.request_id AND j.actor=c.requester_id AND j.approval_id=c.approval_id AND j.approved_by=a.approved_by AND j.created_xid=pg_current_xact_id() AND
 (SELECT sum(debit_centavos) FROM erp_journal_line WHERE branch_id=j.branch_id AND journal_id=j.journal_id)=(CASE WHEN c.kind='transfer' THEN gross/2 ELSE gross END))
 THEN RAISE EXCEPTION 'Stock journal must match exact effect'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER erp_stock_result_lineage AFTER INSERT ON erp_stock_command_result DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_stock_result();
 CREATE FUNCTION erp_check_batch_order_complete() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF NEW.kind='order' AND (SELECT count(*) FROM erp_procurement_batch_line WHERE branch_id=NEW.branch_id AND batch_id=NEW.batch_id)<>(SELECT count(*) FROM erp_procurement_batch_line WHERE branch_id=NEW.branch_id AND batch_id=NEW.parent_id)
 THEN RAISE EXCEPTION 'Order batch must cover every request line'; END IF;
 RETURN NULL;
 END $$;
 CREATE CONSTRAINT TRIGGER erp_batch_order_complete AFTER INSERT ON erp_procurement_batch DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_batch_order_complete();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
