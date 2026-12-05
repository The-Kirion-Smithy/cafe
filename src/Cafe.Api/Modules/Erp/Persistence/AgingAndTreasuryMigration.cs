#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001000_AgingAndTreasury")]
public sealed class AgingAndTreasuryMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_document_due_date (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,document_id uuid NOT NULL,prior_revision_id uuid NULL,
          due_date date NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,document_id,revision_id),
          FOREIGN KEY(branch_id,document_id) REFERENCES erp_open_document,
          FOREIGN KEY(branch_id,document_id,prior_revision_id) REFERENCES erp_document_due_date(branch_id,document_id,revision_id));
        CREATE UNIQUE INDEX erp_document_due_date_successor ON erp_document_due_date(branch_id,document_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_document_due_date_immutable BEFORE UPDATE OR DELETE ON erp_document_due_date FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_document_due_date_no_truncate BEFORE TRUNCATE ON erp_document_due_date FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE TABLE erp_treasury_method (
          branch_id uuid NOT NULL,revision_id uuid NOT NULL,method_id uuid NOT NULL,prior_revision_id uuid NULL,
          code text NOT NULL CHECK(length(code) BETWEEN 1 AND 40),name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 120),
          funding_account_id uuid NOT NULL,requires_reference boolean NOT NULL,enabled boolean NOT NULL,
          source_id uuid NOT NULL,actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,revision_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,method_id,revision_id),
          FOREIGN KEY(branch_id,funding_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,method_id,prior_revision_id) REFERENCES erp_treasury_method(branch_id,method_id,revision_id));
        CREATE UNIQUE INDEX erp_treasury_method_successor ON erp_treasury_method(branch_id,method_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER erp_treasury_method_immutable BEFORE UPDATE OR DELETE ON erp_treasury_method FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_treasury_method_no_truncate BEFORE TRUNCATE ON erp_treasury_method FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_document_due_date,erp_treasury_method IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM erp_document_due_date) OR EXISTS(SELECT 1 FROM erp_treasury_method) THEN RAISE EXCEPTION 'Due date and treasury history must be preserved'; END IF; END $$;
        DROP TABLE erp_treasury_method,erp_document_due_date;
        """);
}
#endif
