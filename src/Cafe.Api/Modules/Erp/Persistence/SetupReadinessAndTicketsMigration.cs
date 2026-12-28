#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001300_SetupReadinessAndTickets")]
public sealed class SetupReadinessAndTicketsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_setup_draft (
          branch_id uuid NOT NULL,draft_key text NOT NULL CHECK(length(draft_key) BETWEEN 1 AND 64),
          step_name text NOT NULL CHECK(length(trim(step_name)) BETWEEN 1 AND 80),
          payload_json jsonb NOT NULL CHECK(jsonb_typeof(payload_json)='object'),
          version bigint NOT NULL CHECK(version>=0),
          updated_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,draft_key),
          FOREIGN KEY(branch_id) REFERENCES branches("Id"),
          FOREIGN KEY(branch_id,updated_by) REFERENCES branch_members("BranchId","ActorId"));

        CREATE TABLE sales_ticket_print_log (
          branch_id uuid NOT NULL,print_id uuid NOT NULL,sale_id uuid NOT NULL,
          document_kind text NOT NULL CHECK(document_kind IN ('CustomerReceipt','KitchenTicket')),
          sequence_number bigint NOT NULL CHECK(sequence_number>0),
          is_reprint boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          sha256 text NOT NULL CHECK(length(sha256)=64),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,print_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,document_kind,sequence_number),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order,
          FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER sales_ticket_print_immutable BEFORE UPDATE OR DELETE ON sales_ticket_print_log FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER sales_ticket_print_no_truncate BEFORE TRUNCATE ON sales_ticket_print_log FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_setup_draft,sales_ticket_print_log IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_ticket_print_log) THEN RAISE EXCEPTION 'Order document print log must be preserved'; END IF; END $$;
        DROP TABLE sales_ticket_print_log,erp_setup_draft;
        """);
}
#endif
