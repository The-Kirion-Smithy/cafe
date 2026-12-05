#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Modules.Erp;
[DbContext(typeof(CafeDbContext))]
[Migration("20261204002500_HistoricalRefundAndReturnRecovery")]
public sealed class HistoricalRefundAndReturnRecoveryMigration:Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE erp_historical_refund (
          branch_id uuid NOT NULL,refund_id uuid NOT NULL,sale_id uuid NOT NULL,original_shift_id uuid NOT NULL,
          refund_business_date date NOT NULL,
          requested_amount_centavos bigint NOT NULL CHECK(requested_amount_centavos>0),
          clearing_amount_centavos bigint NOT NULL CHECK(clearing_amount_centavos>=0),
          cash_amount_centavos bigint NOT NULL CHECK(cash_amount_centavos>=0 AND clearing_amount_centavos+cash_amount_centavos=requested_amount_centavos),
          cash_funding_source text NULL CHECK((cash_amount_centavos=0 AND cash_funding_source IS NULL) OR (cash_amount_centavos>0 AND cash_funding_source IN ('CurrentDrawer','TreasuryCash'))),
          funding_account_id uuid NULL CHECK((cash_amount_centavos=0 AND funding_account_id IS NULL) OR (cash_amount_centavos>0 AND funding_account_id IS NOT NULL)),
          funding_shift_id uuid NULL,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          state text NOT NULL CHECK(state IN ('PendingApproval','Executed','Rejected')),
          requested_by uuid NOT NULL,source_id uuid NOT NULL,
          approved_by uuid NULL CHECK(approved_by IS NULL OR approved_by<>requested_by),
          decision_source_id uuid NULL,decision_reason text NULL CHECK(decision_reason IS NULL OR length(trim(decision_reason)) BETWEEN 1 AND 500),
          journal_id uuid NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),decided_at timestamptz NULL,
          PRIMARY KEY(branch_id,refund_id),UNIQUE(branch_id,source_id),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id),
          FOREIGN KEY(branch_id,original_shift_id) REFERENCES sales_shift(branch_id,shift_id),
          FOREIGN KEY(branch_id,funding_account_id) REFERENCES erp_account,
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id));

        CREATE TABLE erp_historical_refund_allocation (
          branch_id uuid NOT NULL,refund_id uuid NOT NULL,tender_id uuid NOT NULL,original_journal_id uuid NOT NULL,
          original_kind text NOT NULL CHECK(original_kind IN ('ManualClearing','Cash')),
          original_channel text NOT NULL CHECK(length(trim(original_channel)) BETWEEN 1 AND 40),
          refund_channel text NOT NULL CHECK(refund_channel=original_channel),
          allocated_centavos bigint NOT NULL CHECK(allocated_centavos>0),
          external_reference text NULL CHECK((original_kind='Cash' AND external_reference IS NULL) OR (original_kind='ManualClearing' AND length(trim(external_reference)) BETWEEN 1 AND 128)),
          PRIMARY KEY(branch_id,refund_id,tender_id),
          FOREIGN KEY(branch_id,refund_id) REFERENCES erp_historical_refund(branch_id,refund_id),
          FOREIGN KEY(branch_id,tender_id) REFERENCES sales_tender(branch_id,tender_id),
          FOREIGN KEY(branch_id,original_journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE TRIGGER erp_historical_refund_allocation_immutable BEFORE UPDATE OR DELETE ON erp_historical_refund_allocation FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_historical_refund_allocation_no_truncate BEFORE TRUNCATE ON erp_historical_refund_allocation FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        CREATE FUNCTION erp_guard_historical_refund() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF TG_OP = 'DELETE' THEN RAISE EXCEPTION 'Historical refund records are immutable'; END IF;
          IF TG_OP = 'UPDATE' THEN
            IF OLD.state IN ('Executed','Rejected') THEN RAISE EXCEPTION 'Decided historical refund is immutable'; END IF;
            IF NEW.sale_id<>OLD.sale_id OR NEW.original_shift_id<>OLD.original_shift_id OR NEW.refund_business_date<>OLD.refund_business_date
               OR NEW.requested_amount_centavos<>OLD.requested_amount_centavos OR NEW.clearing_amount_centavos<>OLD.clearing_amount_centavos
               OR NEW.cash_amount_centavos<>OLD.cash_amount_centavos OR NEW.cash_funding_source IS DISTINCT FROM OLD.cash_funding_source
               OR NEW.funding_account_id IS DISTINCT FROM OLD.funding_account_id OR NEW.requested_by<>OLD.requested_by OR NEW.source_id<>OLD.source_id THEN
              RAISE EXCEPTION 'Historical refund terms are immutable';
            END IF;
          END IF;
          IF NEW.state = 'Executed' THEN
            IF NEW.approved_by IS NULL OR NEW.approved_by = NEW.requested_by OR NEW.journal_id IS NULL OR NEW.decided_at IS NULL THEN
              RAISE EXCEPTION 'Executed historical refund requires independent approval and journal';
            END IF;
          ELSIF NEW.state = 'Rejected' THEN
            IF NEW.approved_by IS NULL OR NEW.approved_by = NEW.requested_by OR NEW.journal_id IS NOT NULL OR NEW.decided_at IS NULL THEN
              RAISE EXCEPTION 'Rejected historical refund requires independent decision without journal';
            END IF;
          ELSE
            IF NEW.approved_by IS NOT NULL OR NEW.journal_id IS NOT NULL OR NEW.decided_at IS NOT NULL THEN
              RAISE EXCEPTION 'Pending historical refund cannot carry decision or journal';
            END IF;
          END IF;
          RETURN NEW;
        END; $$;
        CREATE TRIGGER erp_historical_refund_guard BEFORE INSERT OR UPDATE OR DELETE ON erp_historical_refund FOR EACH ROW EXECUTE FUNCTION erp_guard_historical_refund();
        CREATE TRIGGER erp_historical_refund_no_truncate BEFORE TRUNCATE ON erp_historical_refund FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        DO $$ DECLARE c record; BEGIN
          FOR c IN SELECT conname FROM pg_constraint WHERE conrelid='erp_finance_approval'::regclass AND contype='c' AND pg_get_constraintdef(oid) LIKE '%action%ar_originate%' LOOP
            EXECUTE format('ALTER TABLE erp_finance_approval DROP CONSTRAINT %I', c.conname);
          END LOOP;
        END $$;
        ALTER TABLE erp_finance_approval ADD CONSTRAINT erp_finance_approval_action_check CHECK(action IN ('ar_originate','mixed_reversal','stock_operation','supplier_return','return_recovery'));

        CREATE TABLE erp_return_recovery (
          branch_id uuid NOT NULL,recovery_id uuid NOT NULL,sale_id uuid NOT NULL,
          original_movement_id uuid NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
          is_recipe_product boolean NOT NULL,
          condition text NOT NULL CHECK(condition IN ('Resellable','Damaged','Wasted','NotReturned')),
          quantity numeric(24,6) NOT NULL CHECK(quantity>0),
          historical_cost_centavos bigint NOT NULL CHECK(historical_cost_centavos>=0),
          restored_cost_centavos bigint NOT NULL CHECK(restored_cost_centavos>=0 AND (condition='Resellable' OR restored_cost_centavos=0) AND restored_cost_centavos<=historical_cost_centavos),
          return_movement_id uuid NULL CHECK((condition='Resellable' AND return_movement_id IS NOT NULL) OR (condition<>'Resellable' AND return_movement_id IS NULL)),
          journal_id uuid NULL CHECK(condition='Resellable' OR journal_id IS NULL),
          business_date date NOT NULL,reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          requested_by uuid NOT NULL,approved_by uuid NOT NULL CHECK(approved_by<>requested_by),
          source_id uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id,recovery_id),UNIQUE(branch_id,source_id),
          CHECK(NOT (is_recipe_product AND condition='Resellable')),
          FOREIGN KEY(branch_id,sale_id) REFERENCES sales_order(branch_id,sale_id),
          FOREIGN KEY(branch_id,original_movement_id) REFERENCES erp_stock_movement(branch_id,movement_id),
          FOREIGN KEY(branch_id,return_movement_id) REFERENCES erp_stock_movement(branch_id,movement_id),
          FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal(branch_id,journal_id));
        CREATE TRIGGER erp_return_recovery_immutable BEFORE UPDATE OR DELETE ON erp_return_recovery FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_return_recovery_no_truncate BEFORE TRUNCATE ON erp_return_recovery FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);
    protected override void Down(MigrationBuilder m)=>m.Sql("""
        LOCK TABLE erp_return_recovery,erp_historical_refund_allocation,erp_historical_refund IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_historical_refund) OR EXISTS(SELECT 1 FROM erp_return_recovery) THEN
            RAISE EXCEPTION 'Historical refund and return recovery history must be preserved';
          END IF;
        END $$;
        DROP TABLE erp_return_recovery,erp_historical_refund_allocation,erp_historical_refund;
        DROP FUNCTION erp_guard_historical_refund();
        """);
}
#endif
