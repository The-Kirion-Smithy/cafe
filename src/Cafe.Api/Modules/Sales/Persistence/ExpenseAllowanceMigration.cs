#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001700_ExpenseAllowance")]
public sealed class ExpenseAllowanceMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_expense_allowance (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,category_id uuid NOT NULL,scope text NOT NULL CHECK(scope IN ('Daily','Shift')),
          limit_centavos bigint NOT NULL CHECK(limit_centavos>0),enabled boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),
          UNIQUE(branch_id,category_id,scope,revision_id),
          FOREIGN KEY(branch_id,category_id) REFERENCES sales_expense_category,
          FOREIGN KEY(branch_id,category_id,scope,prior_revision_id) REFERENCES sales_expense_allowance(branch_id,category_id,scope,revision_id));
        CREATE UNIQUE INDEX expense_allowance_successor ON sales_expense_allowance(branch_id,category_id,scope,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TRIGGER expense_allowance_immutable BEFORE UPDATE OR DELETE ON sales_expense_allowance FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER expense_allowance_no_truncate BEFORE TRUNCATE ON sales_expense_allowance FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_expense_allowance IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_expense_allowance) THEN RAISE EXCEPTION 'Expense allowance history must be preserved'; END IF; END $$;
        DROP TABLE sales_expense_allowance;
        """);
}
#endif
