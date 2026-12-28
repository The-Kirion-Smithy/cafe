#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000900_InventoryLots")]
public sealed class InventoryLotsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_stock_lot (
          branch_id uuid NOT NULL,lot_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,movement_id uuid NOT NULL,
          lot_code text NOT NULL CHECK(length(lot_code) BETWEEN 1 AND 64),
          initial_quantity numeric(24,6) NOT NULL CHECK(initial_quantity>0 AND initial_quantity<1000000000000000000 AND scale(initial_quantity)<=6),
          manufactured_date date NULL,expiry_date date NULL,
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,lot_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,movement_id,lot_code),
          FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
          FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement,
          CHECK(manufactured_date IS NULL OR expiry_date IS NULL OR expiry_date>=manufactured_date));
        CREATE TABLE erp_stock_lot_depletion (
          branch_id uuid NOT NULL,depletion_id uuid NOT NULL,lot_id uuid NOT NULL,movement_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('consume','waste','return','transfer','adjustment')),
          quantity numeric(24,6) NOT NULL CHECK(quantity>0 AND quantity<1000000000000000000 AND scale(quantity)<=6),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,depletion_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,lot_id) REFERENCES erp_stock_lot,
          FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement);
        CREATE INDEX erp_stock_lot_fefo ON erp_stock_lot(branch_id,expiry_date NULLS LAST,created_at,lot_id);
        CREATE TRIGGER erp_stock_lot_immutable BEFORE UPDATE OR DELETE ON erp_stock_lot FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_stock_lot_no_truncate BEFORE TRUNCATE ON erp_stock_lot FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_stock_lot_depletion_immutable BEFORE UPDATE OR DELETE ON erp_stock_lot_depletion FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_stock_lot_depletion_no_truncate BEFORE TRUNCATE ON erp_stock_lot_depletion FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_stock_lot,erp_stock_lot_depletion IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM erp_stock_lot) THEN RAISE EXCEPTION 'Inventory lot history must be preserved'; END IF; END $$;
        DROP TABLE erp_stock_lot_depletion,erp_stock_lot;
        """);
}
#endif
