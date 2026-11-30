using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001700_Fulfillment")]
public sealed class FulfillmentMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 CREATE TABLE sales_delivery_rate(
 branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,description text NOT NULL CHECK(length(trim(description)) BETWEEN 1 AND 160),
 fee_centavos bigint NOT NULL CHECK(fee_centavos>=0),enabled boolean NOT NULL,PRIMARY KEY(branch_id,revision_id));
 CREATE FUNCTION sales_guard_delivery_rate() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Delivery rate revision immutable'; END IF;
 IF NOT OLD.enabled OR NEW.enabled OR (to_jsonb(NEW)-'enabled')<>(to_jsonb(OLD)-'enabled') THEN RAISE EXCEPTION 'Rate may only be disabled'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_delivery_rate_guard BEFORE UPDATE OR DELETE ON sales_delivery_rate FOR EACH ROW EXECUTE FUNCTION sales_guard_delivery_rate();
 CREATE TRIGGER sales_delivery_rate_no_truncate BEFORE TRUNCATE ON sales_delivery_rate FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE sales_delivery(
 branch_id uuid NOT NULL,sale_id uuid NOT NULL,rate_revision_id uuid NOT NULL,fee_centavos bigint NOT NULL CHECK(fee_centavos>=0),
 recipient text NOT NULL CHECK(length(trim(recipient)) BETWEEN 1 AND 160),contact text NOT NULL CHECK(length(trim(contact)) BETWEEN 1 AND 100),
 address text NOT NULL CHECK(length(trim(address)) BETWEEN 1 AND 500),state text NOT NULL CHECK(state IN ('Pending','Assigned','Dispatched','Delivered','Failed','Cancelled')),
 version bigint NOT NULL CHECK(version>=1),assignee_id uuid,reason text CHECK(reason IS NULL OR length(trim(reason)) BETWEEN 1 AND 500),
 PRIMARY KEY(branch_id,sale_id),FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order,
 FOREIGN KEY(branch_id,rate_revision_id) REFERENCES sales_delivery_rate,FOREIGN KEY(branch_id,assignee_id) REFERENCES branch_members("BranchId","ActorId"),
 CHECK(state NOT IN ('Assigned','Dispatched','Delivered','Failed') OR assignee_id IS NOT NULL));
 CREATE FUNCTION sales_guard_delivery() RETURNS trigger LANGUAGE plpgsql AS $$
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
  OR NOT ((OLD.state IN ('Pending','Assigned') AND NEW.state IN ('Assigned','Cancelled')) OR (OLD.state='Assigned' AND NEW.state='Dispatched') OR (OLD.state='Dispatched' AND NEW.state IN ('Delivered','Failed')))
  OR (NEW.state<>'Assigned' AND NEW.assignee_id IS DISTINCT FROM OLD.assignee_id)
  THEN RAISE EXCEPTION 'Invalid delivery custody transition'; END IF;
 END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_delivery_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_delivery FOR EACH ROW EXECUTE FUNCTION sales_guard_delivery();
 CREATE TRIGGER sales_delivery_no_truncate BEFORE TRUNCATE ON sales_delivery FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE FUNCTION sales_delivery_order_state() RETURNS trigger LANGUAGE plpgsql AS $$
 DECLARE b jsonb; st text; ds text;
 BEGIN
 SELECT bill_snapshot,state INTO b,st FROM sales_order WHERE branch_id=NEW.branch_id AND sale_id=NEW.sale_id;
 IF b->'delivery' IS NULL OR b->'delivery'='null'::jsonb THEN RETURN NULL; END IF;
 SELECT state INTO ds FROM sales_delivery WHERE branch_id=NEW.branch_id AND sale_id=NEW.sale_id;
 IF ds IS NULL OR (st='Fulfilled')<>(ds='Delivered') OR (st='Voided')<>(ds='Cancelled') THEN RAISE EXCEPTION 'Delivery and sale terminal state must agree'; END IF;
 RETURN NULL;
 END; $$;
 CREATE CONSTRAINT TRIGGER sales_delivery_order_guard AFTER INSERT OR UPDATE ON sales_order DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_delivery_order_state();
 CREATE CONSTRAINT TRIGGER sales_delivery_order_effect AFTER INSERT OR UPDATE ON sales_delivery DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION sales_delivery_order_state();
 CREATE TABLE sales_booking_resource(
 branch_id uuid NOT NULL REFERENCES branches("Id"),resource_id uuid NOT NULL,name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 160),
 kind text NOT NULL CHECK(kind IN ('Booking','Event','CoffeeCart')),capacity int NOT NULL CHECK(capacity BETWEEN 1 AND 10000),
 enabled boolean NOT NULL,version bigint NOT NULL CHECK(version>=0),PRIMARY KEY(branch_id,resource_id),UNIQUE(branch_id,resource_id,kind));
 CREATE TABLE sales_booking(
 branch_id uuid NOT NULL,booking_id uuid NOT NULL,resource_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('Booking','Event','CoffeeCart')),
 customer_name text NOT NULL CHECK(length(trim(customer_name)) BETWEEN 1 AND 160),contact text NOT NULL CHECK(length(trim(contact)) BETWEEN 1 AND 100),
 starts_at timestamptz NOT NULL,ends_at timestamptz NOT NULL,headcount int NOT NULL CHECK(headcount BETWEEN 1 AND 10000),
 location text NOT NULL CHECK(length(trim(location)) BETWEEN 1 AND 500),notes text NOT NULL CHECK(length(notes)<=500),
 state text NOT NULL CHECK(state IN ('Reserved','Cancelled')),version bigint NOT NULL CHECK(version>=1),
 PRIMARY KEY(branch_id,booking_id),FOREIGN KEY(branch_id,resource_id,kind) REFERENCES sales_booking_resource(branch_id,resource_id,kind),
 CHECK(ends_at>starts_at AND ends_at-starts_at<=interval '31 days'),
 EXCLUDE USING gist(branch_id WITH =,resource_id WITH =,tstzrange(starts_at,ends_at,'[)') WITH &&) WHERE(state='Reserved'));
 CREATE FUNCTION sales_guard_booking() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Booking history immutable'; END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.state<>'Reserved' OR NEW.version<>1 THEN RAISE EXCEPTION 'New reservation required'; END IF;
 ELSE
  IF OLD.state<>'Reserved' OR OLD.starts_at<=now() OR NEW.version<>OLD.version+1 OR NEW.branch_id<>OLD.branch_id OR NEW.booking_id<>OLD.booking_id OR NEW.kind<>OLD.kind
  OR (NEW.state='Cancelled' AND (to_jsonb(NEW)-ARRAY['state','version'])<>(to_jsonb(OLD)-ARRAY['state','version']))
  THEN RAISE EXCEPTION 'Invalid booking transition'; END IF;
 END IF;
 IF NEW.state='Reserved' AND (NEW.starts_at<now() OR NOT EXISTS(SELECT 1 FROM sales_booking_resource r WHERE r.branch_id=NEW.branch_id AND r.resource_id=NEW.resource_id AND r.kind=NEW.kind AND r.enabled AND r.capacity>=NEW.headcount))
 THEN RAISE EXCEPTION 'Booking resource unavailable or over capacity'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_booking_guard BEFORE INSERT OR UPDATE OR DELETE ON sales_booking FOR EACH ROW EXECUTE FUNCTION sales_guard_booking();
 CREATE TRIGGER sales_booking_no_truncate BEFORE TRUNCATE ON sales_booking FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 CREATE FUNCTION sales_guard_booking_resource() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Resource history immutable'; END IF;
 IF NEW.version<>OLD.version+1 OR NEW.branch_id<>OLD.branch_id OR NEW.resource_id<>OLD.resource_id OR NEW.kind<>OLD.kind
 OR EXISTS(SELECT 1 FROM sales_booking b WHERE b.branch_id=NEW.branch_id AND b.resource_id=NEW.resource_id AND b.state='Reserved' AND b.ends_at>now() AND (NOT NEW.enabled OR NEW.capacity<b.headcount))
 THEN RAISE EXCEPTION 'Resource conflicts with active reservations'; END IF;
 RETURN NEW;
 END; $$;
 CREATE TRIGGER sales_booking_resource_guard BEFORE UPDATE OR DELETE ON sales_booking_resource FOR EACH ROW EXECUTE FUNCTION sales_guard_booking_resource();
 CREATE TRIGGER sales_booking_resource_no_truncate BEFORE TRUNCATE ON sales_booking_resource FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
