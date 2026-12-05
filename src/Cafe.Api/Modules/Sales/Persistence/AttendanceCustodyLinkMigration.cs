#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261204003100_AttendanceCustodyLink")]
public sealed class AttendanceCustodyLinkMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- R04-D35: Distinct-but-linked snapshot of employee attendance state at cashier shift open.
        -- Attendance alone NEVER grants sales:open/close drawer custody and closing attendance NEVER closes a shift.
        CREATE TABLE sales_shift_attendance_link (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          link_id uuid NOT NULL,
          shift_id uuid NOT NULL,
          cashier_actor_id uuid NOT NULL,
          employee_id uuid NULL,
          attendance_id uuid NULL,
          clocked_in_at_shift_open boolean NOT NULL,
          custody_authority_distinct boolean NOT NULL DEFAULT true CHECK(custody_authority_distinct),
          linked_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, link_id),
          UNIQUE(branch_id, shift_id),
          CHECK(NOT clocked_in_at_shift_open OR (employee_id IS NOT NULL AND attendance_id IS NOT NULL)),
          FOREIGN KEY(branch_id, shift_id) REFERENCES sales_shift(branch_id, shift_id),
          FOREIGN KEY(branch_id, employee_id) REFERENCES platform_employee(branch_id, employee_id),
          FOREIGN KEY(branch_id, attendance_id) REFERENCES platform_attendance(branch_id, attendance_id)
        );
        CREATE TRIGGER sales_shift_attendance_link_immutable BEFORE UPDATE OR DELETE ON sales_shift_attendance_link FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_shift_attendance_link_no_truncate BEFORE TRUNCATE ON sales_shift_attendance_link FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        LOCK TABLE sales_shift_attendance_link IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_shift_attendance_link) THEN
            RAISE EXCEPTION 'Shift attendance linkage history must be preserved';
          END IF;
        END $$;
        DROP TABLE sales_shift_attendance_link;
        """);
}
#endif
