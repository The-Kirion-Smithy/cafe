#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261204003200_OrderThermalPrintJobs")]
public sealed class OrderThermalPrintJobsMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        DO $$
        DECLARE r record;
        BEGIN
          FOR r IN
            SELECT conname FROM pg_constraint
            WHERE conrelid = 'sales_thermal_print_job'::regclass AND contype = 'c'
              AND pg_get_constraintdef(oid) LIKE '%document_kind%'
          LOOP
            EXECUTE format('ALTER TABLE sales_thermal_print_job DROP CONSTRAINT %I', r.conname);
          END LOOP;
        END $$;

        ALTER TABLE sales_thermal_print_job
          ADD CONSTRAINT sales_thermal_print_job_document_kind_check
            CHECK(document_kind IN ('ShiftClose','CustomerReceipt','KitchenTicket','TestPrint')),
          ADD CONSTRAINT sales_thermal_print_job_kind_refs_check
            CHECK((document_kind <> 'ShiftClose' OR (shift_id IS NOT NULL AND summary_id IS NOT NULL AND sale_id IS NULL))
              AND (document_kind <> 'TestPrint' OR (NOT is_reprint AND copy_number = 0 AND shift_id IS NULL AND sale_id IS NULL AND summary_id IS NULL))
              AND (document_kind NOT IN ('CustomerReceipt','KitchenTicket') OR (sale_id IS NOT NULL AND shift_id IS NULL AND summary_id IS NULL)));

        CREATE UNIQUE INDEX sales_order_print_copy_unique
          ON sales_thermal_print_job(branch_id, sale_id, document_kind, copy_number)
          WHERE sale_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        LOCK TABLE sales_thermal_print_job IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_thermal_print_job WHERE document_kind = 'KitchenTicket') THEN
            RAISE EXCEPTION 'KitchenTicket thermal print history must be preserved';
          END IF;
        END $$;
        DROP INDEX IF EXISTS sales_order_print_copy_unique;
        """);
}
#endif
