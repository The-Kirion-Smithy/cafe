#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002200_DailyExpenseHandover")]
public sealed class DailyExpenseHandoverMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        DROP INDEX daily_expense_once_per_business_day;
        ALTER TABLE sales_expense_request ADD COLUMN carried_from_request_id uuid NULL,
          ADD CONSTRAINT daily_expense_carried_request_fk FOREIGN KEY(branch_id,carried_from_request_id)
            REFERENCES sales_expense_request(branch_id,request_id),
          ADD CONSTRAINT daily_expense_carried_only_if_scheduled CHECK(carried_from_request_id IS NULL OR schedule_revision_id IS NOT NULL);
        CREATE UNIQUE INDEX daily_expense_one_root_per_day ON sales_expense_request(branch_id,category_id,scheduled_business_date)
          WHERE schedule_revision_id IS NOT NULL AND carried_from_request_id IS NULL;
        CREATE UNIQUE INDEX daily_expense_one_successor ON sales_expense_request(branch_id,carried_from_request_id)
          WHERE carried_from_request_id IS NOT NULL;
        CREATE TABLE sales_daily_expense_handover (
          branch_id uuid NOT NULL,request_id uuid NOT NULL,shift_id uuid NOT NULL,count_version bigint NOT NULL,
          close_source_id uuid NOT NULL,actor uuid NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,request_id),FOREIGN KEY(branch_id,request_id) REFERENCES sales_expense_request,
          FOREIGN KEY(branch_id,shift_id,count_version) REFERENCES sales_count,
          FOREIGN KEY(branch_id,actor) REFERENCES branch_members("BranchId","ActorId"));
        CREATE FUNCTION sales_guard_daily_expense_handover() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS(SELECT 1 FROM sales_expense_request r JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.shift_id
            WHERE r.branch_id=NEW.branch_id AND r.request_id=NEW.request_id AND r.shift_id=NEW.shift_id
              AND r.schedule_revision_id IS NOT NULL AND r.scheduled_business_date=sh.business_date
              AND sh.state='Counted' AND sh.version=NEW.count_version AND sh.cashier_id=NEW.actor
              AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=r.branch_id AND o.operation_id=r.request_id)
              AND NOT EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn'))
              AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
          ) THEN RAISE EXCEPTION 'Invalid outstanding daily expense handover'; END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER daily_expense_handover_guard BEFORE INSERT ON sales_daily_expense_handover FOR EACH ROW EXECUTE FUNCTION sales_guard_daily_expense_handover();
        CREATE TRIGGER daily_expense_handover_immutable BEFORE UPDATE OR DELETE ON sales_daily_expense_handover FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER daily_expense_handover_no_truncate BEFORE TRUNCATE ON sales_daily_expense_handover FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE FUNCTION sales_guard_daily_expense_successor() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NEW.carried_from_request_id IS NULL THEN RETURN NEW; END IF;
          IF NOT EXISTS(
            SELECT 1 FROM sales_expense_request prior_r JOIN sales_shift old_shift ON old_shift.branch_id=prior_r.branch_id AND old_shift.shift_id=prior_r.shift_id
            JOIN sales_shift current_shift ON current_shift.branch_id=NEW.branch_id AND current_shift.shift_id=NEW.shift_id
            LEFT JOIN sales_daily_expense_handover h ON h.branch_id=prior_r.branch_id AND h.request_id=prior_r.request_id
            WHERE prior_r.branch_id=NEW.branch_id AND prior_r.request_id=NEW.carried_from_request_id
              AND prior_r.category_id=NEW.category_id AND prior_r.scheduled_business_date=NEW.scheduled_business_date
              AND prior_r.schedule_revision_id IS NOT NULL AND NEW.schedule_revision_id IS NOT NULL
              AND current_shift.business_date>=NEW.scheduled_business_date
              AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=prior_r.branch_id AND o.operation_id=prior_r.request_id)
              AND ((h.request_id IS NOT NULL AND old_shift.state='Closed' AND prior_r.amount_centavos=NEW.amount_centavos AND prior_r.description=NEW.description)
                OR (NEW.scheduled_business_date=current_shift.business_date AND EXISTS(
                  SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=prior_r.branch_id AND d.request_id=prior_r.request_id AND d.kind IN ('Rejected','Withdrawn'))))
          ) THEN RAISE EXCEPTION 'Invalid daily expense successor'; END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER daily_expense_successor_guard BEFORE INSERT ON sales_expense_request FOR EACH ROW EXECUTE FUNCTION sales_guard_daily_expense_successor();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_expense_request,sales_daily_expense_handover IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_daily_expense_handover) OR EXISTS(SELECT 1 FROM sales_expense_request WHERE carried_from_request_id IS NOT NULL)
          THEN RAISE EXCEPTION 'Daily expense handover history must be preserved'; END IF; END $$;
        DROP TABLE sales_daily_expense_handover;
        DROP FUNCTION sales_guard_daily_expense_handover();
        DROP TRIGGER daily_expense_successor_guard ON sales_expense_request;
        DROP FUNCTION sales_guard_daily_expense_successor();
        DROP INDEX daily_expense_one_successor;
        DROP INDEX daily_expense_one_root_per_day;
        ALTER TABLE sales_expense_request DROP CONSTRAINT daily_expense_carried_request_fk,DROP CONSTRAINT daily_expense_carried_only_if_scheduled,DROP COLUMN carried_from_request_id;
        CREATE UNIQUE INDEX daily_expense_once_per_business_day ON sales_expense_request(branch_id,category_id,scheduled_business_date) WHERE schedule_revision_id IS NOT NULL;
        """);
}
#endif
