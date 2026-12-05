#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204000400_ExpenseRequests")]
public sealed class ExpenseRequestsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_expense_category (
          branch_id uuid NOT NULL REFERENCES branches("Id"),category_id uuid NOT NULL,name text NOT NULL CHECK(length(trim(name)) BETWEEN 1 AND 160),
          actor uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT now(),PRIMARY KEY(branch_id,category_id));
        CREATE TABLE sales_expense_category_retirement (
          branch_id uuid NOT NULL,category_id uuid NOT NULL,source_id uuid NOT NULL,actor uuid NOT NULL,
          PRIMARY KEY(branch_id,category_id),UNIQUE(branch_id,source_id),FOREIGN KEY(branch_id,category_id) REFERENCES sales_expense_category);
        CREATE TABLE sales_expense_request (
          branch_id uuid NOT NULL,request_id uuid NOT NULL,category_id uuid NOT NULL,shift_id uuid NOT NULL,custody_epoch bigint NOT NULL,terminal_id uuid NOT NULL,
          requested_by uuid NOT NULL,amount_centavos bigint NOT NULL CHECK(amount_centavos>0),description text NOT NULL,evidence_reference text NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),created_at timestamptz NOT NULL DEFAULT now(),
          PRIMARY KEY(branch_id,request_id),FOREIGN KEY(branch_id,category_id) REFERENCES sales_expense_category,
          FOREIGN KEY(branch_id,shift_id) REFERENCES sales_shift,FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"));
        CREATE TABLE sales_expense_decision (
          branch_id uuid NOT NULL,source_id uuid NOT NULL,request_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('Approved','Rejected','Withdrawn')),
          approval_id uuid NULL,actor uuid NOT NULL,reason text NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,source_id),FOREIGN KEY(branch_id,request_id) REFERENCES sales_expense_request,
          FOREIGN KEY(branch_id,approval_id) REFERENCES sales_approval,
          CHECK((kind='Approved')=(approval_id IS NOT NULL)));
        CREATE TRIGGER expense_category_immutable BEFORE UPDATE OR DELETE ON sales_expense_category FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_category_no_truncate BEFORE TRUNCATE ON sales_expense_category FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_retirement_immutable BEFORE UPDATE OR DELETE ON sales_expense_category_retirement FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_retirement_no_truncate BEFORE TRUNCATE ON sales_expense_category_retirement FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_request_immutable BEFORE UPDATE OR DELETE ON sales_expense_request FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_request_no_truncate BEFORE TRUNCATE ON sales_expense_request FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_decision_immutable BEFORE UPDATE OR DELETE ON sales_expense_decision FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_decision_no_truncate BEFORE TRUNCATE ON sales_expense_decision FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_expense_category,sales_expense_category_retirement,sales_expense_request,sales_expense_decision IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_expense_category) THEN RAISE EXCEPTION 'Expense history must be preserved'; END IF; END $$;
        DROP TABLE sales_expense_decision,sales_expense_request,sales_expense_category_retirement,sales_expense_category;
        """);
}
#endif
