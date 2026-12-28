#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;

// New ERP development capability, not a change to restricted Platform grants or bindings.
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000100_PurchasingUnits")]
public sealed class PurchasingUnitsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_purchasing_unit (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,item_id uuid NOT NULL,supplier_id uuid NULL,
          name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 160),
          base_unit text NOT NULL CHECK(base_unit IN ('g','ml','each')),
          base_quantity numeric(24,6) NOT NULL CHECK(base_quantity>0),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,revision_id,item_id),
          CHECK(source_id=revision_id),FOREIGN KEY(branch_id,item_id) REFERENCES erp_item,
          FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party);
        CREATE TABLE erp_purchasing_unit_retirement (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,source_id uuid NOT NULL,actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,revision_id) REFERENCES erp_purchasing_unit);
        CREATE TABLE erp_purchasing_unit_use (
          branch_id uuid NOT NULL,source_id uuid NOT NULL,document_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('request','order','receipt')),item_id uuid NOT NULL,revision_id uuid NOT NULL,
          entered_quantity numeric(24,6) NOT NULL CHECK(entered_quantity>0),
          base_quantity numeric(24,6) NOT NULL CHECK(base_quantity>0),
          PRIMARY KEY(branch_id,kind,document_id,item_id),
          FOREIGN KEY(branch_id,revision_id,item_id) REFERENCES erp_purchasing_unit(branch_id,revision_id,item_id));
        CREATE TRIGGER purchasing_unit_immutable BEFORE UPDATE OR DELETE ON erp_purchasing_unit FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER purchasing_unit_no_truncate BEFORE TRUNCATE ON erp_purchasing_unit FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER purchasing_retirement_immutable BEFORE UPDATE OR DELETE ON erp_purchasing_unit_retirement FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER purchasing_retirement_no_truncate BEFORE TRUNCATE ON erp_purchasing_unit_retirement FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER purchasing_use_immutable BEFORE UPDATE OR DELETE ON erp_purchasing_unit_use FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER purchasing_use_no_truncate BEFORE TRUNCATE ON erp_purchasing_unit_use FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_purchasing_unit_use,erp_purchasing_unit_retirement,erp_purchasing_unit IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
        IF EXISTS(SELECT 1 FROM erp_purchasing_unit) THEN RAISE EXCEPTION 'Purchasing unit history must be preserved'; END IF;
        END $$;
        DROP TABLE erp_purchasing_unit_use,erp_purchasing_unit_retirement,erp_purchasing_unit;
        """);
}
#endif
