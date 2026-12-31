#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261229000200_ClosingAuthorizationCustodyGuards")]
public sealed class ClosingAuthorizationCustodyGuardsMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE OR REPLACE FUNCTION sales_guard_drop_recipient_ack() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS (
            SELECT 1 FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
              AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            JOIN sales_drawer_operation o ON o.branch_id=sh.branch_id AND o.shift_id=sh.shift_id
            JOIN sales_cash_movement m ON m.branch_id=o.branch_id AND m.source_id=o.operation_id
            JOIN erp_journal j ON j.branch_id=o.branch_id AND j.source_event_id=o.operation_id
            WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id
              AND sh.state IN ('Counted','ClosingAuthorization')
              AND NEW.count_version=(SELECT max(c.count_version) FROM sales_count c WHERE c.branch_id=sh.branch_id AND c.shift_id=sh.shift_id)
              AND sh.cashier_id<>NEW.recipient_actor AND o.operation_id=NEW.operation_id AND o.kind='Drop' AND o.state='Applied'
              AND o.amount_centavos=NEW.amount_centavos AND m.shift_id=sh.shift_id AND m.direction=-1
              AND m.movement_type='Drop' AND m.amount_centavos=NEW.amount_centavos
              AND j.subject_id=o.operation_id AND j.posting_type='drawer_drop'
          ) THEN RAISE EXCEPTION 'Invalid independent recipient acknowledgment'; END IF;
          RETURN NEW;
        END; $$;

        CREATE OR REPLACE FUNCTION sales_guard_daily_expense_handover() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS(SELECT 1 FROM sales_expense_request r JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.shift_id
            WHERE r.branch_id=NEW.branch_id AND r.request_id=NEW.request_id AND r.shift_id=NEW.shift_id
              AND r.schedule_revision_id IS NOT NULL AND r.scheduled_business_date=sh.business_date
              AND sh.state IN ('Counted','ClosingAuthorization')
              AND NEW.count_version=(SELECT max(c.count_version) FROM sales_count c WHERE c.branch_id=sh.branch_id AND c.shift_id=sh.shift_id)
              AND (sh.cashier_id=NEW.actor OR (sh.state='ClosingAuthorization' AND sh.cashier_id<>NEW.actor
                AND EXISTS(SELECT 1 FROM branch_members bm WHERE bm."BranchId"=NEW.branch_id AND bm."ActorId"=NEW.actor AND bm."Enabled")))
              AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=r.branch_id AND o.operation_id=r.request_id)
              AND NOT EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn'))
              AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
          ) THEN RAISE EXCEPTION 'Invalid outstanding daily expense handover'; END IF;
          RETURN NEW;
        END; $$;
        """);

    protected override void Down(MigrationBuilder m)=>m.Sql("""
        CREATE OR REPLACE FUNCTION sales_guard_drop_recipient_ack() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NOT EXISTS (
            SELECT 1 FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
              AND p.enabled AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)
            JOIN sales_drawer_operation o ON o.branch_id=sh.branch_id AND o.shift_id=sh.shift_id
            JOIN sales_cash_movement m ON m.branch_id=o.branch_id AND m.source_id=o.operation_id
            JOIN erp_journal j ON j.branch_id=o.branch_id AND j.source_event_id=o.operation_id
            WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id AND sh.state='Counted' AND sh.version=NEW.count_version
              AND sh.cashier_id<>NEW.recipient_actor AND o.operation_id=NEW.operation_id AND o.kind='Drop' AND o.state='Applied'
              AND o.amount_centavos=NEW.amount_centavos AND m.shift_id=sh.shift_id AND m.direction=-1
              AND m.movement_type='Drop' AND m.amount_centavos=NEW.amount_centavos
              AND j.subject_id=o.operation_id AND j.posting_type='drawer_drop'
          ) THEN RAISE EXCEPTION 'Invalid independent recipient acknowledgment'; END IF;
          RETURN NEW;
        END; $$;

        CREATE OR REPLACE FUNCTION sales_guard_daily_expense_handover() RETURNS trigger LANGUAGE plpgsql AS $$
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
        """);
}
#endif
