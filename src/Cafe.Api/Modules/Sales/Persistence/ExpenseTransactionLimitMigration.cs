#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001900_ExpenseTransactionLimit")]
public sealed class ExpenseTransactionLimitMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        ALTER TABLE sales_expense_allowance DROP CONSTRAINT sales_expense_allowance_scope_check;
        ALTER TABLE sales_expense_allowance ADD CONSTRAINT sales_expense_allowance_scope_check CHECK(scope IN ('Daily','Shift','Transaction'));
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_expense_allowance IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_expense_allowance WHERE scope='Transaction') THEN
          RAISE EXCEPTION 'Transaction expense limit history must be preserved'; END IF; END $$;
        ALTER TABLE sales_expense_allowance DROP CONSTRAINT sales_expense_allowance_scope_check;
        ALTER TABLE sales_expense_allowance ADD CONSTRAINT sales_expense_allowance_scope_check CHECK(scope IN ('Daily','Shift'));
        """);
}
#endif
