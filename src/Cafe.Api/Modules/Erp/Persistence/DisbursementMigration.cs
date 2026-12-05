#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000300_DisbursementRequests")]
public sealed class DisbursementMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_disbursement_request (
          branch_id uuid NOT NULL,voucher_id uuid NOT NULL,supplier_id uuid NOT NULL,funding_account_id uuid NOT NULL,
          method text NOT NULL CHECK(length(trim(method)) BETWEEN 1 AND 160),description text NOT NULL CHECK(length(trim(description)) BETWEEN 1 AND 160),
          lines jsonb NOT NULL CHECK(jsonb_typeof(lines)='array' AND jsonb_array_length(lines) BETWEEN 1 AND 100),
          amount_centavos bigint NOT NULL CHECK(amount_centavos>0),requested_by uuid NOT NULL,source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(branch_id,voucher_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,FOREIGN KEY(branch_id,funding_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TABLE erp_disbursement_decision (
          branch_id uuid NOT NULL,approval_id uuid NOT NULL,voucher_id uuid NOT NULL,approved boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),approved_by uuid NOT NULL,session_id uuid NOT NULL,
          source_id uuid NOT NULL,expires_at timestamptz NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,approval_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,voucher_id) REFERENCES erp_disbursement_request,
          FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TABLE erp_disbursement_record (
          branch_id uuid NOT NULL,voucher_id uuid NOT NULL,approval_id uuid NOT NULL,source_id uuid NOT NULL,
          actual_paid_date date NOT NULL,payment_reference text NOT NULL CHECK(length(payment_reference) BETWEEN 1 AND 160),
          evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),recorded_by uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(branch_id,voucher_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,payment_reference),
          FOREIGN KEY(branch_id,voucher_id) REFERENCES erp_disbursement_request,
          FOREIGN KEY(branch_id,approval_id) REFERENCES erp_disbursement_decision,
          FOREIGN KEY(branch_id,recorded_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TRIGGER disbursement_request_immutable BEFORE UPDATE OR DELETE ON erp_disbursement_request FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER disbursement_request_no_truncate BEFORE TRUNCATE ON erp_disbursement_request FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER disbursement_decision_immutable BEFORE UPDATE OR DELETE ON erp_disbursement_decision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER disbursement_decision_no_truncate BEFORE TRUNCATE ON erp_disbursement_decision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER disbursement_record_immutable BEFORE UPDATE OR DELETE ON erp_disbursement_record FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER disbursement_record_no_truncate BEFORE TRUNCATE ON erp_disbursement_record FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_disbursement_request,erp_disbursement_decision,erp_disbursement_record IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM erp_disbursement_request) THEN RAISE EXCEPTION 'Disbursement history must be preserved'; END IF; END $$;
        DROP TABLE erp_disbursement_record,erp_disbursement_decision,erp_disbursement_request;
        """);
}
#endif
