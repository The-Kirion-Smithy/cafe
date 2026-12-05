#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Sales;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002100_ClosingDisposition")]
public sealed class ClosingDispositionMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE sales_closing_disposition_policy (
          branch_id uuid NOT NULL REFERENCES branches("Id"),revision_id uuid NOT NULL,
          prior_revision_id uuid NULL,drawer_id uuid NOT NULL,
          mode text NOT NULL CHECK(mode='FullTurnover'),enabled boolean NOT NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 160),actor uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,revision_id),
          UNIQUE(branch_id,drawer_id,revision_id),
          FOREIGN KEY(branch_id,drawer_id) REFERENCES sales_register(branch_id,drawer_id),
          FOREIGN KEY(branch_id,drawer_id,prior_revision_id) REFERENCES sales_closing_disposition_policy(branch_id,drawer_id,revision_id));
        CREATE UNIQUE INDEX closing_disposition_successor ON sales_closing_disposition_policy(branch_id,drawer_id,prior_revision_id) NULLS NOT DISTINCT;
        CREATE TABLE sales_drop_recipient_ack (
          branch_id uuid NOT NULL,ack_id uuid NOT NULL,shift_id uuid NOT NULL,operation_id uuid NOT NULL,
          count_version bigint NOT NULL,amount_centavos bigint NOT NULL CHECK(amount_centavos>0),
          recipient_actor uuid NOT NULL,evidence_reference text NOT NULL CHECK(length(trim(evidence_reference)) BETWEEN 1 AND 160),
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(branch_id,ack_id),
          UNIQUE(branch_id,operation_id),FOREIGN KEY(branch_id,operation_id) REFERENCES sales_drawer_operation,
          FOREIGN KEY(branch_id,shift_id,count_version) REFERENCES sales_count,
          FOREIGN KEY(branch_id,recipient_actor) REFERENCES branch_members("BranchId","ActorId"));
        ALTER TABLE sales_close ADD COLUMN disposition_policy_revision_id uuid NULL,
          ADD CONSTRAINT sales_close_disposition_policy_fk FOREIGN KEY(branch_id,disposition_policy_revision_id)
            REFERENCES sales_closing_disposition_policy(branch_id,revision_id);
        CREATE FUNCTION sales_guard_drop_recipient_ack() RETURNS trigger LANGUAGE plpgsql AS $$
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
        CREATE TRIGGER drop_recipient_ack_guard BEFORE INSERT ON sales_drop_recipient_ack FOR EACH ROW EXECUTE FUNCTION sales_guard_drop_recipient_ack();
        CREATE FUNCTION sales_guard_close_disposition() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE current_revision uuid; current_enabled boolean;
        BEGIN
          SELECT p.revision_id,p.enabled INTO current_revision,current_enabled
          FROM sales_shift sh JOIN sales_closing_disposition_policy p ON p.branch_id=sh.branch_id AND p.drawer_id=sh.drawer_id
          WHERE sh.branch_id=NEW.branch_id AND sh.shift_id=NEW.shift_id
            AND NOT EXISTS(SELECT 1 FROM sales_closing_disposition_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id);
          IF current_revision IS NULL THEN
            IF NEW.disposition_policy_revision_id IS NOT NULL THEN RAISE EXCEPTION 'Unexpected closing disposition policy'; END IF;
            RETURN NEW;
          END IF;
          IF NOT current_enabled OR NEW.disposition_policy_revision_id IS DISTINCT FROM current_revision OR NOT EXISTS(
            SELECT 1 FROM sales_count c WHERE c.branch_id=NEW.branch_id AND c.shift_id=NEW.shift_id
              AND c.count_version=NEW.count_version AND c.actual_centavos=0 AND c.expected_centavos=0
          ) OR EXISTS(
            SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=NEW.branch_id AND o.shift_id=NEW.shift_id
              AND o.kind='Drop' AND o.state='Applied' AND NOT EXISTS(
                SELECT 1 FROM sales_drop_recipient_ack a WHERE a.branch_id=o.branch_id AND a.operation_id=o.operation_id
                  AND a.shift_id=o.shift_id AND a.count_version=NEW.count_version AND a.amount_centavos=o.amount_centavos)
          ) THEN RAISE EXCEPTION 'Full turnover disposition incomplete'; END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER sales_close_disposition_guard BEFORE INSERT ON sales_close FOR EACH ROW EXECUTE FUNCTION sales_guard_close_disposition();
        CREATE TRIGGER closing_disposition_immutable BEFORE UPDATE OR DELETE ON sales_closing_disposition_policy FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER closing_disposition_no_truncate BEFORE TRUNCATE ON sales_closing_disposition_policy FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER drop_recipient_ack_immutable BEFORE UPDATE OR DELETE ON sales_drop_recipient_ack FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER drop_recipient_ack_no_truncate BEFORE TRUNCATE ON sales_drop_recipient_ack FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE sales_close,sales_drop_recipient_ack,sales_closing_disposition_policy IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN IF EXISTS(SELECT 1 FROM sales_drop_recipient_ack) OR EXISTS(SELECT 1 FROM sales_closing_disposition_policy)
          OR EXISTS(SELECT 1 FROM sales_close WHERE disposition_policy_revision_id IS NOT NULL)
          THEN RAISE EXCEPTION 'Closing disposition history must be preserved'; END IF; END $$;
        DROP TRIGGER sales_close_disposition_guard ON sales_close;
        ALTER TABLE sales_close DROP CONSTRAINT sales_close_disposition_policy_fk,DROP COLUMN disposition_policy_revision_id;
        DROP FUNCTION sales_guard_close_disposition();
        DROP TABLE sales_drop_recipient_ack;
        DROP FUNCTION sales_guard_drop_recipient_ack();
        DROP TABLE sales_closing_disposition_policy;
        """);
}
#endif
