#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204001800_DailyExpenseSchedule")]
public sealed class DailyExpenseScheduleMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_daily_expense_schedule (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,category_id uuid NOT NULL,description text NOT NULL CHECK(length(trim(description)) BETWEEN 1 AND 160),
          amount_centavos bigint NOT NULL CHECK(amount_centavos>0),enabled boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),
          UNIQUE(branch_id,category_id,revision_id),FOREIGN KEY(branch_id,category_id) REFERENCES sales_expense_category,
          FOREIGN KEY(branch_id,category_id,prior_revision_id) REFERENCES sales_daily_expense_schedule(branch_id,category_id,revision_id));
        CREATE UNIQUE INDEX daily_expense_schedule_successor ON sales_daily_expense_schedule(branch_id,category_id,prior_revision_id) NULLS NOT DISTINCT;
        ALTER TABLE sales_expense_request ADD COLUMN schedule_revision_id uuid NULL,
          ADD CONSTRAINT daily_expense_schedule_request_fk FOREIGN KEY(branch_id,schedule_revision_id) REFERENCES sales_daily_expense_schedule(branch_id,revision_id);
        ALTER TABLE sales_expense_request ADD COLUMN scheduled_business_date date NULL,
          ADD CONSTRAINT scheduled_expense_date_pair CHECK((schedule_revision_id IS NULL)=(scheduled_business_date IS NULL));
        CREATE UNIQUE INDEX daily_expense_once_per_business_day ON sales_expense_request(branch_id,category_id,scheduled_business_date) WHERE schedule_revision_id IS NOT NULL;
        CREATE TRIGGER daily_expense_schedule_immutable BEFORE UPDATE OR DELETE ON sales_daily_expense_schedule FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER daily_expense_schedule_no_truncate BEFORE TRUNCATE ON sales_daily_expense_schedule FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_daily_expense_schedule,sales_expense_request IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_daily_expense_schedule) OR EXISTS(SELECT 1 FROM sales_expense_request WHERE schedule_revision_id IS NOT NULL)
          THEN RAISE EXCEPTION 'Daily expense schedule history must be preserved'; END IF; END $$;
        DROP INDEX daily_expense_once_per_business_day;
        ALTER TABLE sales_expense_request DROP CONSTRAINT daily_expense_schedule_request_fk,DROP CONSTRAINT scheduled_expense_date_pair,DROP COLUMN schedule_revision_id,DROP COLUMN scheduled_business_date;
        DROP TABLE sales_daily_expense_schedule;
        """);
}
#endif
