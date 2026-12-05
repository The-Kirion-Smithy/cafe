#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Erp;

[DbContext(typeof(CafeDbContext))]
[Migration("20261205000100_CanonicalVarianceReceipt")]
public sealed class CanonicalVarianceReceiptMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- Counters now represent actual accepted quantity and cost, not capped commitment.
        -- All original PO and receipt lineage/immutability triggers remain installed.
        DO $$ DECLARE r record; n integer := 0;
        BEGIN
          FOR r IN SELECT conname FROM pg_constraint
            WHERE conrelid='erp_purchase_order'::regclass AND contype='c'
              AND (position('received_qty' in pg_get_constraintdef(oid))>0
                OR position('received_centavos' in pg_get_constraintdef(oid))>0)
          LOOP
            EXECUTE format('ALTER TABLE erp_purchase_order DROP CONSTRAINT %I',r.conname);
            n := n+1;
          END LOOP;
          IF n<>3 THEN RAISE EXCEPTION 'Unexpected PO received-counter constraints: %',n; END IF;
        END $$;
        ALTER TABLE erp_purchase_order ADD CONSTRAINT erp_po_actual_receipts_nonnegative
          CHECK(received_qty>=0 AND received_centavos>=0);

        -- New receipt inserts must either have exact variance evidence or remain an ordinary in-order receipt.
        CREATE FUNCTION erp_guard_canonical_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE p erp_purchase_order%ROWTYPE; v erp_receiving_variance%ROWTYPE; q numeric; c numeric;
        BEGIN
          SELECT * INTO STRICT p FROM erp_purchase_order WHERE branch_id=NEW.branch_id AND order_id=NEW.order_id FOR UPDATE;
          IF NEW.supplier_id IS DISTINCT FROM p.supplier_id THEN RAISE EXCEPTION 'Receipt supplier differs from PO'; END IF;
          IF NOT EXISTS(SELECT 1 FROM erp_stock_movement x WHERE x.branch_id=NEW.branch_id
              AND x.movement_id=NEW.movement_id AND x.location_id=p.location_id AND x.item_id=p.item_id
              AND x.event_source=NEW.source_id AND x.subject_id=NEW.receipt_id AND x.effect_kind='receive'
              AND x.quantity_delta=NEW.quantity AND x.value_delta_centavos=NEW.cost_centavos
              AND x.actor=NEW.actor AND (NEW.cost_centavos=0 OR x.journal_id IS NOT NULL))
          THEN RAISE EXCEPTION 'Receipt lacks exact stock movement lineage'; END IF;
          SELECT * INTO v FROM erp_receiving_variance WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id;
          IF FOUND THEN
            IF (v.order_id,v.actual_qty,v.actual_cost_centavos,v.movement_id,v.actor,v.business_date)
               IS DISTINCT FROM (NEW.order_id,NEW.quantity,NEW.cost_centavos,NEW.movement_id,NEW.actor,NEW.business_date)
            THEN RAISE EXCEPTION 'Variance receipt lineage mismatch'; END IF;
            IF NOT EXISTS(SELECT 1 FROM erp_stock_movement x WHERE x.branch_id=v.branch_id AND x.movement_id=v.movement_id AND x.journal_id IS NOT DISTINCT FROM v.journal_id)
            THEN RAISE EXCEPTION 'Variance receipt journal mismatch'; END IF;
            IF v.exceeded_tolerance AND NOT EXISTS(
              SELECT 1 FROM erp_receiving_variance_approval a
              WHERE a.branch_id=v.branch_id AND a.approval_id=v.approval_id AND a.order_id=v.order_id
                AND a.receipt_id=v.receipt_id AND a.actual_qty=v.actual_qty AND a.actual_cost_centavos=v.actual_cost_centavos
                AND a.requested_by=v.actor AND a.approved_by<>v.actor)
            THEN RAISE EXCEPTION 'Variance approval lineage mismatch'; END IF;
          ELSE
            SELECT coalesce(sum(quantity),0),coalesce(sum(cost_centavos),0) INTO q,c
              FROM erp_receiving_report WHERE branch_id=NEW.branch_id AND order_id=NEW.order_id;
            IF q+NEW.quantity>p.ordered_qty THEN RAISE EXCEPTION 'Ordinary receipt exceeds PO quantity'; END IF;
            IF NOT EXISTS(SELECT 1 FROM erp_receiving_variance x WHERE x.branch_id=p.branch_id AND x.order_id=p.order_id)
               AND (c+NEW.cost_centavos>p.total_centavos OR (q+NEW.quantity=p.ordered_qty AND c+NEW.cost_centavos<>p.total_centavos))
            THEN RAISE EXCEPTION 'Ordinary receipt violates PO commitment'; END IF;
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER erp_rr_canonical_guard BEFORE INSERT ON erp_receiving_report
          FOR EACH ROW EXECUTE FUNCTION erp_guard_canonical_receipt();

        CREATE FUNCTION erp_check_variance_canonical() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS(SELECT 1 FROM erp_receiving_report r WHERE r.branch_id=NEW.branch_id AND r.receipt_id=NEW.receipt_id
             AND r.order_id=NEW.order_id AND r.quantity=NEW.actual_qty AND r.cost_centavos=NEW.actual_cost_centavos
             AND r.movement_id=NEW.movement_id AND r.actor=NEW.actor AND r.business_date=NEW.business_date)
          THEN RAISE EXCEPTION 'Variance must have exact canonical receipt'; END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER erp_variance_canonical AFTER INSERT ON erp_receiving_variance
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION erp_check_variance_canonical();

        -- Refuse ambiguous historical invoice/return combinations; retain all original records.
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_three_way_match t JOIN erp_supplier_invoice i USING(branch_id,receipt_id))
             OR EXISTS(SELECT 1 FROM erp_three_way_match t JOIN erp_supplier_return r USING(branch_id,receipt_id))
          THEN RAISE EXCEPTION 'Historical receipt disposition conflict requires reconciliation'; END IF;
        END $$;
        CREATE UNIQUE INDEX erp_three_way_match_receipt_once ON erp_three_way_match(branch_id,receipt_id);
        CREATE FUNCTION erp_guard_receipt_single_disposition() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          PERFORM 1 FROM erp_receiving_report r JOIN erp_purchase_order p USING(branch_id,order_id)
            WHERE r.branch_id=NEW.branch_id AND r.receipt_id=NEW.receipt_id FOR UPDATE OF p;
          IF NOT FOUND THEN RAISE EXCEPTION 'Canonical receipt required'; END IF;
          IF EXISTS(SELECT 1 FROM erp_supplier_invoice WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id)
             OR EXISTS(SELECT 1 FROM erp_three_way_match WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id)
             OR EXISTS(SELECT 1 FROM erp_supplier_return WHERE branch_id=NEW.branch_id AND receipt_id=NEW.receipt_id)
          THEN RAISE EXCEPTION 'Receipt already invoiced or returned'; END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER erp_invoice_single_disposition BEFORE INSERT ON erp_supplier_invoice FOR EACH ROW EXECUTE FUNCTION erp_guard_receipt_single_disposition();
        CREATE TRIGGER erp_three_way_single_disposition BEFORE INSERT ON erp_three_way_match FOR EACH ROW EXECUTE FUNCTION erp_guard_receipt_single_disposition();
        CREATE TRIGGER erp_return_single_disposition BEFORE INSERT ON erp_supplier_return FOR EACH ROW EXECUTE FUNCTION erp_guard_receipt_single_disposition();

        -- Historical repair: require exact existing movement and approval evidence; never repost stock or journals.
        DO $$ BEGIN
          IF EXISTS(
            SELECT 1 FROM erp_receiving_variance v
            JOIN erp_purchase_order p USING(branch_id,order_id)
            LEFT JOIN erp_stock_movement x ON x.branch_id=v.branch_id AND x.movement_id=v.movement_id
            WHERE x.movement_id IS NULL OR x.subject_id IS DISTINCT FROM v.receipt_id
               OR x.effect_kind IS DISTINCT FROM 'receive' OR x.quantity_delta IS DISTINCT FROM v.actual_qty
               OR x.value_delta_centavos IS DISTINCT FROM v.actual_cost_centavos OR x.actor IS DISTINCT FROM v.actor
               OR x.location_id IS DISTINCT FROM p.location_id OR x.item_id IS DISTINCT FROM p.item_id
               OR x.journal_id IS DISTINCT FROM v.journal_id
               OR (v.exceeded_tolerance AND NOT EXISTS(SELECT 1 FROM erp_receiving_variance_approval a
                   WHERE a.branch_id=v.branch_id AND a.approval_id=v.approval_id AND a.order_id=v.order_id
                     AND a.receipt_id=v.receipt_id AND a.actual_qty=v.actual_qty AND a.actual_cost_centavos=v.actual_cost_centavos
                     AND a.requested_by=v.actor AND a.approved_by<>v.actor))
          ) THEN RAISE EXCEPTION 'Historical variance lacks exact movement or approval lineage'; END IF;
        END $$;
        INSERT INTO erp_receiving_report(branch_id,receipt_id,order_id,supplier_id,quantity,cost_centavos,movement_id,source_id,actor,business_date,created_at)
          SELECT v.branch_id,v.receipt_id,v.order_id,p.supplier_id,v.actual_qty,v.actual_cost_centavos,v.movement_id,x.event_source,v.actor,v.business_date,v.created_at
          FROM erp_receiving_variance v JOIN erp_purchase_order p USING(branch_id,order_id)
          JOIN erp_stock_movement x ON x.branch_id=v.branch_id AND x.movement_id=v.movement_id
          WHERE NOT EXISTS(SELECT 1 FROM erp_receiving_report r WHERE r.branch_id=v.branch_id AND r.receipt_id=v.receipt_id);
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_receiving_variance v JOIN erp_receiving_report r USING(branch_id,receipt_id)
            WHERE (v.order_id,v.actual_qty,v.actual_cost_centavos,v.movement_id,v.actor,v.business_date)
              IS DISTINCT FROM (r.order_id,r.quantity,r.cost_centavos,r.movement_id,r.actor,r.business_date))
          THEN RAISE EXCEPTION 'Historical canonical receipt disagrees with variance'; END IF;
        END $$;
        WITH totals AS (SELECT branch_id,order_id,sum(quantity) q,sum(cost_centavos) c FROM erp_receiving_report GROUP BY branch_id,order_id)
        UPDATE erp_purchase_order p SET received_qty=t.q,received_centavos=t.c::bigint,version=p.version+1
          FROM totals t WHERE p.branch_id=t.branch_id AND p.order_id=t.order_id
            AND (p.received_qty,p.received_centavos) IS DISTINCT FROM (t.q,t.c);
        """);

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified pre-migration backup; receipt history must not be discarded.");
}
#endif
