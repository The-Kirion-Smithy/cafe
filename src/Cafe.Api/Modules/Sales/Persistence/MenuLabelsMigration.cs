#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000700_MenuLabels")]
public sealed class MenuLabelsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_menu_label (
          branch_id uuid NOT NULL REFERENCES branches("Id"),variant_id uuid NOT NULL,revision_id uuid NOT NULL,prior_revision_id uuid NULL,
          product_name text NOT NULL CHECK(length(trim(product_name)) BETWEEN 1 AND 160),category text NOT NULL CHECK(length(trim(category)) BETWEEN 1 AND 160),
          size text NOT NULL CHECK(length(trim(size)) BETWEEN 1 AND 80),sku text NULL,barcode text NULL,actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,variant_id,revision_id),
          FOREIGN KEY(branch_id,variant_id,prior_revision_id) REFERENCES sales_menu_label(branch_id,variant_id,revision_id),
          CHECK(sku IS NULL OR sku ~ '^[A-Z0-9._:/-]{1,64}$'),CHECK(barcode IS NULL OR barcode ~ '^[A-Z0-9._:/-]{1,64}$'));
        CREATE UNIQUE INDEX menu_label_successor ON sales_menu_label(branch_id,variant_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE FUNCTION menu_label_unique_current() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_menu_label a JOIN sales_menu_label b ON a.branch_id=b.branch_id AND a.variant_id<>b.variant_id
            AND ((a.sku IS NOT NULL AND a.sku=b.sku) OR (a.barcode IS NOT NULL AND a.barcode=b.barcode))
            WHERE a.branch_id=NEW.branch_id AND NOT EXISTS(SELECT 1 FROM sales_menu_label n WHERE n.branch_id=a.branch_id AND n.prior_revision_id=a.revision_id)
            AND NOT EXISTS(SELECT 1 FROM sales_menu_label n WHERE n.branch_id=b.branch_id AND n.prior_revision_id=b.revision_id))
          THEN RAISE EXCEPTION 'Current SKU or barcode already assigned'; END IF; RETURN NEW;
        END $$;
        CREATE CONSTRAINT TRIGGER menu_label_unique AFTER INSERT ON sales_menu_label DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION menu_label_unique_current();
        CREATE TRIGGER menu_label_immutable BEFORE UPDATE OR DELETE ON sales_menu_label FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER menu_label_no_truncate BEFORE TRUNCATE ON sales_menu_label FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_menu_label IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_menu_label) THEN RAISE EXCEPTION 'Menu label history must be preserved'; END IF; END $$;
        DROP TABLE sales_menu_label;DROP FUNCTION menu_label_unique_current();
        """);
}
#endif
