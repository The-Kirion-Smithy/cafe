#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261204003000_ReservationsAndTables")]
public sealed class ReservationsAndTablesMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- R04-D31: Simple cafe table workspace (Available, Reserved, Occupied, AwaitingCleaning; no floor-plan designer)
        CREATE TABLE sales_cafe_table (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          table_id uuid NOT NULL,
          label text NOT NULL CHECK(length(trim(label)) BETWEEN 1 AND 40),
          seats integer NOT NULL CHECK(seats BETWEEN 1 AND 50),
          status text NOT NULL CHECK(status IN ('Available','Reserved','Occupied','AwaitingCleaning')),
          active_draft_id uuid NULL,
          active_reservation_id uuid NULL,
          enabled boolean NOT NULL DEFAULT true,
          version bigint NOT NULL DEFAULT 0 CHECK(version >= 0),
          updated_by uuid NOT NULL,
          updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, table_id),
          UNIQUE(branch_id, label),
          FOREIGN KEY(branch_id, active_draft_id) REFERENCES sales_order_draft(branch_id, draft_id),
          FOREIGN KEY(branch_id, updated_by) REFERENCES branch_members("BranchId", "ActorId")
        );

        -- R04-D30 & R04-D32: Practical cafe reservations linked optionally to table & sales_booking (advance orders/deposits/stock)
        CREATE TABLE sales_cafe_reservation (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          reservation_id uuid NOT NULL,
          customer_name text NOT NULL CHECK(length(trim(customer_name)) BETWEEN 1 AND 120),
          contact_info text NOT NULL CHECK(length(trim(contact_info)) BETWEEN 1 AND 120),
          reserved_for timestamptz NOT NULL,
          guest_count integer NOT NULL CHECK(guest_count BETWEEN 1 AND 100),
          table_id uuid NULL,
          booking_id uuid NULL,
          status text NOT NULL CHECK(status IN ('Pending','Confirmed','Seated','Completed','Cancelled','NoShow')),
          notes text NULL CHECK(notes IS NULL OR length(trim(notes)) <= 300),
          cancellation_reason text NULL CHECK(cancellation_reason IS NULL OR length(trim(cancellation_reason)) BETWEEN 1 AND 300),
          cancelled_by uuid NULL,
          version bigint NOT NULL DEFAULT 0 CHECK(version >= 0),
          created_by uuid NOT NULL,
          updated_by uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, reservation_id),
          CHECK(status NOT IN ('Cancelled','NoShow') OR cancellation_reason IS NOT NULL),
          FOREIGN KEY(branch_id, table_id) REFERENCES sales_cafe_table(branch_id, table_id),
          FOREIGN KEY(branch_id, booking_id) REFERENCES sales_booking(branch_id, booking_id),
          FOREIGN KEY(branch_id, created_by) REFERENCES branch_members("BranchId", "ActorId"),
          FOREIGN KEY(branch_id, updated_by) REFERENCES branch_members("BranchId", "ActorId")
        );
        CREATE INDEX sales_cafe_reservation_when ON sales_cafe_reservation(branch_id, reserved_for, status);

        CREATE TABLE sales_table_transfer_log (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          transfer_id uuid NOT NULL,
          from_table_id uuid NOT NULL,
          to_table_id uuid NOT NULL CHECK(to_table_id <> from_table_id),
          draft_id uuid NULL,
          reservation_id uuid NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 300),
          actor uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, transfer_id),
          UNIQUE(branch_id, source_id),
          FOREIGN KEY(branch_id, from_table_id) REFERENCES sales_cafe_table(branch_id, table_id),
          FOREIGN KEY(branch_id, to_table_id) REFERENCES sales_cafe_table(branch_id, table_id),
          FOREIGN KEY(branch_id, draft_id) REFERENCES sales_order_draft(branch_id, draft_id),
          FOREIGN KEY(branch_id, reservation_id) REFERENCES sales_cafe_reservation(branch_id, reservation_id)
        );
        CREATE TRIGGER sales_table_transfer_log_immutable BEFORE UPDATE OR DELETE ON sales_table_transfer_log FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_table_transfer_log_no_truncate BEFORE TRUNCATE ON sales_table_transfer_log FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_draft_split_log (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          split_id uuid NOT NULL,
          parent_draft_id uuid NOT NULL,
          child_draft_ids jsonb NOT NULL CHECK(jsonb_typeof(child_draft_ids) = 'array' AND jsonb_array_length(child_draft_ids) BETWEEN 2 AND 10),
          actor uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, split_id),
          UNIQUE(branch_id, parent_draft_id),
          UNIQUE(branch_id, source_id),
          FOREIGN KEY(branch_id, parent_draft_id) REFERENCES sales_order_draft(branch_id, draft_id)
        );
        CREATE TRIGGER sales_draft_split_log_immutable BEFORE UPDATE OR DELETE ON sales_draft_split_log FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_draft_split_log_no_truncate BEFORE TRUNCATE ON sales_draft_split_log FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        LOCK TABLE sales_draft_split_log, sales_table_transfer_log, sales_cafe_reservation, sales_cafe_table IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM sales_cafe_table) OR EXISTS(SELECT 1 FROM sales_cafe_reservation)
             OR EXISTS(SELECT 1 FROM sales_table_transfer_log) OR EXISTS(SELECT 1 FROM sales_draft_split_log) THEN
            RAISE EXCEPTION 'Cafe table and reservation history must be preserved';
          END IF;
        END $$;
        DROP TABLE sales_draft_split_log, sales_table_transfer_log, sales_cafe_reservation, sales_cafe_table;
        """);
}
#endif
