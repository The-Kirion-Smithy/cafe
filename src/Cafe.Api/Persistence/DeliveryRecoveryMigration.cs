using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001900_DeliveryRecovery")]
public sealed class DeliveryRecoveryMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE OR REPLACE FUNCTION sales_guard_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Delivery custody immutable'; END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.state<>'Pending' OR NEW.version<>1 OR NEW.assignee_id IS NOT NULL OR NEW.reason IS NOT NULL
  OR NOT EXISTS(SELECT 1 FROM sales_order o JOIN sales_delivery_rate r ON r.branch_id=o.branch_id AND r.revision_id=NEW.rate_revision_id
   WHERE o.branch_id=NEW.branch_id AND o.sale_id=NEW.sale_id AND r.enabled AND r.fee_centavos=NEW.fee_centavos
   AND (o.bill_snapshot->'delivery'->>'rateRevisionId')::uuid=NEW.rate_revision_id AND (o.bill_snapshot->'delivery'->>'feeCentavos')::bigint=NEW.fee_centavos)
  THEN RAISE EXCEPTION 'Delivery must match frozen sale and rate'; END IF;
 ELSE
  IF NEW.version<>OLD.version+1 OR (to_jsonb(NEW)-ARRAY['state','version','assignee_id','reason'])<>(to_jsonb(OLD)-ARRAY['state','version','assignee_id','reason'])
  OR NOT ((OLD.state IN ('Pending','Assigned') AND NEW.state IN ('Assigned','Cancelled')) OR (OLD.state='Assigned' AND NEW.state='Dispatched') OR (OLD.state='Failed' AND NEW.state='Assigned' AND NEW.assignee_id IS NOT NULL AND NEW.reason IS NOT NULL) OR (OLD.state='Dispatched' AND NEW.state IN ('Delivered','Failed')))
  OR (NEW.state<>'Assigned' AND NEW.assignee_id IS DISTINCT FROM OLD.assignee_id)
  THEN RAISE EXCEPTION 'Invalid delivery custody transition'; END IF;
 END IF;
 RETURN NEW;
 END; $$;

 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
