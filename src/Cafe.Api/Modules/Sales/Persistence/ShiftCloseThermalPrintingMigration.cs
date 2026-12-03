#if CAFE_QUALIFICATION_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001500_ShiftCloseThermalPrinting")]
public sealed class ShiftCloseThermalPrintingMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_terminal_printer_config (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,terminal_id uuid NOT NULL,prior_revision_id uuid NULL,
          transport_kind text NOT NULL CHECK(transport_kind IN ('BluetoothClassic','BluetoothLe','WindowsQueue','None')),
          device_name text NULL CHECK(device_name IS NULL OR length(trim(device_name)) BETWEEN 1 AND 120),
          device_address text NULL CHECK(device_address IS NULL OR length(trim(device_address)) BETWEEN 1 AND 160),
          paper_width_mm int NOT NULL CHECK(paper_width_mm IN (58,80)),
          dot_width int NOT NULL CHECK(dot_width BETWEEN 320 AND 640),
          chars_per_line int NOT NULL CHECK(chars_per_line BETWEEN 24 AND 64),
          encoding text NOT NULL CHECK(encoding IN ('CP437','CP858','UTF8')),
          auto_print_shift_close boolean NOT NULL DEFAULT true,
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,terminal_id,revision_id),
          FOREIGN KEY(branch_id) REFERENCES branches("Id"),
          FOREIGN KEY(branch_id,terminal_id,prior_revision_id) REFERENCES sales_terminal_printer_config(branch_id,terminal_id,revision_id));
        CREATE UNIQUE INDEX sales_terminal_printer_config_successor ON sales_terminal_printer_config(branch_id,terminal_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER sales_printer_config_immutable BEFORE UPDATE OR DELETE ON sales_terminal_printer_config FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_printer_config_no_truncate BEFORE TRUNCATE ON sales_terminal_printer_config FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_shift_close_summary (
          branch_id uuid NOT NULL,summary_id uuid NOT NULL,shift_id uuid NOT NULL,
          closing_reference text NOT NULL CHECK(length(closing_reference) BETWEEN 1 AND 40),
          closing_sequence bigint NOT NULL CHECK(closing_sequence>0),
          cashier_id uuid NOT NULL,terminal_id uuid NOT NULL,drawer_id uuid NOT NULL,
          opening_business_date date NOT NULL,closing_business_date date NOT NULL,
          opened_at timestamptz NOT NULL,closed_at timestamptz NOT NULL,
          summary_json jsonb NOT NULL CHECK(jsonb_typeof(summary_json)='object'),
          summary_sha256 text NOT NULL CHECK(length(summary_sha256)=64),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,summary_id),UNIQUE(branch_id,shift_id),UNIQUE(branch_id,closing_sequence),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_close(branch_id,shift_id));
        CREATE TRIGGER sales_shift_close_summary_immutable BEFORE UPDATE OR DELETE ON sales_shift_close_summary FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_shift_close_summary_no_truncate BEFORE TRUNCATE ON sales_shift_close_summary FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE sales_thermal_print_job (
          branch_id uuid NOT NULL,job_id uuid NOT NULL,terminal_id uuid NOT NULL,
          document_kind text NOT NULL CHECK(document_kind IN ('ShiftClose','CustomerReceipt','TestPrint')),
          shift_id uuid NULL,sale_id uuid NULL,summary_id uuid NULL,
          is_reprint boolean NOT NULL,copy_number int NOT NULL CHECK(copy_number>=0 AND (is_reprint=(copy_number>0))),
          payload_json jsonb NOT NULL CHECK(jsonb_typeof(payload_json)='object'),
          payload_sha256 text NOT NULL CHECK(length(payload_sha256)=64),
          status text NOT NULL CHECK(status IN ('Pending','Submitted','Delivered','Failed','Uncertain')),
          attempt_count int NOT NULL DEFAULT 0 CHECK(attempt_count>=0),
          last_error text NULL CHECK(last_error IS NULL OR length(last_error)<=300),
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          requested_by uuid NOT NULL,resolved_by uuid NULL,
          resolution_note text NULL CHECK(resolution_note IS NULL OR length(trim(resolution_note)) BETWEEN 1 AND 200),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,job_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id) REFERENCES branches("Id"),
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift(branch_id,shift_id),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id),
          FOREIGN KEY(branch_id,summary_id) REFERENCES sales_shift_close_summary(branch_id,summary_id),
          FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE UNIQUE INDEX sales_one_original_shift_close_print ON sales_thermal_print_job(branch_id,shift_id) WHERE document_kind='ShiftClose' AND NOT is_reprint;
        CREATE INDEX sales_thermal_print_job_queue ON sales_thermal_print_job(branch_id,terminal_id,status,created_at);

        CREATE TABLE sales_thermal_print_event (
          branch_id uuid NOT NULL,event_id uuid NOT NULL,job_id uuid NOT NULL,
          event_kind text NOT NULL CHECK(event_kind IN ('Enqueued','Submitted','Delivered','Failed','Uncertain','Retried','OperatorResolved','ReprintRequested')),
          detail text NULL CHECK(detail IS NULL OR length(detail)<=300),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,event_id),
          FOREIGN KEY(branch_id,job_id) REFERENCES sales_thermal_print_job);
        CREATE TRIGGER sales_thermal_print_event_immutable BEFORE UPDATE OR DELETE ON sales_thermal_print_event FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_thermal_print_event_no_truncate BEFORE TRUNCATE ON sales_thermal_print_event FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_terminal_printer_config,sales_shift_close_summary,sales_thermal_print_job,sales_thermal_print_event IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_shift_close_summary) OR EXISTS(SELECT 1 FROM sales_thermal_print_job) THEN RAISE EXCEPTION 'Shift-close receipt and print audit history must be preserved'; END IF; END $$;
        DROP TABLE sales_thermal_print_event,sales_thermal_print_job,sales_shift_close_summary,sales_terminal_printer_config;
        """);
}
#endif
