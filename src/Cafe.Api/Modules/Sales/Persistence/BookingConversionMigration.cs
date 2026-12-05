#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000800_BookingConversion")]
public sealed class BookingConversionMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_booking_conversion (
          branch_id uuid NOT NULL,booking_id uuid NOT NULL,commitment_id uuid NOT NULL,sale_id uuid NOT NULL,
          source_id uuid NOT NULL,release_source_id uuid NOT NULL,reservation_source_id uuid NOT NULL,actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,booking_id),
          UNIQUE(branch_id,commitment_id),UNIQUE(branch_id,sale_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,booking_id) REFERENCES sales_booking,
          FOREIGN KEY(branch_id,commitment_id) REFERENCES sales_booking_stock,
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order,
          CHECK(source_id<>release_source_id AND source_id<>reservation_source_id AND release_source_id<>reservation_source_id));
        CREATE TRIGGER booking_conversion_immutable BEFORE UPDATE OR DELETE ON sales_booking_conversion FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER booking_conversion_no_truncate BEFORE TRUNCATE ON sales_booking_conversion FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_booking_conversion IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_booking_conversion) THEN RAISE EXCEPTION 'Booking sale lineage must be preserved'; END IF; END $$;
        DROP TABLE sales_booking_conversion;
        """);
}
#endif
