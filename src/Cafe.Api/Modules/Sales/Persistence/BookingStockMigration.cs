#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000200_BookingStock")]
public sealed class BookingStockMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_booking_stock (
          branch_id uuid NOT NULL,commitment_id uuid NOT NULL,booking_id uuid NOT NULL,revision_id uuid NOT NULL,
          snapshot jsonb NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),
          PRIMARY KEY(branch_id,commitment_id),
          FOREIGN KEY(branch_id,booking_id) REFERENCES sales_booking,
          FOREIGN KEY(branch_id,revision_id) REFERENCES sales_catalog_revision,
          FOREIGN KEY(branch_id,commitment_id) REFERENCES erp_reservation_order(branch_id,order_id));
        CREATE TABLE sales_booking_stock_release (
          branch_id uuid NOT NULL,commitment_id uuid NOT NULL,source_id uuid NOT NULL,actor uuid NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),created_at timestamptz NOT NULL DEFAULT now(),
          PRIMARY KEY(branch_id,commitment_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,commitment_id) REFERENCES sales_booking_stock);
        CREATE TRIGGER booking_stock_immutable BEFORE UPDATE OR DELETE ON sales_booking_stock FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER booking_stock_no_truncate BEFORE TRUNCATE ON sales_booking_stock FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER booking_release_immutable BEFORE UPDATE OR DELETE ON sales_booking_stock_release FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER booking_release_no_truncate BEFORE TRUNCATE ON sales_booking_stock_release FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_booking_stock,sales_booking_stock_release IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_booking_stock) THEN RAISE EXCEPTION 'Booking stock history must be preserved'; END IF; END $$;
        DROP TABLE sales_booking_stock_release,sales_booking_stock;
        """);
}
#endif
